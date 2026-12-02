using HRM.Application.Abstractions.Persistence.PLM.Manufacturing;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Models;
using HRM.Application.Commons.Pagination;
using HRM.Application.Features.PLM.Manufacturing.Services.Access;
using HRM.Application.Features.PLM.Shared.Authorization;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.Manufacturing.Queries.GetMfgAuditHistory;

internal sealed class GetMfgAuditHistoryQueryHandler(IManufacturingDbContext db, ICurrentUser user,
    ICurrentUserPermissionService permissions, IPLMFieldVisibilityService visibility)
    : IRequestHandler<GetMfgAuditHistoryQuery, OperationResult<PagedResult<MfgAuditHistoryDto>>>
{
    public async Task<OperationResult<PagedResult<MfgAuditHistoryDto>>> Handle(GetMfgAuditHistoryQuery request, CancellationToken ct)
    {
        var error = ManufacturingAccess.Validate(user, permissions, ApplicationPermissions.PLM.ViewProductionOrders);
        if (error is not null) return Fail(error);
        if (!user.IsInAnyRole(ApplicationRoleSets.PLM.ManufacturingAuditViewers))
            return Fail("Bạn không có quyền xem lịch sử thao tác lệnh sản xuất.");
        var skip = ((long)request.PageNumber - 1) * request.PageSize;
        if (request.OrderId == Guid.Empty || request.PageNumber < 1 || request.PageSize is < 1 or > 100 || skip > int.MaxValue)
            return Fail("Phân trang lịch sử không hợp lệ.");
        var company = user.CompanyId!.Value;
        if (!await db.MfgProductionOrders.AsNoTracking().AnyAsync(x => x.MfgProductionOrderId == request.OrderId
            && x.CompanyId == company && x.IsActive, ct)) return Fail("Không tìm thấy lệnh sản xuất trong công ty.");
        var query = db.MfgAuditLogs.AsNoTracking().Where(x => x.CompanyId == company && x.MfgProductionOrderId == request.OrderId);
        if (!visibility.CanViewFormulaMaterials())
            query = query.Where(x => x.EntityType == "MfgProductionOrder" || x.EntityType == "SchedualMfg" || x.EntityType == "MfgOperationSchedule");
        if (user.IsInAnyRole(ApplicationRoleSets.PLM.ManufacturingAdjustmentExcludedRoles))
            query = query.Where(x => x.EntityType != "ManufacturingFormulaAdjustment"
                && x.EntityType != "ManufacturingFormulaAdjustmentBatch" && x.EntityType != "ManufacturingFormulaAdjustmentItem");
        var count = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(x => x.PerformedAtUtc).ThenByDescending(x => x.Id)
            .Skip((int)skip).Take(request.PageSize).ToListAsync(ct);
        var prices = visibility.CanViewFormulaPrices();
        var data = rows.Select(x => new MfgAuditHistoryDto(x.Id, x.Action, x.EntityType, x.RecordId,
            x.ManufacturingFormulaId, x.PerformedBy, x.ActorAccountSnapshot, x.PerformedAtUtc,
            x.CorrelationId, MfgAuditVisibility.Mask(x.OldValues, prices), MfgAuditVisibility.Mask(x.NewValues, prices),
            MfgAuditVisibility.Mask(x.Metadata, prices))).ToArray();
        return OperationResult<PagedResult<MfgAuditHistoryDto>>.Ok(new PagedResult<MfgAuditHistoryDto>(data, count, request.PageNumber, request.PageSize));
    }

    private static OperationResult<PagedResult<MfgAuditHistoryDto>> Fail(string error)
        => OperationResult<PagedResult<MfgAuditHistoryDto>>.Fail(error);
}
