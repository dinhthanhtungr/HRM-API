using HRM.Application.Commons.Concurrency;
using HRM.Application.Features.PLM.Formulas.Commands.UpdateFormulaInformation;
using HRM.Application.Features.PLM.Formulas.Dtos.Commons;
using HRM.Application.Features.PLM.Formulas.Services;
using HRM.Application.Tests.Features.InternalMail.GroupStorage;
using HRM.Application.Tests.Features.PLM.SampleRequests;
using HRM.Domain.Entities.SampleRequestSchema;
using HRM.Domain.Enums.Products;
using HRM.Domain.Enums.Formulas;
using HRM.Domain.Enums.CustomerEnum;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using static HRM.Application.Tests.Features.PLM.SampleRequests.SampleWorkDecisionPostgresTests;

namespace HRM.Application.Tests.Features.PLM.Formulas;

public sealed class ChipFormulaEditPostgresTests(IsolatedGroupStoragePostgres postgres)
    : IClassFixture<IsolatedGroupStoragePostgres>
{
    [PostgresGroupStorageFact]
    public async Task ActualUpdatePreservesChipSnapshotAndRejectsKgFinalizedAndUnknownDeliveries()
    {
        await using var connection = await postgres.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(connection).Options);
        foreach (var name in new[] { "Formula", "FormulaMaterial", "FormulaVersion", "FormulaVersionItem", "Material",
                     "Product", "SampleRequest", "SampleRequestSampleTrial", "ProductPricingVersion" })
        {
            var entity = db.Model.GetEntityTypes().Single(x => x.ClrType.Name == name);
            await CreateTable(connection, entity);
            var table = StoreObjectIdentifier.Table(entity.GetTableName()!, entity.GetSchema());
            foreach (var property in entity.GetProperties().Where(p => p.GetDefaultValue() is bool))
            {
                await using var defaults = new NpgsqlCommand($"ALTER TABLE \"{table.Schema}\".\"{table.Name}\" ALTER COLUMN \"{property.GetColumnName(table)}\" SET DEFAULT {(property.GetDefaultValue() is true ? "TRUE" : "FALSE")}", connection);
                await defaults.ExecuteNonQueryAsync();
            }
        }
        async Task Seed(string type, Dictionary<string, object?> values)
            => await Insert(connection, db.Model.GetEntityTypes().Single(x => x.ClrType.Name == type), values);
        var user = new SampleTrialFeedbackCorrectionTests.User("LabUser");
        var company = user.CompanyId!.Value; var employee = user.EmployeeId!.Value;
        var product = Guid.NewGuid(); var material = Guid.NewGuid(); var category = Guid.NewGuid();
        var now = new DateTime(2026, 11, 2, 8, 0, 0);
        await Seed("Product", new() { ["ProductId"] = product, ["CompanyId"] = company, ["IsActive"] = true });
        await Seed("Material", new() { ["MaterialId"] = material, ["CompanyId"] = company, ["CategoryId"] = category,
            ["Name"] = "Test material", ["ExternalId"] = "TEST_NV", ["IsActive"] = true });
        var versions = new FormulaVersionService(db, new KeyedMutationLock<Guid>());
        Guid chipFormulaId = Guid.Empty;
        var handler = new UpdateFormulaInformationCommandHandler(db, user, new FormulaWriteService(db, null!), versions,
            new FormulaPricingReviewService(db, db, null!));
        foreach (var (status, delivery, expected) in new[]
                 {
                     ("SampleSent", "chip", true), ("SampleSent", "chip-kg-chip", false),
                     ("SampleSent", "none", false), ("SampleSent", "unknown", false),
                     ("SampleSent", "chip-unknown", false), ("SampleSent", "foreign-chip", false),
                     ("SampleSent", "chip-unsent-kg", true),
                     ("Completed", "chip", false), ("Cancelled", "chip", false),
                     ("Approved", "kg", false), ("Rework", "kg", false), ("Approved", "none", true)
                 })
        {
            var id = Guid.NewGuid(); var request = Guid.NewGuid(); var code = "VU_TEST_" + id.ToString("N");
            if (status == "SampleSent" && delivery == "chip") chipFormulaId = id;
            await Seed("Formula", new() { ["FormulaId"] = id, ["CompanyId"] = company, ["ProductId"] = product,
                ["Status"] = status, ["ExternalId"] = code, ["Name"] = "Test formula", ["IsActive"] = true, ["UpdatedDate"] = now });
            await Seed("SampleRequest", new() { ["SampleRequestId"] = request,
                ["CompanyId"] = delivery == "foreign-chip" ? Guid.NewGuid() : company, ["ProductId"] = product, ["IsActive"] = true });
            await Seed("FormulaMaterial", new() { ["FormulaMaterialId"] = Guid.NewGuid(), ["FormulaId"] = id,
                ["MaterialId"] = material, ["CategoryId"] = category, ["itemType"] = ItemType.Material,
                ["Quantity"] = 1m, ["LineNo"] = 1, ["IsActive"] = true });
            var quantities = delivery switch
            {
                "chip" => new decimal?[] { 0 }, "kg" => [2], "chip-kg-chip" => [0, 2, 0],
                "chip-unknown" => [0, null], "foreign-chip" => [0], "chip-unsent-kg" => [0, 2],
                "unknown" => [null], _ => []
            };
            for (var i = 0; i < quantities.Length; i++)
                await Seed("SampleRequestSampleTrial", new() { ["SampleRequestSampleTrialId"] = Guid.NewGuid(),
                    ["SampleRequestId"] = request, ["FormulaId"] = id, ["IsActive"] = true, ["TrialNo"] = i + 1,
                    ["SentDate"] = delivery == "chip-unsent-kg" && i == 1 ? null : now.AddMinutes(i),
                    ["DeliveredSampleQuantityKg"] = quantities[i] });
            Assert.Equal(expected, await FormulaLastDeliveryReader.ReadCompositionEditableAsync(db, company, id, status, default));
            Assert.False(await FormulaLastDeliveryReader.ReadCompositionEditableAsync(db, Guid.NewGuid(), id, status, default));
            var formula = await db.Formulas.SingleAsync(f => f.FormulaId == id);
            await versions.SaveSnapshotAsync(formula, employee, now, "Sent version", true, default);
            db.ChangeTracker.Clear();
            var result = await handler.Handle(new(id, new UpsertFormulaRequest
            {
                ExternalId = code, Name = "Test formula", ExpectedUpdatedDate = now,
                Materials = [new() { ItemType = ItemType.Material, ItemId = material, Quantity = 2m }]
            }), default);
            Assert.Equal(expected, result.Success);
            db.ChangeTracker.Clear();
            Assert.Equal(status, await db.Formulas.Where(f => f.FormulaId == id).Select(f => f.Status).SingleAsync());
            Assert.Equal(expected ? 2m : 1m, await db.FormulaMaterials.Where(m => m.FormulaId == id && m.IsActive).Select(m => m.Quantity).SingleAsync());
            var history = await db.FormulaVersions.Include(v => v.Items).Where(v => v.FormulaId == id).OrderBy(v => v.VersionNo).ToArrayAsync();
            Assert.Equal(expected ? 2 : 1, history.Length);
            Assert.Equal(1m, Assert.Single(history[0].Items).Quantity);
            if (expected) Assert.Equal(2m, Assert.Single(history[1].Items).Quantity);
            Assert.Equal(quantities.Length, await db.SampleRequestSampleTrials.CountAsync(t => t.FormulaId == id));
        }
        await Seed("ProductPricingVersion", new() { ["ProductPricingVersionId"] = Guid.NewGuid(),
            ["CompanyId"] = company, ["ProductId"] = product, ["SourceFormulaId"] = chipFormulaId,
            ["Status"] = ProductPricingStatus.Approved, ["Currency"] = "VND", ["Version"] = 1,
            ["StandardSellingPrice"] = 100m, ["IsActive"] = true });
        var chipFormula = await db.Formulas.SingleAsync(f => f.FormulaId == chipFormulaId);
        var pricing = new FormulaPricingReviewService(db, db, null!);
        Assert.True(await pricing.RequiresMaterialReviewAsync(chipFormula,
            new() { Materials = [new() { ItemType = ItemType.Material, ItemId = material, Quantity = 3m }] }, company, default));
        Assert.False(await pricing.RequiresMaterialReviewAsync(chipFormula,
            new() { Materials = [new() { ItemType = ItemType.Material, ItemId = material, Quantity = 2m }] }, company, default));
    }
}
