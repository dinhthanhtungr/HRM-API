using HRM.Domain.Entities.ManufacturingSchema;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace HRM.Infrastructure.Persistence.Manufacturing;

internal sealed record MfgAuditTarget(Guid CompanyId, Guid OrderId, Guid? FormulaId = null);

/// <summary>Resolve parent identity from trusted tracked/database relationships, never from HTTP metadata.</summary>
internal sealed class MfgAuditTargetResolver(ApplicationDbContext db)
{
    private readonly Dictionary<(string, Guid), IReadOnlyList<MfgAuditTarget>> cache = [];

    public async Task<IReadOnlyList<MfgAuditTarget>> ResolveAsync(EntityEntry entry, CancellationToken ct)
    {
        Guid? Value(string name) => entry.Metadata.FindProperty(name) is null ? null : entry.Property(name).CurrentValue as Guid?;
        if (Value("MfgProductionOrderId") is { } order)
        {
            var targets = await OrderAsync(order, ct);
            var formula = Value("ManufacturingFormulaId");
            return targets.Select(x => x with { FormulaId = formula }).ToArray();
        }
        if (Value("ManufacturingFormulaId") is { } formulaId) return await FormulaAsync(formulaId, ct);
        if (Value("ManufacturingFormulaAdjustmentId") is { } adjustment) return await AdjustmentAsync(adjustment, ct);
        if (Value("ManufacturingFormulaAdjustmentBatchId") is { } batch)
        {
            var header = db.ManufacturingFormulaAdjustmentBatches.Local.FirstOrDefault(x => x.ManufacturingFormulaAdjustmentBatchId == batch)?.ManufacturingFormulaAdjustmentId
                ?? await db.ManufacturingFormulaAdjustmentBatches.AsNoTracking().Where(x => x.ManufacturingFormulaAdjustmentBatchId == batch)
                    .Select(x => (Guid?)x.ManufacturingFormulaAdjustmentId).FirstOrDefaultAsync(ct);
            if (header is { } id) return await AdjustmentAsync(id, ct);
        }
        return [];
    }

    private async Task<IReadOnlyList<MfgAuditTarget>> OrderAsync(Guid id, CancellationToken ct)
    {
        if (cache.TryGetValue(("order", id), out var result)) return result;
        var local = db.MfgProductionOrders.Local.FirstOrDefault(x => x.MfgProductionOrderId == id);
        var company = local?.CompanyId ?? await db.MfgProductionOrders.AsNoTracking().Where(x => x.MfgProductionOrderId == id)
            .Select(x => (Guid?)x.CompanyId).FirstOrDefaultAsync(ct);
        return cache[("order", id)] = company is { } c ? [new(c, id)] : [];
    }

    private async Task<IReadOnlyList<MfgAuditTarget>> FormulaAsync(Guid id, CancellationToken ct)
    {
        if (cache.TryGetValue(("formula", id), out var result)) return result;
        var linked = await db.ProductionSelectVersions.AsNoTracking().Where(x => x.ManufacturingFormulaId == id)
            .Select(x => new { x.MfgProductionOrderId, x.CompanyId }).Distinct().ToListAsync(ct);
        var links = linked.Select(x => new MfgAuditTarget(x.CompanyId, x.MfgProductionOrderId, id))
            .Concat(db.ProductionSelectVersions.Local.Where(x => x.ManufacturingFormulaId == id)
                .Select(x => new MfgAuditTarget(x.CompanyId, x.MfgProductionOrderId, id)))
            .Concat(db.NewManufacturingFormulaAuditRoots.TryGetValue(id, out var parent)
                ? [new MfgAuditTarget(parent.CompanyId, parent.OrderId, id)] : Array.Empty<MfgAuditTarget>())
            .Distinct().ToArray();
        var formulaCompany = db.ManufacturingFormulas.Local.FirstOrDefault(x => x.ManufacturingFormulaId == id)?.CompanyId
            ?? await db.ManufacturingFormulas.AsNoTracking().Where(x => x.ManufacturingFormulaId == id)
                .Select(x => (Guid?)x.CompanyId).FirstOrDefaultAsync(ct);
        var valid = new List<MfgAuditTarget>();
        foreach (var link in links.Where(x => x.CompanyId == formulaCompany))
            if ((await OrderAsync(link.OrderId, ct)).Any(x => x.CompanyId == link.CompanyId)) valid.Add(link);
        return cache[("formula", id)] = valid;
    }

    private async Task<IReadOnlyList<MfgAuditTarget>> AdjustmentAsync(Guid id, CancellationToken ct)
    {
        if (cache.TryGetValue(("adjustment", id), out var result)) return result;
        var local = db.ManufacturingFormulaAdjustments.Local.FirstOrDefault(x => x.ManufacturingFormulaAdjustmentId == id);
        var header = local ?? await db.ManufacturingFormulaAdjustments.AsNoTracking().FirstOrDefaultAsync(x => x.ManufacturingFormulaAdjustmentId == id, ct);
        return cache[("adjustment", id)] = header is null ? [] : (await OrderAsync(header.MfgProductionOrderId, ct))
            .Where(x => x.CompanyId == header.CompanyId).Select(x => x with { FormulaId = header.ManufacturingFormulaId }).ToArray();
    }
}
