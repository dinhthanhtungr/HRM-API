using HRM.Application.Commons.Authorization;
using HRM.Application.Features.PLM.Manufacturing.Commands.NotifyPromisedDelivery;
using HRM.Application.Features.PLM.Manufacturing.Dtos.MfgProductionOrders;
using HRM.Application.Abstractions.Persistence.PLM.DeliverySchedules;

namespace HRM.Application.Tests.Features.PLM.Manufacturing;

public sealed partial class ManufacturingPromiseAtomicSaveTests
{
    private static NotifyPromisedDeliveryCommandHandler CompatibilityHandler(Fixture f)
    {
        var legacy = PromisedDeliveryTestFactory.Create(f.Mfg, f.User);
        f.CommonNotifications = legacy.Capture;
        legacy.Capture.IsCommitted = () => f.Store.Transaction.Committed;
        legacy.Capture.ThrowOnPublish = f.Notifications?.ThrowOnPublish ?? false;
        return new(f.Mfg, f.User, new CurrentUserPermissionService(f.User), legacy.Notifier, f.Service);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task MigratedSingleDayStillOnlyNotifiesWithoutSaving(int count)
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        f.Order.ExpectedDate = new(2026, 12, 5);
        var db = (IDeliveryScheduleDbContext)f.Mfg;
        foreach (var row in db.MerchandiseOrderDeliverySchedules) row.IsActive = count == 1 && row == f.A;
        if (count == 1) f.A.Quantity = 1000;
        var legacy = PromisedDeliveryTestFactory.Create(f.Mfg, f.User);
        var handler = new NotifyPromisedDeliveryCommandHandler(f.Mfg, f.User, new CurrentUserPermissionService(f.User), legacy.Notifier, f.Service);
        var result = await handler.Handle(new() { ExternalId = "MFG-test", PromisedDeliveryDate = new(2026, 12, 7) }, default);
        Assert.True(result.Success, result.Message);
        Assert.Single(legacy.Capture.Published);
        Assert.Equal(0, f.Store.Saves);
        Assert.Equal(0, f.Store.Begins);
        Assert.Equal(new DateTime(2026, 12, 5), f.Order.ExpectedDate);
        Assert.Null(f.A.PromisedDate);
        Assert.Equal(0, f.Notifications!.Count);
    }

    [Fact]
    public async Task LegacyApiOverwritesEverySplitDateAndBothCommonFieldsOnEveryDifferentRequest()
    {
        var f = new Fixture(true);
        f.Order.ExternalId = "MFG-test";
        f.Order.ExpectedDate = new(2026, 12, 5);
        f.A.PromisedDate = new(2026, 12, 3);
        var b = ((IDeliveryScheduleDbContext)f.Mfg).MerchandiseOrderDeliverySchedules.Single(row => row != f.A);
        var request = new NotifyPromisedDeliveryCommand { ExternalId = "MFG-test", PromisedDeliveryDate = new(2026, 12, 7) };
        var handler = CompatibilityHandler(f);
        var result = await handler.Handle(request, default);
        Assert.True(result.Success, result.Message);
        Assert.True(f.Store.Transaction.Committed);
        Assert.Equal(0, f.Store.NestedBegins);
        Assert.Equal(new DateTime(2026, 12, 7), f.A.PromisedDate);
        Assert.Equal(new DateTime(2026, 12, 7), b.PromisedDate);
        Assert.Equal(new DateTime(2026, 12, 7), f.Order.ExpectedDate);
        Assert.Equal(f.Order.ExpectedDate, f.Detail.ExpectedDeliveryDate);
        Assert.Single(f.CommonNotifications!.Published);
        Assert.False(f.CommonNotifications.WasCommittedDuringPublish);
        Assert.Equal(0, f.Notifications!.Count);
        Assert.True((await handler.Handle(request, default)).Success);
        Assert.Single(f.CommonNotifications.Published);
        Assert.True((await handler.Handle(request with { PromisedDeliveryDate = new(2026, 12, 9) }, default)).Success);
        Assert.Equal(2, f.CommonNotifications.Published.Count);
        Assert.Equal(new DateTime(2026, 12, 9), f.Order.ExpectedDate);
        Assert.Equal(f.Order.ExpectedDate, f.Detail.ExpectedDeliveryDate);
        Assert.Equal(f.Order.ExpectedDate, f.A.PromisedDate);
        Assert.Equal(f.Order.ExpectedDate, b.PromisedDate);
    }

