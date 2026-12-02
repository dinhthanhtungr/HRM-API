using HRM.Application.Abstractions.Persistence.PLM.Manufacturing;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Models;
using HRM.Application.Features.PLM.Manufacturing.Dtos.MfgProductionOrders;
using HRM.Application.Features.PLM.Manufacturing.Services.Access;
using HRM.Application.Features.PLM.Manufacturing.Services.Notifications;
using HRM.Application.Features.PLM.SaleOrders.DeliverySchedules.Queries.GetManufacturingDeliverySchedules;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SaleOrders.DeliverySchedules.Commands.UpdateManufacturingDeliveryPromises;

/// <summary>Ghi ngày hứa nhiều đợt theo mã MFG; toàn bộ lịch và notification/outbox cùng transaction.</summary>
internal sealed class UpdateManufacturingDeliveryPromisesCommandHandler(IManufacturingDbContext db,
    ICurrentUser user, ICurrentUserPermissionService permissions, DeliveryScheduleService schedules, ISender sender,
    PromisedDeliveryNotifier notifier)
    : IRequestHandler<UpdateManufacturingDeliveryPromisesCommand, OperationResult<ManufacturingDeliverySchedulesDto>>
{
    public async Task<OperationResult<ManufacturingDeliverySchedulesDto>> Handle(UpdateManufacturingDeliveryPromisesCommand request, CancellationToken ct)
    {
        var access = ManufacturingAccess.Validate(user, permissions, ApplicationPermissions.PLM.ViewProductionOrders, true);
        if (access is not null) return OperationResult<ManufacturingDeliverySchedulesDto>.Fail(access);
        if (!schedules.UiEnabled || !permissions.HasPermission(ApplicationPermissions.PLM.EditPromisedDeliverySchedule))
            return OperationResult<ManufacturingDeliverySchedulesDto>.Fail("Chưa bật lịch giao hoặc không có quyền sửa ngày hứa.");
        var code = request.ExternalId?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length > 200 || request.Details is null || request.Details.Count is < 1 or > 100
            || request.Details.Any(x => x is null || x.DetailId == Guid.Empty || string.IsNullOrWhiteSpace(x.Revision) || x.Revision.Length != 64
                || x.Items is null || x.Items.Count is < 1 or > 100
                || x.Items.Any(i => i is null || i.ScheduleId == Guid.Empty || i.PromisedDate == default(DateOnly))
                || x.Items.Select(i => i.ScheduleId).Distinct().Count() != x.Items.Count)
            || request.Details.Select(x => x.DetailId).Distinct().Count() != request.Details.Count)
            return OperationResult<ManufacturingDeliverySchedulesDto>.Fail("Mã MFG, dòng đơn, revision hoặc ngày hứa không hợp lệ.");
        var orders = await db.MfgProductionOrders.AsNoTracking()
            .Where(x => x.CompanyId == user.CompanyId && x.IsActive && x.ExternalId == code)
            .Select(x => x.MfgProductionOrderId).Take(2).ToListAsync(ct);
        if (orders.Count != 1)
            return OperationResult<ManufacturingDeliverySchedulesDto>.Fail(orders.Count == 0
                ? "Không tìm thấy MFG trong công ty." : "Mã MFG không duy nhất trong công ty.");

        await using var tx = await db.BeginTransactionAsync(ct);
        await db.LockProductionOrderAsync(orders[0], user.CompanyId!.Value, ct);
        if (!await db.MfgProductionOrders.AsNoTracking().AnyAsync(x => x.MfgProductionOrderId == orders[0]
            && x.CompanyId == user.CompanyId && x.IsActive && x.ExternalId == code, ct))
            return OperationResult<ManufacturingDeliverySchedulesDto>.Fail("MFG đã thay đổi. Vui lòng tải lại.");
        var ids = request.Details.Select(x => x.DetailId).ToArray();
        var links = await db.MfgOrderPOs.AsNoTracking()
            .Where(x => x.MfgProductionOrderId == orders[0] && x.IsActive && ids.Contains(x.MerchandiseOrderDetailId)
                && x.Detail.IsActive && x.Detail.MerchandiseOrder.IsActive && x.Detail.MerchandiseOrder.CompanyId == user.CompanyId)
            .Select(x => new { DetailId = x.Detail.MerchandiseOrderDetailId, OrderId = x.Detail.MerchandiseOrderId })
            .Distinct().ToListAsync(ct);
        if (links.Count != request.Details.Count)
            return OperationResult<ManufacturingDeliverySchedulesDto>.Fail("Dòng đơn không thuộc MFG trong công ty hoặc đã bị gỡ.");
        var baseline = new Dictionary<Guid, DeliveryScheduleWorkspaceDto>();
        foreach (var link in links.OrderBy(link => link.DetailId))
        {
            var workspace = await schedules.GetAsync(link.OrderId, link.DetailId, ct);
            if (workspace is null) return OperationResult<ManufacturingDeliverySchedulesDto>.Fail("Không có quyền đọc lịch liên kết.");
            baseline.Add(link.DetailId, workspace);
        }
        var patches = request.Details.Select(x => new ManufacturingDeliveryPromisePatch(
            links.Single(l => l.DetailId == x.DetailId).OrderId, x.DetailId, x.Revision,
            x.Items.Select(i => new ManufacturingDeliveryPromiseDate(i.ScheduleId, i.PromisedDate)).ToArray())).ToArray();
        var saved = await schedules.SaveManufacturingPromisesAsync(orders[0], patches, tx.TransactionId, ct,
            publishNotifications: false);
        if (!saved.Success) return OperationResult<ManufacturingDeliverySchedulesDto>.Fail(saved.Message!);
        // PATCH theo mã MFG dùng nguyên publisher cũ: audience, nội dung, payload và điều kiện ngày mới khác/null.
        var transitions = new HashSet<(DateOnly? Before, DateOnly? After)>();
        foreach (var link in links)
        {
            var after = await schedules.GetAsync(link.OrderId, link.DetailId, ct);
            if (after is null) return OperationResult<ManufacturingDeliverySchedulesDto>.Fail("Không thể đọc lại lịch đã lưu.");
            var before = baseline[link.DetailId];
            foreach (var row in after.Items)
            {
                var previous = before.Items.Single(item => item.Id == row.Id);
                transitions.Add((previous.PromisedDate ?? before.LegacyPromisedDate,
                    row.PromisedDate ?? after.LegacyPromisedDate));
            }
        }
        foreach (var change in transitions.Where(change => change.After.HasValue && change.Before != change.After)
            .OrderBy(change => change.Before).ThenBy(change => change.After))
        {
            var notified = await notifier.PublishAsync(orders[0], code,
                change.Before?.ToDateTime(TimeOnly.MinValue), change.After?.ToDateTime(TimeOnly.MinValue), ct);
            if (!notified.Success) return OperationResult<ManufacturingDeliverySchedulesDto>.Fail(notified.Message!);
        }
        var output = await sender.Send(new GetManufacturingDeliverySchedulesQuery(code), ct);
        if (!output.Success || output.Data is null) return OperationResult<ManufacturingDeliverySchedulesDto>.Fail(output.Message ?? "Không thể đọc lại lịch; thay đổi đã hoàn tác.");
        await tx.CommitAsync(ct);
        return output;
    }
}
