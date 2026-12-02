using HRM.Application.Commons.Authorization;
using HRM.Application.Commons.Models;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.PLM.SaleOrders.DeliverySchedules;

public sealed partial class DeliveryScheduleService
{
    private sealed record PromiseBaseline(Guid OrderId, Guid DetailId, DeliveryScheduleWorkspaceDto Workspace);

    private async Task<List<PromiseBaseline>?> ReadManufacturingPromiseBaselineAsync(Guid mfgId, CancellationToken ct)
    {
        var links = await db.MfgOrderPOs.AsNoTracking().Where(link => link.IsActive && link.MfgProductionOrderId == mfgId
            && link.ProductionOrder.IsActive && link.ProductionOrder.CompanyId == user.CompanyId && link.Detail.IsActive
            && link.Detail.MerchandiseOrder.IsActive && link.Detail.MerchandiseOrder.CompanyId == user.CompanyId)
            .Select(link => new { OrderId = link.Detail.MerchandiseOrderId, DetailId = link.Detail.MerchandiseOrderDetailId })
            .Distinct().OrderBy(link => link.DetailId).ToListAsync(ct);
        var baseline = new List<PromiseBaseline>();
        foreach (var link in links)
        {
            await db.LockDeliveryScheduleAsync(user.CompanyId!.Value, link.DetailId, ct);
            var workspace = await GetAsync(link.OrderId, link.DetailId, ct);
            if (workspace is null) return null;
            baseline.Add(new(link.OrderId, link.DetailId, workspace));
        }
        return baseline;
    }

    private async Task<OperationResult> NotifyManufacturingPromiseChangesAsync(IReadOnlyList<PromiseBaseline> baseline, CancellationToken ct,
        bool publishNotifications)
    {
        foreach (var before in baseline.Where(item => item.Workspace.Items.Count > 1))
        {
            var after = await GetAsync(before.OrderId, before.DetailId, ct)
                ?? throw new InvalidOperationException("Không thể đọc lại lịch đã lưu.");
            var changes = new List<DeliverySchedulePromiseChange>();
            foreach (var row in after.Items)
            {
                var previous = before.Workspace.Items.Single(item => item.Id == row.Id);
                var oldDate = previous.PromisedDate ?? before.Workspace.LegacyPromisedDate;
                var newDate = row.PromisedDate ?? after.LegacyPromisedDate;
                if (oldDate != newDate) changes.Add(new(row.Id, row.Quantity, row.RequestedDate, oldDate, newDate));
            }
            if (changes.Count == 0) continue;
            if (!before.Workspace.CanEditPromise || !after.CanEditPromise)
                return OperationResult.Fail("Đổi ngày chung ảnh hưởng dòng đơn không có quyền sửa, đã đóng hoặc chưa đối chiếu giao hàng.");
            var detail = await FindAsync(before.OrderId, before.DetailId, false, ct)
                ?? throw new InvalidOperationException("Dòng đơn không còn trong phạm vi thông báo.");
            if (publishNotifications && promiseNotifications is not null) await promiseNotifications.PublishAsync(detail, changes, ct);
        }
        return OperationResult.Ok();
    }

    // Chỉ đọc bảng lịch khi schema đã sẵn sàng; nhận diện bằng dữ liệu, không bằng cờ FE.
    public async Task<bool> HasSplitManufacturingSchedulesAsync(Guid mfgId, CancellationToken ct)
    {
        if (!StorageReady || !ValidUser()) return false;
        return await db.MfgOrderPOs.AsNoTracking().AnyAsync(link => link.IsActive
            && link.MfgProductionOrderId == mfgId && link.ProductionOrder.IsActive
            && link.ProductionOrder.CompanyId == user.CompanyId && link.Detail.IsActive
            && link.Detail.MerchandiseOrder.IsActive && link.Detail.MerchandiseOrder.CompanyId == user.CompanyId
            && db.MerchandiseOrderDeliverySchedules.Count(row => row.IsActive
                && row.MerchandiseOrderDetailId == link.MerchandiseOrderDetailId) > 1, ct);
    }

    public async Task<OperationResult> SaveCommonManufacturingPromiseAsync(Guid mfgId, DateOnly date,
        Guid transactionId, CancellationToken ct)
    {
        if (db.DeliveryScheduleTransactionId != transactionId || !ValidUser() || !UiEnabled || date == default
            || !permissions.HasPermission(ApplicationPermissions.PLM.EditPromisedDeliverySchedule))
            return OperationResult.Fail("Chưa bật lịch giao hoặc không đủ quyền cập nhật ngày hứa nhiều đợt.");
        var baseline = await ReadManufacturingPromiseBaselineAsync(mfgId, ct);
        if (baseline is null || baseline.Count is < 1 or > 100)
            return OperationResult.Fail("Danh sách dòng đơn liên kết không hợp lệ hoặc không có quyền đọc.");
        if (!baseline.Any(item => item.Workspace.Items.Count > 1))
            return OperationResult.Fail("Lịch nhiều đợt đã thay đổi. Vui lòng tải lại.");
        foreach (var link in baseline)
        {
            var current = link.Workspace;
            if (!current.CanEditPromise) return OperationResult.Fail("Không thể sửa lịch: đơn đã đóng hoặc lượng giao chưa đối chiếu.");
            // API ngày chung là lệnh ghi đè có chủ đích; không đổi lượng/ngày yêu cầu hay tạo đợt cho dòng legacy.
            if (current.Items.Count > 0)
            {
                var items = current.Items.Select(row => new DeliveryScheduleInput(row.Id, row.Quantity,
                    row.RequestedDate, date, row.RequestNote, row.PromiseNote)).ToArray();
                var saved = await SaveInTransactionAsync(link.OrderId, link.DetailId,
                    new(current.Revision, items, []), ct, deferPromiseNotifications: true);
                if (!saved.Success) return saved;
            }
            var detail = await FindAsync(link.OrderId, link.DetailId, true, ct);
            if (detail is null) return OperationResult.Fail("Không có quyền sửa dòng đơn liên kết.");
            // Ngày chung phải giữ đúng request, kể cả các đợt đã phân bổ hết.
            detail.ExpectedDeliveryDate = date.ToDateTime(TimeOnly.MinValue);
        }
        var mfg = await db.MfgOrderPOs.Where(link => link.IsActive && link.MfgProductionOrderId == mfgId
            && link.ProductionOrder.IsActive && link.ProductionOrder.CompanyId == user.CompanyId)
            .Select(link => link.ProductionOrder).AsTracking().FirstOrDefaultAsync(ct);
        if (mfg is null) throw new InvalidOperationException("MFG không còn hợp lệ.");
        mfg.ExpectedDate = date.ToDateTime(TimeOnly.MinValue);
        await db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }
}
