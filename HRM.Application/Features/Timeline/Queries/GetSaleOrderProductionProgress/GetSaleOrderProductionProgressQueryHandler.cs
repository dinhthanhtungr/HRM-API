using HRM.Application.Abstractions.Persistence.PLM.Manufacturing;
using HRM.Application.Abstractions.Persistence.Timeline;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Models;
using HRM.Application.Features.CRM.CustomerCare.Visibility;
using HRM.Application.Features.Timeline.Dtos;
using HRM.Application.Features.Timeline.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.Timeline.Queries.GetSaleOrderProductionProgress;

internal sealed class GetSaleOrderProductionProgressQueryHandler(ITimelineDbContext db, IManufacturingDbContext manufacturing,
    ICurrentUser user, ICustomerVisibilityService visibility)
    : IRequestHandler<GetSaleOrderProductionProgressQuery, OperationResult<SaleOrderProductionProgressDto>>
{
    public async Task<OperationResult<SaleOrderProductionProgressDto>> Handle(GetSaleOrderProductionProgressQuery request, CancellationToken ct)
    {
        if (!ProductionProgressAccess.CanView(user) || user.CompanyId is not { } company || company == Guid.Empty
            || user.EmployeeId is not { } employee || employee == Guid.Empty || request.OrderId == Guid.Empty || request.DetailId == Guid.Empty)
            return Fail();
        var scope = await visibility.BuildReadScopeAsync(ct);
        if (scope.CompanyId != company || scope.EmployeeId != employee) return Fail();
        var orders = visibility.ApplyMerchandiseOrderVisibility(db.MerchandiseOrders.AsNoTracking(), db.Customers.AsNoTracking(), scope)
            .Where(x => x.CompanyId == company && x.IsActive && x.MerchandiseOrderId == request.OrderId);
        if (!await db.MerchandiseOrderDetails.AsNoTracking().AnyAsync(x => x.IsActive && x.MerchandiseOrderDetailId == request.DetailId
            && x.MerchandiseOrderId == request.OrderId && orders.Any(o => o.MerchandiseOrderId == x.MerchandiseOrderId), ct)) return Fail();
        var mfgs = await db.MfgOrderPOs.AsNoTracking().Where(x => x.IsActive && x.MerchandiseOrderDetailId == request.DetailId
            && x.ProductionOrder.CompanyId == company && x.ProductionOrder.IsActive)
            .Select(x => new { Id = x.MfgProductionOrderId, Code = x.ProductionOrder.ExternalId, x.ProductionOrder.Status }).Distinct()
            .OrderBy(x => x.Code).ThenBy(x => x.Id).ToListAsync(ct);
        var ids = mfgs.Select(x => x.Id).ToArray();
        var events = await db.EventLogs.AsNoTracking().Where(x => x.IsActive && x.CompanyId == company && ids.Contains(x.SourceId))
            .Select(x => new ProductionProgressStatus(x.SourceId, x.Status, x.CreatedDate)).ToListAsync(ct);
        var reports = await ProductionProgressReportReader.ReadAsync(manufacturing, company, ids, ct);
        return OperationResult<SaleOrderProductionProgressDto>.Ok(new SaleOrderProductionProgressDto(request.OrderId, request.DetailId,
            mfgs.Select(x => new ProductionProgressMfgDto(x.Id, x.Code, x.Status,
                ProductionProgressRules.Stages(x.Status, events.Where(e => e.MfgId == x.Id)), ProductionProgressRules.HasWarning(x.Status),
                reports.ByMfg.GetValueOrDefault(x.Id) ?? [])).ToArray(), reports.Limited));
    }
    private static OperationResult<SaleOrderProductionProgressDto> Fail() => OperationResult<SaleOrderProductionProgressDto>.Fail("Không có quyền xem tiến độ dòng đơn này.");
}
