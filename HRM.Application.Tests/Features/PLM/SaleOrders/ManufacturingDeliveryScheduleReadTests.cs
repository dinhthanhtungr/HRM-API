using HRM.Application.Abstractions.Persistence.PLM.Manufacturing;
using HRM.Application.Commons.Authorization;
using HRM.Application.Features.PLM.SaleOrders.DeliverySchedules.Queries.GetManufacturingDeliverySchedules;
using HRM.Application.Tests.Features.PLM.ProductionOrders;
using HRM.Domain.Entities.ManufacturingSchema;
using HRM.Domain.Enums.Orders;

namespace HRM.Application.Tests.Features.PLM.SaleOrders;

public sealed partial class DeliveryScheduleServiceTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MfgExternalCodeReadReturnsSeparateProductionExpectedDateAndScheduleDates(int count)
    {
        var f = new Fixture();
        if (count < 2) f.B.IsActive = false;
        if (count == 0) f.A.IsActive = false;
        if (count == 1) f.A.Quantity = 1000;
        f.Detail.ExpectedDeliveryDate = new DateTime(2026, 12, 8);
        f.A.PromisedDate = new DateTime(2026, 12, 3);
        var (db, store) = ProductionOrderTestStore.CreateContext<IManufacturingDbContext>();
        var mfg = new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), ExternalId = "MFG-test", CompanyId = f.Company,
            IsActive = true, ExpectedDate = new DateTime(2026, 12, 2) };
        store.Seed(nameof(db.MfgProductionOrders), mfg);
        store.Seed(nameof(db.MfgOrderPOs), new MfgOrderPO { MfgProductionOrderId = mfg.MfgProductionOrderId,
            ProductionOrder = mfg, MerchandiseOrderDetailId = f.Detail.MerchandiseOrderDetailId, Detail = f.Detail, IsActive = true });
        var handler = new GetManufacturingDeliverySchedulesQueryHandler(db, f.User, new CurrentUserPermissionService(f.User), f.Service);
        var result = await handler.Handle(new(" MFG-test "), default);
        Assert.True(result.Success, result.Message);
        Assert.Equal(new DateOnly(2026, 12, 2), result.Data!.ProductionExpectedDate);
        Assert.Equal(mfg.MfgProductionOrderId, result.Data.MfgId);
        var detail = Assert.Single(result.Data.Details);
        Assert.Equal(f.Order.MerchandiseOrderId, detail.OrderId);
        Assert.Equal(f.Detail.MerchandiseOrderDetailId, detail.DetailId);
        Assert.Equal(count > 1 ? DeliveryDateMode.Split : DeliveryDateMode.Single, detail.DeliveryDates.Mode);
        Assert.Equal(count > 1, detail.DeliveryDates.CanUpdatePromises);
        Assert.Equal(count == 0 ? new DateOnly(2026, 12, 8) : new DateOnly(2026, 12, 3), detail.DeliveryDates.Items[0].PromisedDate);
        Assert.Equal(0, store.Saves);
        Assert.Equal(0, f.Store.Saves);
    }

    [Theory]
    [InlineData("foreign-mfg")]
    [InlineData("inactive-mfg")]
    [InlineData("duplicate-code")]
    [InlineData("ownership")]
    [InlineData("ownership-disabled")]
    [InlineData("no-capability")]
    [InlineData("anonymous")]
    [InlineData("empty")]
    [InlineData("too-long")]
    public async Task MfgCodeReadRejectsInvalidCodeCapabilityOrScope(string scenario)
    {
        var f = new Fixture();
        var (db, store) = ProductionOrderTestStore.CreateContext<IManufacturingDbContext>();
        var mfg = new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), ExternalId = "MFG-test",
            CompanyId = scenario == "foreign-mfg" ? Guid.NewGuid() : f.Company, IsActive = scenario != "inactive-mfg" };
        store.Seed<MfgProductionOrder>(nameof(db.MfgProductionOrders), scenario == "duplicate-code"
            ? [mfg, new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), ExternalId = mfg.ExternalId, CompanyId = f.Company, IsActive = true }]
            : [mfg]);
        store.Seed(nameof(db.MfgOrderPOs), new MfgOrderPO { MfgProductionOrderId = mfg.MfgProductionOrderId,
            ProductionOrder = mfg, MerchandiseOrderDetailId = f.Detail.MerchandiseOrderDetailId, Detail = f.Detail, IsActive = true });
        if (scenario.StartsWith("ownership"))
        {
            f.User.Roles = ["SaleUser"]; f.User.HasExplicitPermissionSet = true;
            f.User.Permissions = [ApplicationPermissions.PLM.ViewProductionOrders];
            f.Scope.CustomerId = Guid.NewGuid();
            if (scenario == "ownership-disabled") f.Options.Value.EnableMultiScheduleUi = false;
        }
        if (scenario == "no-capability") f.User.HasExplicitPermissionSet = true;
        if (scenario == "anonymous") f.User.IsAuthenticated = false;
        var code = scenario == "empty" ? " " : scenario == "too-long" ? new string('x', 201) : "MFG-test";
        var result = await new GetManufacturingDeliverySchedulesQueryHandler(db, f.User, new CurrentUserPermissionService(f.User), f.Service)
            .Handle(new(code), default);
        Assert.False(result.Success);
        Assert.Null(result.Data);
        Assert.Equal(0, store.Saves);
    }

    [Fact]
    public async Task MfgCodeReadKeepsMultipleLinkedDetailsAndFiltersInactiveOrForeignLinks()
    {
        var f = new Fixture(); var second = new Fixture();
        var (db, store) = ProductionOrderTestStore.CreateContext<IManufacturingDbContext>();
        var mfg = new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), ExternalId = "MFG-test", CompanyId = f.Company, IsActive = true };
        store.Seed(nameof(db.MfgProductionOrders), mfg);
        // Use the same current company for the second linked order.
        second.Order.CompanyId = f.Company;
        f.Store.Seed(nameof(f.Db.MerchandiseOrders), f.Order, second.Order);
        f.Store.Seed(nameof(f.Db.MerchandiseOrderDetails), f.Detail, second.Detail);
        var foreign = new Fixture(); foreign.Order.CompanyId = Guid.NewGuid();
        store.Seed(nameof(db.MfgOrderPOs), new MfgOrderPO { MfgProductionOrderId = mfg.MfgProductionOrderId, Detail = f.Detail, IsActive = true },
            new MfgOrderPO { MfgProductionOrderId = mfg.MfgProductionOrderId, Detail = second.Detail, IsActive = true },
            new MfgOrderPO { MfgProductionOrderId = mfg.MfgProductionOrderId, Detail = foreign.Detail, IsActive = true });
        var result = await new GetManufacturingDeliverySchedulesQueryHandler(db, f.User, new CurrentUserPermissionService(f.User), f.Service)
            .Handle(new("MFG-test"), default);
        Assert.True(result.Success, result.Message);
        Assert.Equal(2, result.Data!.Details.Count);
        Assert.Null(result.Data.ProductionExpectedDate);
        Assert.Contains(result.Data.Details, x => x.DetailId == second.Detail.MerchandiseOrderDetailId);
        Assert.DoesNotContain(result.Data.Details, x => x.DetailId == foreign.Detail.MerchandiseOrderDetailId);
    }

    [Fact]
    public async Task InternalMfgWithoutOrderLinksReturnsItsProductionDateAndEmptyDetails()
    {
        var f = new Fixture();
        var (db, store) = ProductionOrderTestStore.CreateContext<IManufacturingDbContext>();
        store.Seed(nameof(db.MfgProductionOrders), new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), ExternalId = "MFG-internal", CompanyId = f.Company, IsActive = true });
        var result = await new GetManufacturingDeliverySchedulesQueryHandler(db, f.User, new CurrentUserPermissionService(f.User), f.Service)
            .Handle(new("MFG-internal"), default);
        Assert.True(result.Success, result.Message);
        Assert.Empty(result.Data!.Details);
    }
}