    [Fact]
    public async Task MaterializingDisplayedDefaultDoesNotNotifyButActualEditDoes()
    {
        var f = new Fixture(true);
        f.Order.ExpectedDate = new(2026, 12, 5);
        var current = (await f.Service.GetAsync(f.Sale.MerchandiseOrderId, f.Detail.MerchandiseOrderDetailId, default))!;
        Assert.All(current.Items, row => Assert.Null(row.PromisedDate));
        Assert.All(current.DeliveryDates.Items, row => Assert.Equal(new DateOnly(2026, 12, 5), row.PromisedDate));
        Assert.Equal(0, f.Store.Saves);
        await using var tx = await f.Mfg.BeginTransactionAsync(default);
        var dates = current.Items.Select(row => new ManufacturingDeliveryPromiseDate(row.Id,
            row.Id == f.A.MerchandiseOrderDeliveryScheduleId ? new(2026, 12, 7) : new(2026, 12, 5))).ToArray();
        var saved = await f.Service.SaveManufacturingPromisesAsync(f.Order.MfgProductionOrderId,
            [new(f.Sale.MerchandiseOrderId, f.Detail.MerchandiseOrderDetailId, current.Revision, dates)], tx.TransactionId, default);
        Assert.True(saved.Success, saved.Message);
        Assert.Equal(1, f.Notifications!.Count);
        Assert.All(((IDeliveryScheduleDbContext)f.Mfg).MerchandiseOrderDeliverySchedules, row => Assert.NotNull(row.PromisedDate));
        Assert.Equal(new DateTime(2026, 12, 5), f.Detail.ExpectedDeliveryDate);
        Assert.Equal(f.Detail.ExpectedDeliveryDate, f.Order.ExpectedDate);
    }

