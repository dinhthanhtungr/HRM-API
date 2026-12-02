using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Models;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SaleOrders.DeliverySchedules;

public sealed partial class DeliveryScheduleService
{
    /// <summary>
    /// Cập nhật các ngày hứa được chỉ định của lịch đã lưu. Không thay ngày yêu cầu, lượng hay cấu trúc đợt.
    /// Ngày hứa và notification/outbox dùng chung transaction; dữ liệu legacy tiếp tục qua writer MFG cũ.
    /// </summary>
    public async Task<OperationResult<DeliveryScheduleWorkspaceDto>> UpdatePromisesAsync(Guid orderId, Guid detailId,
        UpdateDeliveryPromisesRequest request, CancellationToken ct)
    {
        if (!ValidUser() || !UiEnabled || !permissions.HasPermission(ApplicationPermissions.PLM.EditPromisedDeliverySchedule))
            return OperationResult<DeliveryScheduleWorkspaceDto>.Fail("Chưa bật lịch giao hoặc không có quyền sửa ngày hứa.");
        if (request is null || string.IsNullOrWhiteSpace(request.Revision) || request.Revision.Length != 64
            || request.Items is null || request.Items.Count is < 1 or > 100
            || request.Items.Any(x => x is null || x.ScheduleId == Guid.Empty || x.PromisedDate == default(DateOnly))
            || request.Items.Select(x => x.ScheduleId).Distinct().Count() != request.Items.Count)
            return OperationResult<DeliveryScheduleWorkspaceDto>.Fail("Ngày hứa, ID đợt hoặc revision không hợp lệ.");

        await using var tx = await db.BeginDeliveryScheduleTransactionAsync(ct);
        var result = await SavePromisesInTransactionAsync(orderId, detailId, request.Items, request.Revision, ct);
        if (result.Success) await tx.CommitAsync(ct);
        return result;
    }

    public async Task<OperationResult<DeliveryScheduleWorkspaceDto>> UpdatePromiseAsync(Guid scheduleId, DateOnly promisedDate, CancellationToken ct)
    {
        var result = await UpdateSchedulePromisesAsync([new(scheduleId, promisedDate)], ct);
        return result.Success ? OperationResult<DeliveryScheduleWorkspaceDto>.Ok(result.Data!.Single())
            : OperationResult<DeliveryScheduleWorkspaceDto>.Fail(result.Message!);
    }

    public async Task<OperationResult<IReadOnlyList<DeliveryScheduleWorkspaceDto>>> UpdateSchedulePromisesAsync(
        IReadOnlyList<SchedulePromiseUpdate> items, CancellationToken ct)
    {
        if (!ValidUser() || !UiEnabled || !permissions.HasPermission(ApplicationPermissions.PLM.EditPromisedDeliverySchedule))
            return OperationResult<IReadOnlyList<DeliveryScheduleWorkspaceDto>>.Fail("Chưa bật lịch giao hoặc không có quyền sửa ngày hứa.");
        if (items is null || items.Count is < 1 or > 100
            || items.Any(x => x is null || x.ScheduleId == Guid.Empty || x.PromisedDate == default)
            || items.Select(x => x.ScheduleId).Distinct().Count() != items.Count)
            return OperationResult<IReadOnlyList<DeliveryScheduleWorkspaceDto>>.Fail("Danh sách đợt giao hoặc ngày hứa không hợp lệ.");

        var byId = items.ToDictionary(x => x.ScheduleId);
        var ids = byId.Keys.ToArray();
        await using var tx = await db.BeginDeliveryScheduleTransactionAsync(ct);
        var targets = await db.MerchandiseOrderDeliverySchedules.AsNoTracking()
            .Where(row => ids.Contains(row.MerchandiseOrderDeliveryScheduleId) && row.IsActive
                && row.MerchandiseOrderDetail.IsActive && row.MerchandiseOrderDetail.MerchandiseOrder.IsActive
                && row.MerchandiseOrderDetail.MerchandiseOrder.CompanyId == user.CompanyId)
            .Select(row => new { row.MerchandiseOrderDetail.MerchandiseOrderId, row.MerchandiseOrderDetailId, Id = row.MerchandiseOrderDeliveryScheduleId })
            .ToListAsync(ct);
        if (targets.Count != ids.Length)
            return OperationResult<IReadOnlyList<DeliveryScheduleWorkspaceDto>>.Fail("Không tìm thấy đợt giao có thể cập nhật.");

        var updated = new List<DeliveryScheduleWorkspaceDto>();
        foreach (var group in targets.GroupBy(x => new { x.MerchandiseOrderId, x.MerchandiseOrderDetailId }).OrderBy(g => g.Key.MerchandiseOrderDetailId))
        {
            var changes = group.Select(x => new DeliveryPromiseDateInput(x.Id, byId[x.Id].PromisedDate)).ToArray();
            var result = await SavePromisesInTransactionAsync(group.Key.MerchandiseOrderId, group.Key.MerchandiseOrderDetailId, changes, null, ct);
            if (!result.Success) return OperationResult<IReadOnlyList<DeliveryScheduleWorkspaceDto>>.Fail(result.Message!);
            updated.Add(result.Data!);
        }
        await tx.CommitAsync(ct);
        return OperationResult<IReadOnlyList<DeliveryScheduleWorkspaceDto>>.Ok(updated);
    }

