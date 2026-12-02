using HRM.Application.Abstractions.Persistence.PLM.Manufacturing;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Models;
using HRM.Application.Features.PLM.Manufacturing.Services.Access;
using HRM.Application.Features.PLM.Manufacturing.Services.Notifications;
using MediatR;
using HRM.Application.Features.PLM.SaleOrders.DeliverySchedules;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.Manufacturing.Commands.NotifyPromisedDelivery;

internal sealed class NotifyPromisedDeliveryCommandHandler(
    IManufacturingDbContext db,
    ICurrentUser user,
    ICurrentUserPermissionService permissions,
    PromisedDeliveryNotifier notifier, DeliveryScheduleService schedules) : IRequestHandler<NotifyPromisedDeliveryCommand, OperationResult<Guid>>
{
    public async Task<OperationResult<Guid>> Handle(NotifyPromisedDeliveryCommand request, CancellationToken ct)
    {
        var error = ManufacturingAccess.Validate(user, permissions, ApplicationPermissions.PLM.ManageProductionOrders, true);
        if (error is not null) return OperationResult<Guid>.Fail(error);
        var externalId = request.ExternalId?.Trim();
        if (string.IsNullOrEmpty(externalId) || externalId.Length > 200 || request.PromisedDeliveryDate == default)
            return OperationResult<Guid>.Fail("Mã MFG và ngày hứa giao hợp lệ là bắt buộc.");

        var company = user.CompanyId!.Value;
        // Never pick an arbitrary order when a legacy external code is duplicated.
        var orders = await db.MfgProductionOrders.AsNoTracking()
            .Where(o => o.CompanyId == company && o.IsActive && o.ExternalId == externalId)
            .Select(o => new { o.MfgProductionOrderId, o.ExternalId, o.ExpectedDate }).Take(2).ToListAsync(ct);
        if (orders.Count != 1)
            return OperationResult<Guid>.Fail(orders.Count == 0 ? "Không tìm thấy lệnh MFG active trong công ty." : "Mã MFG không duy nhất trong công ty.");
        var order = orders[0];
        if (await schedules.HasSplitManufacturingSchedulesAsync(order.MfgProductionOrderId, ct))
        {
            await using var tx = await db.BeginTransactionAsync(ct);
            await db.LockProductionOrderAsync(order.MfgProductionOrderId, company, ct);
            if (!await db.MfgProductionOrders.AsNoTracking().AnyAsync(o => o.MfgProductionOrderId == order.MfgProductionOrderId
                && o.CompanyId == company && o.IsActive && o.ExternalId == externalId, ct))
                return OperationResult<Guid>.Fail("MFG đã thay đổi. Vui lòng tải lại.");
            var previousDate = await db.MfgProductionOrders.AsNoTracking()
                .Where(o => o.MfgProductionOrderId == order.MfgProductionOrderId && o.CompanyId == company && o.IsActive)
                .Select(o => o.ExpectedDate).SingleAsync(ct);
            var saved = await schedules.SaveCommonManufacturingPromiseAsync(order.MfgProductionOrderId,
                request.PromisedDeliveryDate, tx.TransactionId, ct);
            if (!saved.Success) return OperationResult<Guid>.Fail(saved.Message!);
            var notified = await notifier.PublishAsync(order.MfgProductionOrderId, order.ExternalId, previousDate,
                request.PromisedDeliveryDate.ToDateTime(TimeOnly.MinValue), ct);
            if (!notified.Success) return notified;
            await tx.CommitAsync(ct);
            return notified;
        }
        return await notifier.PublishAsync(order.MfgProductionOrderId, order.ExternalId, order.ExpectedDate,
            request.PromisedDeliveryDate.ToDateTime(TimeOnly.MinValue), ct);
    }
}
