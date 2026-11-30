using System.Reflection;
using System.Text.Json;
using HRM.Application.Abstractions.Persistence.PLM.DeliverySchedules;
using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Models;
using HRM.Application.Features.PLM.SaleOrders.DeliverySchedules;
using HRM.Application.Features.PLM.SaleOrders.DeliverySchedules.Commands.UpdateManufacturingDeliveryPromises;
using HRM.Application.Features.PLM.SaleOrders.DeliverySchedules.Queries.GetManufacturingDeliverySchedules;
using HRM.Domain.Entities.ManufacturingSchema;
using HRM.Domain.Entities.OrderSchema;
using MediatR;

namespace HRM.Application.Tests.Features.PLM.Manufacturing;

public sealed partial class ManufacturingPromiseAtomicSaveTests
{
    private static UpdateManufacturingDeliveryPromisesCommandHandler ExternalHandler(Fixture f, bool readFails = false)
    {
        var permissions = new CurrentUserPermissionService(f.User);
        var reader = new GetManufacturingDeliverySchedulesQueryHandler(f.Mfg, f.User, permissions, f.Service);
        var sender = DispatchProxy.Create<ISender, PromiseReadSender>();
        ((PromiseReadSender)(object)sender).Read = (query, ct) => readFails
            ? Task.FromResult(OperationResult<ManufacturingDeliverySchedulesDto>.Fail("Simulated read failure")) : reader.Handle(query, ct);
        return new(f.Mfg, f.User, permissions, f.Service, sender);
    }

    public class PromiseReadSender : DispatchProxy
    {
        public Func<GetManufacturingDeliverySchedulesQuery, CancellationToken, Task<OperationResult<ManufacturingDeliverySchedulesDto>>> Read { get; set; } = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
            => Read((GetManufacturingDeliverySchedulesQuery)args![0]!, (CancellationToken)args[1]!);
    }