    private async Task<OperationResult<DeliveryScheduleWorkspaceDto>> SavePromisesInTransactionAsync(Guid orderId, Guid detailId,
        IReadOnlyList<DeliveryPromiseDateInput> itemsToUpdate, string? expectedRevision, CancellationToken ct)
    {
        await db.LockDeliveryScheduleAsync(user.CompanyId!.Value, detailId, ct);
        var current = await GetAsync(orderId, detailId, ct);
        if (current is null || !current.CanEditPromise)
            return OperationResult<DeliveryScheduleWorkspaceDto>.Fail("Không có quyền sửa lịch, đơn đã đóng hoặc phiếu cũ chưa được đối chiếu đợt.");
        if (expectedRevision is not null && expectedRevision != current.Revision)
            return OperationResult<DeliveryScheduleWorkspaceDto>.Fail("Lịch hoặc lượng giao đã thay đổi. Vui lòng tải lại.");
        if (current.Items.Count == 0)
            return OperationResult<DeliveryScheduleWorkspaceDto>.Fail("Dòng đang dùng một ngày theo luồng cũ. Hãy lưu ngày qua thao tác MFG hiện có.");
        if (itemsToUpdate.Any(x => !current.Items.Any(row => row.Id == x.ScheduleId)))
            return OperationResult<DeliveryScheduleWorkspaceDto>.Fail("Đợt giao không thuộc dòng đơn hoặc đã bị gỡ. Vui lòng tải lại.");

        var dates = itemsToUpdate.ToDictionary(x => x.ScheduleId, x => x.PromisedDate);
        var items = current.Items.Select(row => new DeliveryScheduleInput(row.Id, row.Quantity, row.RequestedDate,
            dates.TryGetValue(row.Id, out var date) ? date : row.PromisedDate, row.RequestNote, row.PromiseNote)).ToArray();
        var saved = await SaveInTransactionAsync(orderId, detailId, new(current.Revision, items, []), ct, notifySingleSchedule: true);
        if (!saved.Success) return OperationResult<DeliveryScheduleWorkspaceDto>.Fail(saved.Message!);
        var output = await GetAsync(orderId, detailId, ct);
        if (output is null || !output.Enabled)
            return OperationResult<DeliveryScheduleWorkspaceDto>.Fail("Không thể đọc lại lịch; thay đổi đã được hoàn tác.");

        return OperationResult<DeliveryScheduleWorkspaceDto>.Ok(output);
    }
}
