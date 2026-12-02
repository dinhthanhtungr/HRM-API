using System.Text.Json;
using HRM.Application.Abstractions.Persistence.PLM.Manufacturing;
using HRM.Application.Commons.Authorization;
using HRM.Application.Features.PLM.Manufacturing.Queries.GetMfgAuditHistory;
using HRM.Application.Features.PLM.Manufacturing.Services.Formulas;
using HRM.Application.Features.PLM.Shared.Authorization;
using HRM.Application.Tests.Features.PLM.ProductionOrders;
using HRM.Domain.Entities.ManufacturingSchema;
using HRM.Domain.Enums.Formulas;
using Xunit;

namespace HRM.Application.Tests.Features.PLM.Manufacturing;

public sealed class MfgAuditHistoryTests
{
    [Fact]
    public async Task Read_NonDeveloperIsRejectedBeforeDatabaseAccess()
    {
        var user = new ProductionOrderCreationTests.TestUser { Roles = ["LabUser"],
            HasExplicitPermissionSet = true, Permissions = [ApplicationPermissions.PLM.ViewProductionOrders] };
        var result = await new GetMfgAuditHistoryQueryHandler(null!, user,
            new CurrentUserPermissionService(user), null!).Handle(new(Guid.NewGuid()), default);
        Assert.False(result.Success);
        Assert.Null(result.Data);
    }