    [Theory]
    [InlineData(null, "2026-12-01")]
    [InlineData("2026-12-01", "2026-12-02")]
    [InlineData("2026-12-01", null)]
    public async Task PatchByMfgCodeCommitsPromiseAndNotificationThenReturnsFreshRevision(string? before, string? after)
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        f.Order.ExpectedDate = new DateTime(2026, 12, 9);
        f.A.PromisedDate = before is null ? null : DateTime.Parse(before);
        var current = (await f.Service.GetAsync(f.Sale.MerchandiseOrderId, f.Detail.MerchandiseOrderDetailId, default))!;
        var request = new UpdateManufacturingDeliveryPromisesCommand(" MFG-test ",
            [new(f.Detail.MerchandiseOrderDetailId, current.Revision,
                [new(f.A.MerchandiseOrderDeliveryScheduleId, after is null ? null : DateOnly.Parse(after))])]);
        var handler = ExternalHandler(f);
        var result = await handler.Handle(request, default);
        Assert.True(result.Success, result.Message);
        Assert.Equal(1, f.Store.Begins); Assert.Equal(0, f.Store.NestedBegins);
        Assert.True(f.Store.Transaction.Committed);
        Assert.Equal(1, f.Notifications!.Count); Assert.False(f.Notifications.WasCommittedDuringPublish);
        Assert.Equal(new DateTime(2026, 12, 9), f.Order.ExpectedDate);
        var detail = Assert.Single(result.Data!.Details);
        Assert.NotEqual(current.Revision, detail.Revision);
        Assert.Equal(after, detail.DeliveryDates.Items.Single(x => x.ScheduleId == f.A.MerchandiseOrderDeliveryScheduleId).PromisedDate?.ToString("yyyy-MM-dd"));
        var repeated = await handler.Handle(request with { Details = [request.Details[0] with { Revision = detail.Revision }] }, default);
        Assert.True(repeated.Success, repeated.Message);
        Assert.Equal(1, f.Notifications.Count); Assert.Equal(1, f.Store.Saves);
    }

    [Theory]
    [InlineData("stale")]
    [InlineData("foreign-mfg")]
    [InlineData("inactive-mfg")]
    [InlineData("duplicate-code")]
    [InlineData("unlinked")]
    [InlineData("foreign-detail")]
    [InlineData("closed")]
    [InlineData("sale")]
    [InlineData("view-only")]
    [InlineData("anonymous")]
    [InlineData("duplicate-detail")]
    [InlineData("duplicate-schedule")]
    [InlineData("unknown-schedule")]
    [InlineData("single")]
    [InlineData("legacy")]
    public async Task PatchByCodeRejectsInvalidScopeOrSingleDayWithoutWriting(string scenario)
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        var current = (await f.Service.GetAsync(f.Sale.MerchandiseOrderId, f.Detail.MerchandiseOrderDetailId, default))!;
        if (scenario == "foreign-mfg") f.Order.CompanyId = Guid.NewGuid();
        if (scenario == "inactive-mfg") f.Order.IsActive = false;
        if (scenario == "foreign-detail") f.Sale.CompanyId = Guid.NewGuid();
        if (scenario == "closed") f.Sale.Status = "Completed";
        if (scenario == "sale") f.User.Roles = ["SaleUser"];
        if (scenario == "anonymous") f.User.IsAuthenticated = false;
        if (scenario == "view-only") { f.User.HasExplicitPermissionSet = true; f.User.Permissions = [ApplicationPermissions.PLM.ViewProductionOrders]; }
        if (scenario == "unlinked") f.Store.Seed<MfgOrderPO>(nameof(f.Mfg.MfgOrderPOs));
        if (scenario == "duplicate-code") f.Store.Seed(nameof(f.Mfg.MfgProductionOrders), f.Order,
            new MfgProductionOrder { MfgProductionOrderId = Guid.NewGuid(), ExternalId = f.Order.ExternalId, CompanyId = f.Order.CompanyId, IsActive = true });
        if (scenario is "single" or "legacy")
        {
            var db = (IDeliveryScheduleDbContext)f.Mfg;
            foreach (var row in db.MerchandiseOrderDeliverySchedules) row.IsActive = scenario == "single" && row == f.A;
            if (scenario == "single") f.A.Quantity = 1000;
            current = (await f.Service.GetAsync(f.Sale.MerchandiseOrderId, f.Detail.MerchandiseOrderDetailId, default))!;
        }
        var item = new DeliveryPromiseDateInput(scenario == "unknown-schedule" ? Guid.NewGuid() : f.A.MerchandiseOrderDeliveryScheduleId, new(2026, 12, 1));
        var detail = new ManufacturingDeliveryPromiseDetailInput(f.Detail.MerchandiseOrderDetailId,
            scenario == "stale" ? new string('0', 64) : current.Revision, scenario == "duplicate-schedule" ? [item, item] : [item]);
        var result = await ExternalHandler(f).Handle(new("MFG-test", scenario == "duplicate-detail" ? [detail, detail] : [detail]), default);
        Assert.False(result.Success);
        Assert.Equal(0, f.Store.Saves); Assert.False(f.Store.Transaction.Committed);
        Assert.Equal(0, f.Notifications!.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultipleDetailsAreCommittedAllOrNothing(bool staleSecond)
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        var db = (IDeliveryScheduleDbContext)f.Mfg;
        var second = new MerchandiseOrderDetail { MerchandiseOrderDetailId = Guid.Parse("ffffffff-ffff-4fff-bfff-ffffffffffff"),
            MerchandiseOrderId = f.Sale.MerchandiseOrderId, MerchandiseOrder = f.Sale, IsActive = true, ExpectedQuantity = 100,
            DeliveryRequestDate = new(2026, 11, 27) };
        var a2 = new MerchandiseOrderDeliverySchedule { MerchandiseOrderDeliveryScheduleId = Guid.NewGuid(), MerchandiseOrderDetailId = second.MerchandiseOrderDetailId,
            MerchandiseOrderDetail = second, IsActive = true, Quantity = 50, RequestedDate = second.DeliveryRequestDate };
        var b2 = new MerchandiseOrderDeliverySchedule { MerchandiseOrderDeliveryScheduleId = Guid.NewGuid(), MerchandiseOrderDetailId = second.MerchandiseOrderDetailId,
            MerchandiseOrderDetail = second, IsActive = true, Quantity = 50, RequestedDate = second.DeliveryRequestDate.AddDays(1) };
        var oldRows = db.MerchandiseOrderDeliverySchedules.ToArray();
        f.Store.Seed(nameof(db.MerchandiseOrderDetails), f.Detail, second);
        f.Store.Seed<MerchandiseOrderDeliverySchedule>(nameof(db.MerchandiseOrderDeliverySchedules), [..oldRows, a2, b2]);
        f.Store.Seed(nameof(f.Mfg.MfgOrderPOs), new MfgOrderPO { MfgProductionOrderId = f.Order.MfgProductionOrderId, ProductionOrder = f.Order,
                MerchandiseOrderDetailId = f.Detail.MerchandiseOrderDetailId, Detail = f.Detail, IsActive = true },
            new MfgOrderPO { MfgProductionOrderId = f.Order.MfgProductionOrderId, ProductionOrder = f.Order,
                MerchandiseOrderDetailId = second.MerchandiseOrderDetailId, Detail = second, IsActive = true });
        var first = (await f.Service.GetAsync(f.Sale.MerchandiseOrderId, f.Detail.MerchandiseOrderDetailId, default))!;
        var next = (await f.Service.GetAsync(f.Sale.MerchandiseOrderId, second.MerchandiseOrderDetailId, default))!;
        var result = await ExternalHandler(f).Handle(new("MFG-test",
            [new(f.Detail.MerchandiseOrderDetailId, first.Revision, [new(f.A.MerchandiseOrderDeliveryScheduleId, new(2026, 12, 1))]),
             new(second.MerchandiseOrderDetailId, staleSecond ? new string('0', 64) : next.Revision, [new(a2.MerchandiseOrderDeliveryScheduleId, new(2026, 12, 3))])]), default);
        Assert.Equal(!staleSecond, result.Success);
        Assert.Equal(!staleSecond, f.Store.Transaction.Committed); Assert.Equal(staleSecond, f.Store.Transaction.RolledBack);
        Assert.Equal(staleSecond ? 1 : 2, f.Notifications!.Count);
        Assert.False(f.Notifications.WasCommittedDuringPublish);
        Assert.Equal(1, f.Store.Begins); Assert.Equal(0, f.Store.NestedBegins);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadBackOrNotificationFailureRollsBackWholePatch(bool publishFailure)
    {
        var f = new Fixture(true); f.Order.ExternalId = "MFG-test";
        var current = (await f.Service.GetAsync(f.Sale.MerchandiseOrderId, f.Detail.MerchandiseOrderDetailId, default))!;
        f.Notifications!.ThrowOnPublish = publishFailure;
        var handler = ExternalHandler(f, readFails: !publishFailure);
        var request = new UpdateManufacturingDeliveryPromisesCommand("MFG-test",
            [new(f.Detail.MerchandiseOrderDetailId, current.Revision, [new(f.A.MerchandiseOrderDeliveryScheduleId, new(2026, 12, 1))])]);
        if (publishFailure) await Assert.ThrowsAsync<InvalidOperationException>(() => handler.Handle(request, default));
        else Assert.False((await handler.Handle(request, default)).Success);
        Assert.False(f.Store.Transaction.Committed); Assert.True(f.Store.Transaction.RolledBack);
    }

    [Fact]
    public void CodePatchRequiresExplicitDateButAcceptsNullForClear()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var detail = Guid.NewGuid(); var schedule = Guid.NewGuid();
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UpdateManufacturingDeliveryPromisesCommand>(
            $$"""{"externalId":"MFG-test","details":[{"detailId":"{{detail}}","revision":"r","items":[{"scheduleId":"{{schedule}}"}]}]}""", options));
        var value = JsonSerializer.Deserialize<UpdateManufacturingDeliveryPromisesCommand>(
            $$"""{"externalId":"MFG-test","details":[{"detailId":"{{detail}}","revision":"r","items":[{"scheduleId":"{{schedule}}","promisedDate":null}]}]}""", options)!;
        Assert.Null(value.Details[0].Items[0].PromisedDate);
    }
}
