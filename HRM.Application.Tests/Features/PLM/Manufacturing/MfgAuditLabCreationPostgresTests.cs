using HRM.Application.Tests.Features.InternalMail.GroupStorage;
using HRM.Application.Tests.Features.PLM.ProductionOrders;
using HRM.Domain.Entities.ManufacturingSchema;
using HRM.Domain.Enums.Formulas;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using HRM.Infrastructure.Persistence.Manufacturing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace HRM.Application.Tests.Features.PLM.Manufacturing;

public sealed class MfgAuditLabCreationPostgresTests(IsolatedGroupStoragePostgres postgres)
    : IClassFixture<IsolatedGroupStoragePostgres>
{
    [PostgresGroupStorageFact]
    public async Task NewVaIsAuditedBeforeSelection_WithoutDuplicates_AndRollsBackAtomically()
    {
        await using var connection = await postgres.OpenAsync();
        var plain = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options;
        await CreateTables(connection, plain);
        await using (var index = new NpgsqlCommand("""
            CREATE UNIQUE INDEX one_open_selection ON manufacturing.production_select_versions
            (mfg_production_order_id) WHERE valid_to IS NULL
            """, connection)) await index.ExecuteNonQueryAsync();

        foreach (var mode in new[] { "commit", "rollback-after-first-save", "second-save-failure", "audit-write-failure" })
        {
            var user = new ProductionOrderCreationTests.TestUser();
            var order = new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), ExternalId = "MFG-NEW-VA-AUDIT",
                CompanyId = user.CompanyId!.Value, IsActive = true, Status = "FormulaRequested" };
            var oldFormula = new ManufacturingFormula { ManufacturingFormulaId = Guid.NewGuid(), CompanyId = order.CompanyId, IsActive = true };
            var previous = new ProductionSelectVersion { ProductionSelectVersionId = Guid.NewGuid(), CompanyId = order.CompanyId,
                MfgProductionOrderId = order.MfgProductionOrderId, ManufacturingFormulaId = oldFormula.ManufacturingFormulaId };
            await using (var seed = new ApplicationDbContext(plain))
            {
                seed.AddRange(order, oldFormula, previous);
                await seed.SaveChangesAsync();
            }
            if (mode == "audit-write-failure")
                await using (var constraint = new NpgsqlCommand("ALTER TABLE manufacturing.\"MfgAuditLogs\" ADD CONSTRAINT reject_new_va_audit CHECK (\"Action\" <> 'Created') NOT VALID", connection))
                    await constraint.ExecuteNonQueryAsync();

            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection)
                .AddInterceptors(new MfgAuditInterceptor(user)).Options);
            var storedOrder = await db.MfgProductionOrders.SingleAsync(x => x.MfgProductionOrderId == order.MfgProductionOrderId);
            var oldSelection = await db.ProductionSelectVersions.SingleAsync(x => x.ProductionSelectVersionId == previous.ProductionSelectVersionId);
            var formula = new ManufacturingFormula { ManufacturingFormulaId = Guid.NewGuid(), ExternalId = "VA-NEW-AUDIT",
                CompanyId = order.CompanyId, IsActive = true, Status = "Checking" };
            var sharedProduct = Guid.NewGuid();
            foreach (var pair in new[] { (ItemType.Product, .6m), (ItemType.ProductFailure, .4m), (ItemType.Material, 0m) })
                formula.ManufacturingFormulaMaterials.Add(new ManufacturingFormulaMaterial {
                    ManufacturingFormulaMaterialId = Guid.NewGuid(), ManufacturingFormulaId = formula.ManufacturingFormulaId,
                    ProductId = pair.Item1 == ItemType.Material ? null : sharedProduct,
                    MaterialId = pair.Item1 == ItemType.Material ? Guid.NewGuid() : null,
                    itemType = pair.Item1, Quantity = pair.Item2, UnitPrice = 12m, IsActive = true, Unit = "kg",
                    LotNo = pair.Item1.ToString(), MaterialExternalIdSnapshot = "ITEM-AUDIT" });
            await using var tx = await db.Database.BeginTransactionAsync();
            db.ManufacturingFormulas.Add(formula);
            oldSelection.ValidTo = DateTime.Now;
            oldSelection.ClosedBy = user.EmployeeId;
            Assert.Throws<InvalidOperationException>(() => db.BeginNewManufacturingFormulaAudit(
                new MfgProductionOrder { CompanyId = Guid.NewGuid(), MfgProductionOrderId = order.MfgProductionOrderId }, formula));
            using (db.BeginNewManufacturingFormulaAudit(storedOrder, formula))
            {
                if (mode == "audit-write-failure")
                    await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                else
                {
                    await db.SaveChangesAsync(); // identical save ordering to the Lab handler
                    Assert.False(await db.ProductionSelectVersions.AnyAsync(x => x.ManufacturingFormulaId == formula.ManufacturingFormulaId));
                    var created = await db.MfgAuditLogs.AsNoTracking().Where(x => x.MfgProductionOrderId == order.MfgProductionOrderId && x.Action == "Created").ToListAsync();
                    Assert.Single(created, x => x.EntityType == nameof(ManufacturingFormula));
                    Assert.Equal(3, created.Count(x => x.EntityType == nameof(ManufacturingFormulaMaterial)));
                    Assert.Contains(created, x => x.EntityType == nameof(ManufacturingFormulaMaterial)
                        && x.NewValues!.RootElement.GetProperty("Quantity").GetDecimal() == 0m);
                    Assert.All(created, x => { Assert.Equal(user.EmployeeId, x.PerformedBy); Assert.Equal(tx.TransactionId, x.CorrelationId); });
                    if (mode is "commit" or "second-save-failure")
                    {
                        if (mode == "second-save-failure")
                            await using (var reject = new NpgsqlCommand("ALTER TABLE manufacturing.production_select_versions ADD CONSTRAINT reject_selection CHECK (valid_from IS NULL) NOT VALID", connection, (NpgsqlTransaction)tx.GetDbTransaction()))
                                await reject.ExecuteNonQueryAsync();
                        db.ProductionSelectVersions.Add(new ProductionSelectVersion { ProductionSelectVersionId = Guid.NewGuid(),
                            MfgProductionOrderId = order.MfgProductionOrderId, ManufacturingFormulaId = formula.ManufacturingFormulaId,
                            CompanyId = order.CompanyId, CreatedBy = user.EmployeeId!.Value, ValidFrom = DateTime.Now });
                        storedOrder.Status = "FormulaSuccess";
                        if (mode == "second-save-failure") await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                        else { await db.SaveChangesAsync(); await tx.CommitAsync(); }
                    }
                }
            }
            if (mode != "commit") await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            var history = await db.MfgAuditLogs.AsNoTracking().Where(x => x.MfgProductionOrderId == order.MfgProductionOrderId).ToListAsync();
            Assert.Equal(mode == "commit" ? "FormulaSuccess" : "FormulaRequested",
                await db.MfgProductionOrders.Where(x => x.MfgProductionOrderId == order.MfgProductionOrderId).Select(x => x.Status).SingleAsync());
            Assert.Equal(mode == "commit" ? 1 : 0, await db.ManufacturingFormulas.CountAsync(x => x.ManufacturingFormulaId == formula.ManufacturingFormulaId));
            if (mode == "commit")
            {
                Assert.Single(history, x => x.EntityType == nameof(ManufacturingFormula) && x.Action == "Created");
                var items = history.Where(x => x.EntityType == nameof(ManufacturingFormulaMaterial)).ToList();
                Assert.Equal(3, items.Count);
                Assert.Equal(new[] { 0, 1, 3 }, items.Select(x => x.NewValues!.RootElement.GetProperty("itemType").GetInt32()).Order().ToArray());
                Assert.Single(history.Select(x => x.CorrelationId).Distinct());
            }
            else
            {
                Assert.Empty(history);
                Assert.Null(await db.ProductionSelectVersions.Where(x => x.ProductionSelectVersionId == previous.ProductionSelectVersionId)
                    .Select(x => x.ValidTo).SingleAsync());
            }
        }
    }

    private static async Task CreateTables(NpgsqlConnection connection, DbContextOptions<ApplicationDbContext> options)
    {
        await using var db = new ApplicationDbContext(options);
        foreach (var type in new[] { typeof(MfgProductionOrder), typeof(ManufacturingFormula), typeof(ManufacturingFormulaMaterial), typeof(ProductionSelectVersion), typeof(MfgAuditLog) })
        {
            var entity = db.Model.FindEntityType(type)!;
            await HRM.Application.Tests.Features.PLM.SampleRequests.SampleWorkDecisionPostgresTests.CreateTable(connection, entity);
            foreach (var property in entity.GetProperties())
            {
                var value = property.GetDefaultValueSql() ?? (property.GetDefaultValue() is { } v ? property.GetRelationalTypeMapping().GenerateSqlLiteral(v) : null);
                if (value is null) continue;
                // Trusted model metadata, only in the disposable loopback cluster.
                await using var defaults = new NpgsqlCommand($"ALTER TABLE \"{entity.GetSchema()}\".\"{entity.GetTableName()}\" ALTER COLUMN \"{property.GetColumnName()}\" SET DEFAULT {value}", connection);
                await defaults.ExecuteNonQueryAsync();
            }
        }
    }
}
