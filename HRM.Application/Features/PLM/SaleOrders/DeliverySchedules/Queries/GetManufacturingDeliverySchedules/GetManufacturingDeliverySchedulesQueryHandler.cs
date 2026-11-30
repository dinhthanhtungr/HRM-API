using HRM.Application.Abstractions.Persistence.PLM.Manufacturing;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Models;
using HRM.Application.Features.PLM.Manufacturing.Services.Access;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SaleOrders.DeliverySchedules.Queries.GetManufacturingDeliverySchedules;

/// <summary>Tra lịch theo mã MFG trong công ty, giữ từng dòng đơn và phạm vi đọc lịch hiện hành.</summary>
internal sealed class GetManufacturingDeliverySchedulesQueryHandler(IManufacturingDbContext db,
    ICurrentUser user, ICurrentUserPermissionService permissions, DeliveryScheduleService schedules)
    : IRequestHandler<GetManufacturingDeliverySchedulesQuery, OperationResult<ManufacturingDeliverySchedulesDto>>
{
    public async Task<OperationResult<ManufacturingDeliverySchedulesDto>> Handle(GetManufacturingDeliverySchedulesQuery request, CancellationToken ct)
    {
        var access = ManufacturingAccess.Validate(user, permissions, ApplicationPermissions.PLM.ViewProductionOrders, true);
        if (access is not null) return OperationResult<ManufacturingDeliverySchedulesDto>.Fail(access);
        var code = request.ExternalId?.Trim();
        if (string.IsNullOrEmpty(code) || code.Length > 200)
            return OperationResult<ManufacturingDeliverySchedulesDto>.Fail("Mã MFG phải có từ 1 đến 200 ký tự.");
        var orders = await db.MfgProductionOrders.AsNoTracking()
            .Where(x => x.CompanyId == user.CompanyId && x.IsActive && x.ExternalId == code)
            .Select(x => new { x.MfgProductionOrderId, x.ExternalId, x.ExpectedDate }).Take(2).ToListAsync(ct);
        if (orders.Count != 1)
            return OperationResult<ManufacturingDeliverySchedulesDto>.Fail(orders.Count == 0
                ? "Không tìm thấy MFG trong công ty." : "Mã MFG không duy nhất trong công ty.");
        var order = orders[0];
        var links = await db.MfgOrderPOs.AsNoTracking()
            .Where(x => x.MfgProductionOrderId == order.MfgProductionOrderId && x.IsActive
                && x.Detail.IsActive && x.Detail.MerchandiseOrder.IsActive && x.Detail.MerchandiseOrder.CompanyId == user.CompanyId)
            .Select(x => new { OrderId = x.Detail.MerchandiseOrderId, DetailId = x.Detail.MerchandiseOrderDetailId,
                OrderExternalId = x.Detail.MerchandiseOrder.ExternalId, ProductCode = x.Detail.ProductExternalIdSnapshot })
            .Distinct().OrderBy(x => x.OrderId).ThenBy(x => x.DetailId).ToListAsync(ct);
        var details = new List<ManufacturingDeliveryScheduleDetailDto>();
        foreach (var link in links)
        {
            // Scope check remains active even when schedule UI is disabled; do not expose linked IDs via a feature flag.
            if (!await schedules.CanReadDetailAsync(link.OrderId, link.DetailId, ct))
                return OperationResult<ManufacturingDeliverySchedulesDto>.Fail("Không có quyền xem các dòng đơn liên kết với MFG.");
            var workspace = await schedules.GetAsync(link.OrderId, link.DetailId, ct);
            if (workspace is null)
                return OperationResult<ManufacturingDeliverySchedulesDto>.Fail("Không có quyền xem các dòng đơn liên kết với MFG.");
            var dates = workspace.DeliveryDates with { CanUpdatePromises = workspace.CanEditPromise && workspace.Items.Count > 1 };
            details.Add(new(link.OrderId, link.DetailId, link.OrderExternalId, link.ProductCode, workspace.Revision, dates));
        }
        return OperationResult<ManufacturingDeliverySchedulesDto>.Ok(new ManufacturingDeliverySchedulesDto(order.MfgProductionOrderId, order.ExternalId,
            order.ExpectedDate.HasValue ? DateOnly.FromDateTime(order.ExpectedDate.Value) : null, details));
    }
}
