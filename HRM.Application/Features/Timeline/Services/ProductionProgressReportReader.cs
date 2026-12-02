using HRM.Application.Abstractions.Persistence.PLM.Manufacturing;
using HRM.Application.Features.Timeline.Dtos;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.Timeline.Services;

/// <summary>Báo cáo theo VA, không quy tổng VA thành sản lượng riêng của MFG và không lấy người ghi EventLog.</summary>
internal static class ProductionProgressReportReader
{
    internal sealed record Result(Dictionary<Guid, IReadOnlyList<ProductionProgressReportDto>> ByMfg, bool Limited);
    internal sealed class HeaderRow
    {
        public long ShiftReportForAllId { get; init; }
        public string? Code { get; init; }
        public DateTime CreatedAt { get; init; }
        public Guid Operator { get; init; }
        public string FullName { get; init; } = string.Empty;
        public string? MachineId { get; init; }
        public short ShiftId { get; init; }
    }

    // The legacy CLR model declares Guid, but the existing database stores machineid as text.
    // Cast on the server before materialization; machine codes are not necessarily UUIDs.
    internal static IQueryable<HeaderRow> Headers(IManufacturingDbContext db, Guid company, string[] codes)
        => from h in db.EndOfShiftReportForAlls.AsNoTracking()
           join e in db.Employees.AsNoTracking() on h.Operator equals e.EmployeeId
           where e.CompanyId == company && h.ExternalId != null && codes.Contains(h.ExternalId)
           select new HeaderRow
           {
               ShiftReportForAllId = h.ShiftReportForAllId, Code = h.ExternalId, CreatedAt = h.CreatedAt,
               Operator = h.Operator, FullName = e.FullName, MachineId = h.MachineId.ToString(), ShiftId = h.ShiftId
           };
    public static async Task<Result> ReadAsync(IManufacturingDbContext db, Guid company, Guid[] mfgIds, CancellationToken ct)
    {
        if (mfgIds.Length == 0) return new([], false);
        var links = await db.ProductionSelectVersions.AsNoTracking().Where(x => x.CompanyId == company && mfgIds.Contains(x.MfgProductionOrderId)
            && x.ValidFrom != null && x.ManufacturingFormula != null && x.ManufacturingFormula.CompanyId == company)
            .Select(x => new { Id = x.MfgProductionOrderId, Code = x.ManufacturingFormula!.ExternalId }).Distinct().ToListAsync(ct);
        var codes = links.Select(x => x.Code).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
        if (codes.Length == 0) return new([], false);
        // Report tables have no CompanyId: operator-company is mandatory, and both header/detail must match the same VA.
        var query = Headers(db, company, codes);
        var headers = await query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.ShiftReportForAllId).Take(101).ToListAsync(ct);
        var limited = headers.Count > 100;
        headers = headers.Take(100).ToList();
        var reportIds = headers.Select(x => x.ShiftReportForAllId).ToArray();
        var amounts = await db.EndOfShiftReportDetailForAlls.AsNoTracking().Where(x => x.ShiftReportForAllId.HasValue
            && reportIds.Contains(x.ShiftReportForAllId.Value) && x.ExternalId != null && codes.Contains(x.ExternalId))
            .GroupBy(x => new { x.ShiftReportForAllId, x.ExternalId })
            .Select(g => new { Id = g.Key.ShiftReportForAllId!.Value, Code = g.Key.ExternalId,
                Quantity = g.Any(x => x.WeightStockedKg.HasValue || x.NetWeight.HasValue) ? g.Sum(x => x.WeightStockedKg ?? x.NetWeight) : null })
            .ToListAsync(ct);
        var rows = headers.Select(h => new ProductionProgressReportDto(h.ShiftReportForAllId, h.Code!, h.CreatedAt, h.Operator,
            h.FullName, h.MachineId, h.ShiftId, amounts.FirstOrDefault(a => a.Id == h.ShiftReportForAllId && a.Code == h.Code)?.Quantity)).ToArray();
        var grouped = links.GroupBy(x => x.Id).ToDictionary(g => g.Key,
            g => rows.Where(r => g.Any(l => l.Code == r.FormulaCode)).ToArray());
        return new(grouped.ToDictionary(g => g.Key, g => (IReadOnlyList<ProductionProgressReportDto>)g.Value.Take(5).ToArray()),
            limited || grouped.Any(g => g.Value.Length > 5));
    }
}