    [Theory]
    [InlineData("permission")]
    [InlineData("closed")]
    [InlineData("company")]
    public async Task LegacyApiNeverBypassesSplitWriteScope(string scenario)
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        if (scenario == "permission") { f.User.HasExplicitPermissionSet = true; f.User.Permissions = [ApplicationPermissions.PLM.ManageProductionOrders]; }
        if (scenario == "closed") f.Sale.Status = "Completed";
        if (scenario == "company") f.Order.CompanyId = Guid.NewGuid();
        var result = await CompatibilityHandler(f).Handle(new() { ExternalId = "MFG-test", PromisedDeliveryDate = new(2026, 12, 7) }, default);
        Assert.False(result.Success);
        Assert.False(f.Store.Transaction.Committed);
        Assert.Equal(0, f.Store.Saves);
        Assert.Equal(0, f.Notifications!.Count);
    }

    [Fact]
    public async Task NotificationFailurePreventsCompatibilityCommit()
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        f.Notifications!.ThrowOnPublish = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => CompatibilityHandler(f).Handle(new()
            { ExternalId = "MFG-test", PromisedDeliveryDate = new(2026, 12, 7) }, default));
        Assert.False(f.Store.Transaction.Committed);
        Assert.True(f.Store.Transaction.RolledBack);
    }

    [Fact]
    public async Task CommonApiPreservesLegacyUnchangedHeaderConditionWhileOverwritingDates()
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        f.Order.ExpectedDate = new(2026, 12, 5);
        f.A.PromisedDate = new(2026, 12, 7);
        var result = await CompatibilityHandler(f).Handle(new() { ExternalId = "MFG-test", PromisedDeliveryDate = new(2026, 12, 5) }, default);
        Assert.True(result.Success, result.Message);
        Assert.Equal(new DateTime(2026, 12, 5), f.A.PromisedDate);
        Assert.Empty(f.CommonNotifications!.Published);
        Assert.Equal(0, f.Notifications!.Count);
    }

    [Fact]
    public async Task CommonApiRollsBackWhenLegacyAudienceCannotBeResolved()
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        f.Store.Seed<HRM.Domain.Entities.HrSchema.Employee>(nameof(f.Mfg.Employees));
        var result = await CompatibilityHandler(f).Handle(new() { ExternalId = "MFG-test", PromisedDeliveryDate = new(2026, 12, 7) }, default);
        Assert.False(result.Success);
        Assert.False(f.Store.Transaction.Committed);
        Assert.True(f.Store.Transaction.RolledBack);
        Assert.Empty(f.CommonNotifications!.Published);
    }

    [Fact]
    public async Task CommonDateIsExactlyTheRequestEvenWhenEarlierScheduleIsAlreadyAllocated()
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        var db = (IDeliveryScheduleDbContext)f.Mfg;
        var b = db.MerchandiseOrderDeliverySchedules.Single(row => row != f.A);
        f.A.PromisedDate = new(2026, 12, 3); b.PromisedDate = new(2026, 12, 7);
        var delivery = new HRM.Domain.Entities.DeliverySchema.DeliveryOrder { Id = Guid.NewGuid(), CompanyId = f.Order.CompanyId, IsActive = true, Status = "Pending" };
        var delivered = new HRM.Domain.Entities.DeliverySchema.DeliveryOrderDetail { Id = Guid.NewGuid(), DeliveryOrderId = delivery.Id,
            DeliveryOrder = delivery, MerchandiseOrderDetailId = f.Detail.MerchandiseOrderDetailId, Quantity = 1000, IsActive = true };
        f.Store.Seed(nameof(db.DeliveryOrderDetails), delivered);
        f.Store.Seed(nameof(db.DeliveryOrderScheduleAllocations), new HRM.Domain.Entities.DeliverySchema.DeliveryOrderScheduleAllocation
            { DeliveryOrderDetailId = delivered.Id, DeliveryOrderDetail = delivered, MerchandiseOrderDeliveryScheduleId = f.A.MerchandiseOrderDeliveryScheduleId,
                Schedule = f.A, Quantity = 400, IsActive = true },
            new HRM.Domain.Entities.DeliverySchema.DeliveryOrderScheduleAllocation
            { DeliveryOrderDetailId = delivered.Id, DeliveryOrderDetail = delivered, MerchandiseOrderDeliveryScheduleId = b.MerchandiseOrderDeliveryScheduleId,
                Schedule = b, Quantity = 600, IsActive = true });
        var result = await CompatibilityHandler(f).Handle(new() { ExternalId = "MFG-test", PromisedDeliveryDate = new(2026, 12, 10) }, default);
        Assert.True(result.Success, result.Message);
        Assert.Equal(new DateTime(2026, 12, 10), f.Order.ExpectedDate);
        Assert.Equal(f.Order.ExpectedDate, f.Detail.ExpectedDeliveryDate);
        Assert.Equal(new DateTime(2026, 12, 10), f.A.PromisedDate);
        Assert.Equal(new DateTime(2026, 12, 10), b.PromisedDate);
        Assert.Equal(0, f.Notifications!.Count);
    }

    [Fact]
    public async Task CommonDateUpdatesMixedLinkedLegacyLineWithoutCreatingSchedules()
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        var db = (IDeliveryScheduleDbContext)f.Mfg;
        var legacyLine = new HRM.Domain.Entities.OrderSchema.MerchandiseOrderDetail
        { MerchandiseOrderDetailId = Guid.NewGuid(), MerchandiseOrderId = f.Sale.MerchandiseOrderId,
            MerchandiseOrder = f.Sale, ExpectedQuantity = 100, DeliveryRequestDate = new(2026, 12, 1), IsActive = true };
        var links = f.Mfg.MfgOrderPOs.ToArray();
        f.Store.Seed(nameof(db.MerchandiseOrderDetails), f.Detail, legacyLine);
        f.Store.Seed<HRM.Domain.Entities.ManufacturingSchema.MfgOrderPO>(nameof(f.Mfg.MfgOrderPOs),
            [.. links, new() { MfgProductionOrderId = f.Order.MfgProductionOrderId, ProductionOrder = f.Order,
                MerchandiseOrderDetailId = legacyLine.MerchandiseOrderDetailId, Detail = legacyLine, IsActive = true }]);
        var result = await CompatibilityHandler(f).Handle(new() { ExternalId = "MFG-test", PromisedDeliveryDate = new(2026, 12, 10) }, default);
        Assert.True(result.Success, result.Message);
        Assert.Equal(new DateTime(2026, 12, 10), legacyLine.ExpectedDeliveryDate);
        Assert.Equal(new DateTime(2026, 12, 1), legacyLine.DeliveryRequestDate);
        Assert.Equal(2, db.MerchandiseOrderDeliverySchedules.Count());
        Assert.Equal(f.Order.ExpectedDate, f.Detail.ExpectedDeliveryDate);
    }
}