    [Theory]
    [InlineData("PLPUUser", false)]
    [InlineData("LabUser", false)]
    [InlineData("Admin", false)]
    [InlineData("President", false)]
    [InlineData("SaleUser", false)]
    [InlineData("Developer", true)]
    public async Task Read_OnlyDeveloperCanReadEvenWithExplicitPermissions(string role, bool expected)
    {
        var user = new ProductionOrderCreationTests.TestUser { Roles = [role], HasExplicitPermissionSet = true,
            Permissions = [ApplicationPermissions.PLM.ViewProductionOrders, ApplicationPermissions.PLM.ViewFormulaMaterials,
                ApplicationPermissions.PLM.ManageManufacturingAdjustments] };
        var (db, store) = ProductionOrderTestStore.CreateContext<IManufacturingDbContext>();
        var order = new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), CompanyId = user.CompanyId!.Value, IsActive = true };
        store.Seed(nameof(db.MfgProductionOrders), order);
        store.Seed(nameof(db.MfgAuditLogs), new MfgAuditLog { CompanyId = order.CompanyId,
            MfgProductionOrderId = order.MfgProductionOrderId, EntityType = nameof(ManufacturingFormulaAdjustment) });
        var permissions = new CurrentUserPermissionService(user);
        var result = await new GetMfgAuditHistoryQueryHandler(db, user, permissions, new PLMFieldVisibilityService(permissions))
            .Handle(new(order.MfgProductionOrderId), default);
        Assert.Equal(expected, result.Success);
        if (expected) Assert.Equal(1, result.Data!.TotalCount);
        else Assert.Null(result.Data);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Read_PreservesActorAndNullClear_AndMasksHistoricalPrices(bool price)
    {
        var user = new ProductionOrderCreationTests.TestUser { Roles = ["Developer"], HasExplicitPermissionSet = true };
        user.Permissions = price ? [ApplicationPermissions.PLM.ViewProductionOrders, ApplicationPermissions.PLM.ViewFormulaMaterials,
            ApplicationPermissions.PLM.ViewFormulaPrices] : [ApplicationPermissions.PLM.ViewProductionOrders, ApplicationPermissions.PLM.ViewFormulaMaterials];
        var (db, store) = ProductionOrderTestStore.CreateContext<IManufacturingDbContext>();
        var order = new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), CompanyId = user.CompanyId!.Value, IsActive = true };
        store.Seed(nameof(db.MfgProductionOrders), order);
        store.Seed(nameof(db.MfgAuditLogs), new MfgAuditLog {
            CompanyId = order.CompanyId, MfgProductionOrderId = order.MfgProductionOrderId,
            EntityType = nameof(ManufacturingFormulaMaterial), PerformedBy = user.EmployeeId, ActorAccountSnapshot = "original-account",
            OldValues = JsonSerializer.SerializeToDocument(new { Quantity = .4m, LotNo = "LOT-A", UnitPrice = 123 }),
            NewValues = JsonSerializer.SerializeToDocument(new { Quantity = .6m, LotNo = (string?)null, UnitPrice = 456 }) });
        var permissions = new CurrentUserPermissionService(user);
        var result = await new GetMfgAuditHistoryQueryHandler(db, user, permissions, new PLMFieldVisibilityService(permissions))
            .Handle(new(order.MfgProductionOrderId), default);
        Assert.True(result.Success, result.Message);
        var log = Assert.Single(result.Data!.Items);
        Assert.Equal(user.EmployeeId, log.PerformedBy);
        Assert.Equal("original-account", log.ActorAccountSnapshot);
        Assert.Equal(.4m, log.OldValues!.Value.GetProperty("Quantity").GetDecimal());
        Assert.Equal(JsonValueKind.Null, log.NewValues!.Value.GetProperty("LotNo").ValueKind);
        Assert.Equal(price, log.NewValues.Value.TryGetProperty("UnitPrice", out _));
    }

    [Theory]
    [InlineData("anonymous")]
    [InlineData("permission")]
    [InlineData("company")]
    [InlineData("page")]
    public async Task Read_RejectsUnauthorizedAndInvalidScope(string reason)
    {
        var user = new ProductionOrderCreationTests.TestUser { Roles = ["Developer"] };
        var (db, store) = ProductionOrderTestStore.CreateContext<IManufacturingDbContext>();
        var id = Guid.NewGuid();
        store.Seed(nameof(db.MfgProductionOrders), new MfgProductionOrder { MfgProductionOrderId = id, IsActive = true,
            CompanyId = reason == "company" ? Guid.NewGuid() : user.CompanyId!.Value });
        if (reason == "anonymous") user.IsAuthenticated = false;
        if (reason == "permission") { user.HasExplicitPermissionSet = true; user.Permissions = []; }
        var permissions = new CurrentUserPermissionService(user);
        var result = await new GetMfgAuditHistoryQueryHandler(db, user, permissions, new PLMFieldVisibilityService(permissions))
            .Handle(new(id, reason == "page" ? int.MaxValue : 1), default);
        Assert.False(result.Success);
    }

    [Fact]
    public void Version_BeforeEditRetainsActor_AndSeparatesProductQualitiesAndMaterialLots()
    {
        var formula = new ManufacturingFormula { ManufacturingFormulaId = Guid.NewGuid(), Name = "unchanged", Status = "Approved" };
        var product = Guid.NewGuid();
        var material = Guid.NewGuid();
        foreach (var pair in new[] { (ItemType.Product, .3m), (ItemType.ProductFailure, .2m), (ItemType.Material, .4m), (ItemType.Material, .1m) })
            formula.ManufacturingFormulaMaterials.Add(new() { IsActive = true, itemType = pair.Item1,
                ProductId = pair.Item1 is ItemType.Product or ItemType.ProductFailure ? product : null,
                MaterialId = pair.Item1 == ItemType.Material ? material : null, Quantity = pair.Item2 });
        var before = ManufacturingFormulaVersionWriter.CaptureItems(formula);
        formula.ManufacturingFormulaMaterials.First().Quantity = .8m;
        var employee = Guid.NewGuid();
        var version = ManufacturingFormulaVersionWriter.SnapshotBeforeEdit(formula, DateTime.Now, null,
            employee, "plpu", before, updateFormulaName: false);
        Assert.Equal(employee, version.ChangedBy);
        Assert.Equal("plpu", version.ChangedByAccountSnapshot);
        Assert.Equal("Approved", version.Status);
        Assert.Equal("unchanged", formula.Name);
        Assert.Equal(new[] { .3m, .2m, .4m, .1m }, version.Items.Select(x => x.Quantity));
        Assert.Equal(2, version.Items.Count(x => x.ProductId == product));
        Assert.Contains(version.Items, x => x.itemType == ItemType.ProductFailure);
    }
}
