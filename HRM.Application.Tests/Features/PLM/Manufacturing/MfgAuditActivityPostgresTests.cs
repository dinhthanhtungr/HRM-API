using System.Text.Json;
using HRM.Application.Commons.Authorization;
using HRM.Application.Features.PLM.Manufacturing.Services.Audit;
using HRM.Application.Features.PLM.Shared.Authorization;
using HRM.Application.Tests.Features.InternalMail.GroupStorage;
using HRM.Application.Tests.Features.PLM.ProductionOrders;
using HRM.Domain.Entities.HrSchema;
using HRM.Domain.Entities.ManufacturingSchema;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using Xunit;

namespace HRM.Application.Tests.Features.PLM.Manufacturing;

public sealed class MfgAuditActivityPostgresTests(IsolatedGroupStoragePostgres postgres) : IClassFixture<IsolatedGroupStoragePostgres>
{
    [PostgresGroupStorageFact]
    public async Task GroupPagingDetailFiltersAndNamesRemainCompanyScoped()
    {
        await using var connection = await postgres.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        foreach (var type in new[] { typeof(MfgProductionOrder), typeof(MfgAuditLog), typeof(Employee), typeof(ManufacturingFormula) })
        {
            var entity = db.Model.FindEntityType(type)!;
            await SampleRequests.SampleWorkDecisionPostgresTests.CreateTable(connection, entity);
            foreach (var property in entity.GetProperties())
            {
                var value = property.GetDefaultValueSql() ?? (property.GetDefaultValue() is { } v ? property.GetRelationalTypeMapping().GenerateSqlLiteral(v) : null);
                if (value is null) continue;
                // Trusted EF defaults in a fresh disposable PostgreSQL cluster.
                await using var defaults = new NpgsqlCommand($"ALTER TABLE \"{entity.GetSchema()}\".\"{entity.GetTableName()}\" ALTER COLUMN \"{property.GetColumnName()}\" SET DEFAULT {value}", connection);
                await defaults.ExecuteNonQueryAsync();
            }
        }
        var user = new ProductionOrderCreationTests.TestUser { Roles = ["Developer"] };
        var order = new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), CompanyId = user.CompanyId!.Value, IsActive = true };
        var foreign = new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), CompanyId = Guid.NewGuid(), IsActive = true };
        db.AddRange(order, foreign, new Employee { EmployeeId = user.EmployeeId!.Value, CompanyId = order.CompanyId, FullName = "Trần Thị Mai", ExternalId = "EMP001" });
        var now = DateTime.UtcNow;
        MfgAuditLog Row(Guid group, int seconds, string field = "Quantity") => new() {
            CompanyId = order.CompanyId, MfgProductionOrderId = order.MfgProductionOrderId, CorrelationId = group,
            PerformedBy = user.EmployeeId, ActorAccountSnapshot = "never-show-account", PerformedAtUtc = now.AddSeconds(seconds),
            Action = "Updated", EntityType = nameof(ManufacturingFormulaMaterial), RecordId = Guid.NewGuid(),
            OldValues = JsonSerializer.SerializeToDocument(new Dictionary<string, object> { [field] = .1 }),
            NewValues = JsonSerializer.SerializeToDocument(new Dictionary<string, object> { [field] = .2 }),
            Metadata = JsonSerializer.SerializeToDocument(new { MaterialExternalIdSnapshot = "NVL001" }) };
        var group = Guid.NewGuid();
        var latest = Enumerable.Range(0, 35).Select(_ => Row(group, 10)).ToArray(); db.AddRange(latest);
        var pdf = Row(Guid.NewGuid(), 0); pdf.Action = "PdfGenerated"; pdf.EntityType = "ManufacturingOrderPdf";
        pdf.OldValues = null; pdf.NewValues = null; pdf.Metadata = JsonSerializer.SerializeToDocument(new { Intent = "Print" }); db.Add(pdf);
        db.Add(Row(Guid.NewGuid(), 20, "LineNo")); // a later technical-only group must not appear
        var replacementGroup = Guid.NewGuid(); var materialId = Guid.NewGuid(); var category = Guid.NewGuid();
        var activeState = new { MaterialId = materialId, ProductId = (Guid?)null, CategoryId = category,
            itemType = 0, LotNo = "A", Quantity = .1, IsActive = true, MaterialExternalIdSnapshot = "NVL001" };
        var inactiveState = new { MaterialId = materialId, ProductId = (Guid?)null, CategoryId = category,
            itemType = 0, LotNo = "A", Quantity = .1, IsActive = false, MaterialExternalIdSnapshot = "NVL001" };
        var remove = Row(replacementGroup, 25); remove.OldValues = JsonSerializer.SerializeToDocument(new { IsActive = true });
        remove.NewValues = JsonSerializer.SerializeToDocument(new { IsActive = false });
        remove.Metadata = JsonSerializer.SerializeToDocument(new { BusinessBefore = activeState, BusinessAfter = inactiveState });
        var recreate = Row(replacementGroup, 25); recreate.Action = "Created"; recreate.OldValues = null;
        recreate.NewValues = JsonSerializer.SerializeToDocument(activeState);
        db.AddRange(remove, recreate); // an identical replacement must not consume a displayed page
        var unknown = Row(Guid.NewGuid(), -10); unknown.PerformedBy = Guid.NewGuid(); db.Add(unknown);
        db.Add(new Employee { EmployeeId = unknown.PerformedBy.Value, CompanyId = foreign.CompanyId, FullName = "Foreign private name", ExternalId = "OTHER" });
        var otherOrderLog = Row(Guid.NewGuid(), 30); otherOrderLog.MfgProductionOrderId = foreign.MfgProductionOrderId; otherOrderLog.CompanyId = foreign.CompanyId; db.Add(otherOrderLog);
        await db.SaveChangesAsync();
        var permissions = new CurrentUserPermissionService(user);
        var reader = new MfgAuditActivityReader(db, user, permissions, new PLMFieldVisibilityService(permissions));
        var page = await reader.ListAsync(order.MfgProductionOrderId, null, 1, "all", default);
        Assert.True(page.Success, page.Message);
        var first = Assert.Single(page.Data!.Items);
        Assert.Equal("Trần Thị Mai", first.EmployeeFullName);
        Assert.Equal(35, first.ChangeCount); Assert.Equal(2, first.Changes.Count);
        Assert.NotNull(page.Data.NextCursor);
        var detail = await reader.DetailAsync(order.MfgProductionOrderId, first.Id, default);
        Assert.Equal(35, detail.Data!.Changes.Count);
        Assert.DoesNotContain("never-show-account", JsonSerializer.Serialize(detail.Data));
        var next = await reader.ListAsync(order.MfgProductionOrderId, page.Data.NextCursor, 1, "all", default);
        Assert.Equal("pdf-print", Assert.Single(next.Data!.Items).Kind);
        var end = await reader.ListAsync(order.MfgProductionOrderId, next.Data.NextCursor, 1, "all", default);
        Assert.Null(Assert.Single(end.Data!.Items).EmployeeFullName); Assert.Null(end.Data.NextCursor);
        Assert.Single((await reader.ListAsync(order.MfgProductionOrderId, null, 20, "pdf", default)).Data!.Items);
        Assert.Equal(2, (await reader.ListAsync(order.MfgProductionOrderId, null, 20, "changes", default)).Data!.Items.Count);
        Assert.False((await reader.DetailAsync(order.MfgProductionOrderId, otherOrderLog.Id, default)).Success);
        Assert.False((await reader.ListAsync(foreign.MfgProductionOrderId, null, 20, "all", default)).Success);
        Assert.False((await reader.ListAsync(order.MfgProductionOrderId, Guid.NewGuid(), 20, "all", default)).Success);
        Assert.False((await reader.ListAsync(order.MfgProductionOrderId, null, 20, "invalid", default)).Success);
        Assert.False((await reader.ListAsync(order.MfgProductionOrderId, null, 51, "all", default)).Success);
        var secondActor = Row(group, 10); secondActor.PerformedBy = Guid.NewGuid(); db.Add(secondActor);
        var missingCorrelation1 = Row(Guid.Empty, -20); var missingCorrelation2 = Row(Guid.Empty, -20);
        db.AddRange(missingCorrelation1, missingCorrelation2);
        await db.SaveChangesAsync();
        var separated = await reader.ListAsync(order.MfgProductionOrderId, null, 20, "all", default);
        Assert.Equal(6, separated.Data!.Items.Count); // same transaction/different actor and two missing IDs stay separate
        var tiedFirst = await reader.ListAsync(order.MfgProductionOrderId, null, 1, "all", default);
        var tiedNext = await reader.ListAsync(order.MfgProductionOrderId, tiedFirst.Data!.NextCursor, 1, "all", default);
        Assert.NotEqual(tiedFirst.Data.Items[0].Id, tiedNext.Data!.Items[0].Id);
        Assert.Equal(tiedFirst.Data.Items[0].PerformedAtUtc, tiedNext.Data.Items[0].PerformedAtUtc);
        var cleared = Row(Guid.NewGuid(), -30); cleared.EntityType = nameof(MfgProductionOrder);
        cleared.OldValues = JsonSerializer.SerializeToDocument(new { Note = "Before" });
        cleared.NewValues = JsonSerializer.SerializeToDocument(new { Note = (string?)null }); db.Add(cleared);
        await db.SaveChangesAsync();
        var clearDetail = await reader.DetailAsync(order.MfgProductionOrderId, cleared.Id, default);
        Assert.Equal(JsonValueKind.Null, Assert.Single(clearDetail.Data!.Changes).After!.Value.ValueKind);
    }

    [Theory]
    [InlineData("LabUser")]
    [InlineData("PLPUUser")]
    [InlineData("President")]
    [InlineData("Admin")]
    public async Task NonDeveloperIsRejectedBeforeAnyDatabaseRead(string role)
    {
        var user = new ProductionOrderCreationTests.TestUser { Roles = [role], HasExplicitPermissionSet = true,
            Permissions = [ApplicationPermissions.PLM.ViewProductionOrders, ApplicationPermissions.PLM.ViewFormulaMaterials] };
        var reader = new MfgAuditActivityReader(null!, user, new CurrentUserPermissionService(user), null!);
        Assert.False((await reader.ListAsync(Guid.NewGuid(), null, 20, "all", default)).Success);
        Assert.False((await reader.DetailAsync(Guid.NewGuid(), Guid.NewGuid(), default)).Success);
        user.Roles = ["Developer"]; user.IsAuthenticated = false;
        Assert.False((await reader.ListAsync(Guid.NewGuid(), null, 20, "all", default)).Success);
    }
}
