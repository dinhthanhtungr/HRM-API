using HRM.Application.Abstractions.Persistence.PLM.Manufacturing;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Models;
using HRM.Application.Features.PLM.Manufacturing.Dtos;
using HRM.Application.Features.PLM.Manufacturing.Services.Access;
using HRM.Application.Features.PLM.Shared.Authorization;
using HRM.Domain.Entities.ManufacturingSchema;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.Manufacturing.Services.Audit;

internal sealed class MfgAuditActivityReader(IManufacturingDbContext db, ICurrentUser user,
    ICurrentUserPermissionService permissions, IPLMFieldVisibilityService visibility)
{
    public async Task<OperationResult<MfgAuditActivityPageDto>> ListAsync(Guid orderId, Guid? cursor,
        int pageSize, string filter, CancellationToken ct)
    {
        var error = await ValidateAsync(orderId, ct);
        if (error is not null) return OperationResult<MfgAuditActivityPageDto>.Fail(error);
        if (pageSize is < 1 or > 50 || filter is not ("all" or "changes" or "pdf") || cursor == Guid.Empty)
            return OperationResult<MfgAuditActivityPageDto>.Fail("Bộ lọc hoặc phân trang lịch sử không hợp lệ.");
        var source = Scope(orderId).Where(MfgAuditActivityFields.Relevant());
        var grouped = source.GroupBy(x => new { Key = x.CorrelationId == Guid.Empty ? x.Id : x.CorrelationId,
            Actor = x.PerformedBy ?? Guid.Empty })
            .Select(g => new { g.Key.Key, g.Key.Actor, At = g.Max(x => x.PerformedAtUtc), Pdf = g.Any(x => x.Action == "PdfGenerated") });
        if (filter != "all") grouped = grouped.Where(x => x.Pdf == (filter == "pdf"));
        if (cursor.HasValue)
        {
            var anchor = await source.FirstOrDefaultAsync(x => x.Id == cursor.Value, ct);
            if (anchor is null) return OperationResult<MfgAuditActivityPageDto>.Fail("Mốc lịch sử không hợp lệ.");
            var at = anchor.PerformedAtUtc; var key = Key(anchor); var actor = anchor.PerformedBy ?? Guid.Empty;
            grouped = grouped.Where(x => x.At < at || x.At == at && (x.Key.CompareTo(key) < 0
                || x.Key == key && x.Actor.CompareTo(actor) < 0));
        }
        var result = new List<MfgAuditActivityDto>();
        var offset = 0;
        // Page whole transactions. Scan past net-zero replacements without returning empty or misleading entries.
        while (result.Count <= pageSize)
        {
            var keys = await grouped.OrderByDescending(x => x.At).ThenByDescending(x => x.Key).ThenByDescending(x => x.Actor)
                .Skip(offset).Take(pageSize + 1).ToArrayAsync(ct);
            if (keys.Length == 0) break;
            offset += keys.Length;
            var ids = keys.Select(x => x.Key).ToArray();
            var rows = await source.Where(x => ids.Contains(x.CorrelationId) || x.CorrelationId == Guid.Empty && ids.Contains(x.Id)).ToListAsync(ct);
            var projected = await ProjectAsync(rows, false, ct);
            foreach (var key in keys)
                if (projected.TryGetValue((key.Key, key.Actor), out var activity)
                    && (activity.ChangeCount > 0 || activity.Kind.StartsWith("pdf-", StringComparison.Ordinal)
                        || activity.Kind is "created" or "schedule-created"))
                    result.Add(activity);
            if (keys.Length < pageSize + 1) break;
        }
        var items = result.Take(pageSize).ToArray();
        return OperationResult<MfgAuditActivityPageDto>.Ok(new MfgAuditActivityPageDto(items, result.Count > pageSize ? items[^1].Id : null));
    }

    public async Task<OperationResult<MfgAuditActivityDto>> DetailAsync(Guid orderId, Guid activityId, CancellationToken ct)
    {
        var error = await ValidateAsync(orderId, ct);
        if (error is not null) return OperationResult<MfgAuditActivityDto>.Fail(error);
        if (activityId == Guid.Empty) return OperationResult<MfgAuditActivityDto>.Fail("Mốc lịch sử không hợp lệ.");
        var source = Scope(orderId).Where(MfgAuditActivityFields.Relevant());
        var anchor = await source.FirstOrDefaultAsync(x => x.Id == activityId, ct);
        if (anchor is null) return OperationResult<MfgAuditActivityDto>.Fail("Không tìm thấy thao tác trong lệnh.");
        var rows = await source.Where(x => x.PerformedBy == anchor.PerformedBy
            && (anchor.CorrelationId == Guid.Empty ? x.Id == anchor.Id : x.CorrelationId == anchor.CorrelationId)).ToListAsync(ct);
        var data = await ProjectAsync(rows, true, ct);
        return OperationResult<MfgAuditActivityDto>.Ok(data[(Key(anchor), anchor.PerformedBy ?? Guid.Empty)]);
    }

    private async Task<string?> ValidateAsync(Guid orderId, CancellationToken ct)
    {
        var error = ManufacturingAccess.Validate(user, permissions, ApplicationPermissions.PLM.ViewProductionOrders);
        if (error is not null) return error;
        if (!user.IsInAnyRole(ApplicationRoleSets.PLM.ManufacturingAuditViewers)) return "Bạn không có quyền xem lịch sử thao tác lệnh sản xuất.";
        if (orderId == Guid.Empty) return "Lệnh sản xuất không hợp lệ.";
        return await db.MfgProductionOrders.AsNoTracking().AnyAsync(x => x.CompanyId == user.CompanyId
            && x.MfgProductionOrderId == orderId && x.IsActive, ct) ? null : "Không tìm thấy lệnh sản xuất trong công ty.";
    }

    private IQueryable<MfgAuditLog> Scope(Guid orderId)
    {
        var query = db.MfgAuditLogs.AsNoTracking().Where(x => x.CompanyId == user.CompanyId && x.MfgProductionOrderId == orderId);
        if (!visibility.CanViewFormulaMaterials()) query = query.Where(x => x.EntityType == nameof(MfgProductionOrder)
            || x.EntityType == "SchedualMfg" || x.EntityType == "MfgOperationSchedule");
        if (user.IsInAnyRole(ApplicationRoleSets.PLM.ManufacturingAdjustmentExcludedRoles))
            query = query.Where(x => x.EntityType != nameof(ManufacturingFormulaAdjustment)
                && x.EntityType != nameof(ManufacturingFormulaAdjustmentBatch) && x.EntityType != nameof(ManufacturingFormulaAdjustmentItem));
        return query;
    }

    private async Task<Dictionary<(Guid, Guid), MfgAuditActivityDto>> ProjectAsync(List<MfgAuditLog> rows, bool detail, CancellationToken ct)
    {
        var actors = rows.Where(x => x.PerformedBy.HasValue).Select(x => x.PerformedBy!.Value).Distinct().ToArray();
        var names = await db.Employees.AsNoTracking().Where(x => x.CompanyId == user.CompanyId && actors.Contains(x.EmployeeId))
            .Select(x => new { x.EmployeeId, x.FullName }).ToDictionaryAsync(x => x.EmployeeId, x => x.FullName, ct);
        var ids = rows.Where(x => x.ManufacturingFormulaId.HasValue).Select(x => x.ManufacturingFormulaId!.Value).Distinct().ToArray();
        var codes = await db.ManufacturingFormulas.AsNoTracking().Where(x => x.CompanyId == user.CompanyId && ids.Contains(x.ManufacturingFormulaId))
            .Select(x => new { x.ManufacturingFormulaId, x.ExternalId }).ToDictionaryAsync(x => x.ManufacturingFormulaId, x => x.ExternalId, ct);
        return rows.GroupBy(x => (Key(x), x.PerformedBy ?? Guid.Empty)).ToDictionary(x => x.Key,
            x => MfgAuditActivityProjector.Project(x.ToArray(), names.GetValueOrDefault(x.Key.Item2), codes, detail));
    }

    private static Guid Key(MfgAuditLog row) => row.CorrelationId == Guid.Empty ? row.Id : row.CorrelationId;
}
