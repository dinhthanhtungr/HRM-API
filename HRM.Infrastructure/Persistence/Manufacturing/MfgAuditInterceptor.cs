using System.Text.Json;
using HRM.Application.Abstractions.Security;
using HRM.Domain.Entities.ManufacturingSchema;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HRM.Infrastructure.Persistence.Manufacturing;

/// <summary>Audit tracked MFG changes in the same SaveChanges transaction. Never logs HTTP payloads.</summary>
public sealed class MfgAuditInterceptor(ICurrentUser user) : SaveChangesInterceptor
{
    private readonly List<MfgAuditLog> staged = [];
    private static readonly HashSet<string> Bookkeeping =
        ["UpdatedBy", "UpdatedDate", "CreatedBy", "CreatedDate"];

    public override InterceptionResult<int> SavingChanges(DbContextEventData data, InterceptionResult<int> result)
    {
        CaptureAsync(data.Context, default).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData data, InterceptionResult<int> result, CancellationToken ct = default)
    {
        await CaptureAsync(data.Context, ct);
        return result;
    }

    private async Task CaptureAsync(DbContext? context, CancellationToken ct)
    {
        if (context is not ApplicationDbContext db) return;
        db.ChangeTracker.DetectChanges();
        if (db.ChangeTracker.Entries<MfgAuditLog>().Any(x => x.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("MFG audit history is append-only.");
        var entries = db.ChangeTracker.Entries().Where(IsSource).ToArray();
        if (entries.Length == 0) return;
        var resolver = new MfgAuditTargetResolver(db);
        var correlation = db.Database.CurrentTransaction?.TransactionId ?? Guid.CreateVersion7();
        var now = DateTime.UtcNow;
        try
        {
            foreach (var entry in entries)
            {
                var properties = entry.Properties.Where(x => !Bookkeeping.Contains(x.Metadata.Name)
                    && (entry.State != EntityState.Modified || x.IsModified && !Equals(x.OriginalValue, x.CurrentValue)))
                    .ToArray();
                if (properties.Length == 0) continue;
                var targets = await resolver.ResolveAsync(entry, ct);
                foreach (var target in targets)
                {
                    if (user.IsAuthenticated && (user.CompanyId != target.CompanyId || user.EmployeeId is null || user.EmployeeId == Guid.Empty))
                        throw new InvalidOperationException("MFG audit actor/company is invalid.");
                    var key = entry.Properties.FirstOrDefault(x => x.Metadata.IsPrimaryKey())?.CurrentValue;
                    var metadata = entry.Properties.Where(x => x.Metadata.Name is
                        "MaterialExternalIdSnapshot" or "MaterialNameSnapshot" or "ProductExternalIdSnapshot"
                        or "ProductNameSnapshot" or "itemType" or "LotNo" or "ExternalId" or "BatchNo" or "TrialNo")
                        .ToDictionary(x => x.Metadata.Name, x => x.CurrentValue);
                    if (entry.Entity is ManufacturingFormulaMaterial or ManufacturingFormulaAdjustmentItem)
                    {
                        metadata["BusinessBefore"] = BusinessState(entry, true);
                        metadata["BusinessAfter"] = BusinessState(entry, false);
                    }
                    var log = new MfgAuditLog
                    {
                        CompanyId = target.CompanyId, MfgProductionOrderId = target.OrderId,
                        ManufacturingFormulaId = target.FormulaId,
                        Action = entry.State switch { EntityState.Added => "Created", EntityState.Deleted => "Deleted", _ => "Updated" },
                        EntityType = entry.Metadata.ClrType.Name,
                        RecordId = key is Guid id ? id : Guid.Empty,
                        PerformedBy = user.IsAuthenticated ? user.EmployeeId : null,
                        ActorAccountSnapshot = user.IsAuthenticated ? user.UserName : null,
                        PerformedAtUtc = now, CorrelationId = correlation,
                        OldValues = entry.State == EntityState.Added ? null : Values(properties, true),
                        NewValues = entry.State == EntityState.Deleted ? null : Values(properties, false),
                        Metadata = JsonSerializer.SerializeToDocument(metadata)
                    };
                    staged.Add(log);
                    db.MfgAuditLogs.Add(log);
                }
            }
        }
        catch { Cleanup(context); throw; }
    }

    private static bool IsSource(EntityEntry entry)
        => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
            && entry.Entity is not MfgAuditLog and not ManufacturingFormulaVersion and not ManufacturingFormulaVersionItem
            && (entry.Metadata.ClrType.Namespace == typeof(MfgProductionOrder).Namespace
                || entry.Metadata.ClrType.Name is "SchedualMfg" or "MfgOperationSchedule");

    private static JsonDocument Values(IEnumerable<PropertyEntry> properties, bool original)
        => JsonSerializer.SerializeToDocument(properties.ToDictionary(x => x.Metadata.Name,
            x => original ? x.OriginalValue : x.CurrentValue));

    private static Dictionary<string, object?>? BusinessState(EntityEntry entry, bool original)
        => original && entry.State == EntityState.Added || !original && entry.State == EntityState.Deleted ? null
            : entry.Properties.Where(x => x.Metadata.Name is "MaterialId" or "ProductId" or "CategoryId" or "itemType"
                or "Quantity" or "LotNo" or "IsActive" or "MaterialExternalIdSnapshot" or "ProductExternalIdSnapshot"
                or "BaseQuantity" or "AdjustedQuantity" or "DeltaQuantity" or "Note")
                .ToDictionary(x => x.Metadata.Name, x => original ? x.OriginalValue : x.CurrentValue);

    private void Cleanup(DbContext? db)
    {
        if (db is not null)
            foreach (var log in staged) db.Entry(log).State = EntityState.Detached;
        staged.Clear();
    }

    public override int SavedChanges(SaveChangesCompletedEventData data, int result) { staged.Clear(); return result; }
    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData data, int result, CancellationToken ct = default)
    { staged.Clear(); return ValueTask.FromResult(result); }
    public override void SaveChangesFailed(DbContextErrorEventData data) => Cleanup(data.Context);
    public override Task SaveChangesFailedAsync(DbContextErrorEventData data, CancellationToken ct = default)
    { Cleanup(data.Context); return Task.CompletedTask; }
    public override void SaveChangesCanceled(DbContextEventData data) => Cleanup(data.Context);
    public override Task SaveChangesCanceledAsync(DbContextEventData data, CancellationToken ct = default)
    { Cleanup(data.Context); return Task.CompletedTask; }
}
