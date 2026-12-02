using HRM.Application.Tests.Features.InternalMail.GroupStorage;
using HRM.Application.Tests.Features.PLM.ProductionOrders;
using HRM.Domain.Entities.ManufacturingSchema;
using HRM.Domain.Enums.Formulas;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using HRM.Infrastructure.Persistence.Manufacturing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace HRM.Application.Tests.Features.PLM.Manufacturing;

public sealed class MfgAuditPostgresTests
{
    [PostgresGroupStorageFact]
    public async Task TrackedWrites_AuditOriginalValues_RollBackTogether_AndReopenWithActor()
    {
        var postgres = new IsolatedGroupStoragePostgres();
        await postgres.InitializeAsync();
        try
        {
            await using var connection = await postgres.OpenAsync();
            var plain = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options;
            var user = new ProductionOrderCreationTests.TestUser();
            var order = new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), ExternalId = "MFG-AUDIT",
                CompanyId = user.CompanyId!.Value, IsActive = true };
            var formula = new ManufacturingFormula { ManufacturingFormulaId = Guid.NewGuid(), CompanyId = order.CompanyId, IsActive = true };
            var item = new ManufacturingFormulaMaterial { ManufacturingFormulaMaterialId = Guid.NewGuid(),
                ManufacturingFormulaId = formula.ManufacturingFormulaId, itemType = ItemType.ProductFailure,
                ProductId = Guid.NewGuid(), Quantity = .4m, UnitPrice = 10m, IsActive = true, LotNo = "LOT-A", Unit = "kg" };
            await using (var setup = new ApplicationDbContext(plain))
            {
                foreach (var type in new[] { typeof(MfgProductionOrder), typeof(ManufacturingFormula), typeof(ManufacturingFormulaMaterial),
                    typeof(ProductionSelectVersion), typeof(MfgAuditLog), typeof(ManufacturingFormulaVersion), typeof(ManufacturingFormulaVersionItem) })
                {
                    var entity = setup.Model.FindEntityType(type)!;
                    await HRM.Application.Tests.Features.PLM.SampleRequests.SampleWorkDecisionPostgresTests.CreateTable(connection, entity);
                    foreach (var p in entity.GetProperties())
                    {
                        var value = p.GetDefaultValueSql() ?? (p.GetDefaultValue() is { } v ? p.GetRelationalTypeMapping().GenerateSqlLiteral(v) : null);
                        if (value is null) continue;
                        await using var defaults = connection.CreateCommand();
                        // Trusted EF identifiers/defaults; this cluster is fresh, loopback-only and disposable.
                        defaults.CommandText = $"ALTER TABLE \"{entity.GetSchema()}\".\"{entity.GetTableName()}\" ALTER COLUMN \"{p.GetColumnName()}\" SET DEFAULT {value}";
                        await defaults.ExecuteNonQueryAsync();
                    }
                }
                setup.AddRange(order, formula, item, new ProductionSelectVersion { ProductionSelectVersionId = Guid.NewGuid(),
                    MfgProductionOrderId = order.MfgProductionOrderId, ManufacturingFormulaId = formula.ManufacturingFormulaId, CompanyId = order.CompanyId });
                await setup.SaveChangesAsync();
            }
            var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection)
                .AddInterceptors(new MfgAuditInterceptor(user)).Options;
            await using var db = new ApplicationDbContext(options);
            var row = await db.ManufacturingFormulaMaterials.SingleAsync();
            row.Quantity = .6m;
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var log = Assert.Single(await db.MfgAuditLogs.ToListAsync());
            Assert.Equal(user.EmployeeId, log.PerformedBy);
            Assert.Equal("test", log.ActorAccountSnapshot);
            Assert.Equal(order.MfgProductionOrderId, log.MfgProductionOrderId);
            Assert.Equal(.4m, log.OldValues!.RootElement.GetProperty("Quantity").GetDecimal());
            Assert.Equal(.6m, log.NewValues!.RootElement.GetProperty("Quantity").GetDecimal());
            Assert.Equal(.4m, log.Metadata!.RootElement.GetProperty("BusinessBefore").GetProperty("Quantity").GetDecimal());
            Assert.Equal(.6m, log.Metadata.RootElement.GetProperty("BusinessAfter").GetProperty("Quantity").GetDecimal());

            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                row = await db.ManufacturingFormulaMaterials.SingleAsync();
                row.Quantity = .9m;
                await db.SaveChangesAsync();
                await tx.RollbackAsync();
            }
            db.ChangeTracker.Clear();
            Assert.Equal(.6m, (await db.ManufacturingFormulaMaterials.SingleAsync()).Quantity);
            Assert.Equal(1, await db.MfgAuditLogs.CountAsync());
            await db.SaveChangesAsync(); // unchanged save creates no extra event
            Assert.Equal(1, await db.MfgAuditLogs.CountAsync());

            var existing = await db.MfgAuditLogs.SingleAsync();
            existing.Action = "tampered";
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            db.ChangeTracker.Clear();
            Assert.Equal("Updated", (await db.MfgAuditLogs.SingleAsync()).Action);

            // Force audit persistence to fail. The business change must not commit alone.
            await using (var constraint = connection.CreateCommand())
            {
                constraint.CommandText = "ALTER TABLE manufacturing.\"MfgAuditLogs\" ADD CONSTRAINT reject_new_audit CHECK (\"Action\" <> 'Updated') NOT VALID";
                await constraint.ExecuteNonQueryAsync();
            }
            row = await db.ManufacturingFormulaMaterials.SingleAsync();
            row.Quantity = .8m;
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.DoesNotContain(db.ChangeTracker.Entries<MfgAuditLog>(), x => x.State == EntityState.Added);
            db.ChangeTracker.Clear();
            Assert.Equal(.6m, (await db.ManufacturingFormulaMaterials.SingleAsync()).Quantity);
            Assert.Equal(1, await db.MfgAuditLogs.CountAsync());
            await using (var constraint = connection.CreateCommand())
            {
                constraint.CommandText = "ALTER TABLE manufacturing.\"MfgAuditLogs\" DROP CONSTRAINT reject_new_audit";
                await constraint.ExecuteNonQueryAsync();
            }
            var storedFormula = await db.ManufacturingFormulas.Include(x => x.ManufacturingFormulaMaterials)
                .Include(x => x.ManufacturingFormulaVersions).SingleAsync();
            var beforeItems = HRM.Application.Features.PLM.Manufacturing.Services.Formulas.ManufacturingFormulaVersionWriter.CaptureItems(storedFormula);
            storedFormula.ManufacturingFormulaMaterials.Single().Quantity = .7m;
            var version = HRM.Application.Features.PLM.Manufacturing.Services.Formulas.ManufacturingFormulaVersionWriter.SnapshotBeforeEdit(
                storedFormula, DateTime.Now, null, user.EmployeeId, user.UserName, beforeItems, updateFormulaName: false);
            db.ManufacturingFormulaVersions.Add(version);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var reopened = await db.ManufacturingFormulaVersions.Include(x => x.Items).SingleAsync();
            Assert.Equal(user.EmployeeId, reopened.ChangedBy);
            Assert.Equal("test", reopened.ChangedByAccountSnapshot);
            Assert.Equal(.6m, Assert.Single(reopened.Items).Quantity);
        }
        finally { await postgres.DisposeAsync(); }
    }
}
