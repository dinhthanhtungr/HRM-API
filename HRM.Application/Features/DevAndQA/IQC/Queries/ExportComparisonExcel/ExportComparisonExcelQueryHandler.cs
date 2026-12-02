using System.Globalization;
using HRM.Application.Abstractions.Documents;
using HRM.Application.Abstractions.Persistence.DevAndQA;
using HRM.Application.Features.DevAndQA.IQC.Dtos;
using HRM.Application.Features.DevAndQA.IQC.Dtos.Evaluations;
using HRM.Application.Features.DevAndQA.IQC.Services.Evaluations;
using HRM.Application.Features.DevAndQA.LabTests.Services.Basic;
using HRM.Application.Features.DevAndQA.Shared.Evaluations;
using HRM.Application.Features.DevAndQA.Shared.Evaluations.Services;
using HRM.Domain.Enums.Devandqa;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HRM.Application.Features.DevAndQA.IQC.Queries.ExportComparisonExcel;

internal sealed class ExportComparisonExcelQueryHandler(
    IEvaluationDbContext db, EvaluationAccessService access, BasicLabTestService labs,
    IqcEvaluationService iqc, IIqcEvaluationExcelRenderer renderer)
    : IRequestHandler<ExportComparisonExcelQuery, IqcFileDto>
{
    public async Task<IqcFileDto> Handle(ExportComparisonExcelQuery request, CancellationToken ct)
    {
        var company = access.Company(false, EvaluationTemplateType.Iqc);
        Validate(request.Samples);
        var columns = new List<IqcEvaluationExportColumn>();
        foreach (var source in request.Samples)
        {
            if (source.Source == "LabTest")
            {
                var lab = await labs.DetailAsync(Guid.Parse(source.Id), ct);
                if (lab.Results.Count == 0)
                    throw new EvaluationRequestException("Mẫu test chưa có chỉ tiêu đã lưu để xuất.", 409);
                var evaluation = new IqcEvaluationDto(lab.Id, null, lab.EvaluationTemplateId,
                    lab.TemplateCode, lab.TemplateName, lab.TemplateVersion, lab.Results);
                columns.Add(new(lab.TestDate.ToDateTime(TimeOnly.MinValue), DisplayCode(lab.Code),
                    lab.SampleName, lab.BatchNumber, evaluation, lab.WeightKg, "kg"));
                continue;
            }

            var id = long.Parse(source.Id, CultureInfo.InvariantCulture);
            var current = await iqc.GetIqcEvaluationAsync(id, ct);
            if (!current.IsStored || current.Results.Count == 0)
                throw new EvaluationRequestException("Phiếu IQC chưa có kết quả đã lưu để xuất.", 409);
            var metadata = await db.QCInputByQCs.AsNoTracking()
                .Where(x => x.QCInputByQCId == current.QCInputByQCId &&
                    x.WarehouseVoucherDetail.Voucher.CompanyId == company)
                .Select(x => new
                {
                    x.CreatedDate, x.WarehouseVoucherDetail.ProductCode, x.WarehouseVoucherDetail.ProductName,
                    x.WarehouseVoucherDetail.LotNumber, x.WarehouseVoucherDetail.QtyKg, x.WarehouseVoucherDetail.UnitName
                }).SingleOrDefaultAsync(ct)
                ?? throw new EvaluationRequestException("Không tìm thấy phiếu trong công ty hiện tại.", 404);
            columns.Add(new(metadata.CreatedDate, DisplayCode(metadata.ProductCode), metadata.ProductName,
                metadata.LotNumber, current, metadata.QtyKg, metadata.UnitName));
        }
        ct.ThrowIfCancellationRequested();
        return new IqcFileDto
        {
            Content = renderer.Render(columns),
            FileName = $"IQC_Comparison_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx"
        };
    }

    private static void Validate(IReadOnlyList<ComparisonExportSource>? samples)
    {
        if (samples is null || samples.Count is < 1 or > 6)
            throw new EvaluationRequestException("Chọn từ 1 đến 6 mẫu đã lưu để xuất.");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in samples)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Id) || item.Id.Length > 40)
                throw new EvaluationRequestException("Nguồn mẫu không hợp lệ.");
            var valid = item.Source switch
            {
                "LabTest" => Guid.TryParse(item.Id, out var guid) && guid != Guid.Empty,
                "Warehouse" => long.TryParse(item.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0,
                _ => false
            };
            var normalized = valid ? item.Source == "LabTest"
                ? Guid.Parse(item.Id).ToString() : long.Parse(item.Id, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture) : "";
            if (!valid || !keys.Add($"{item.Source}:{normalized}"))
                throw new EvaluationRequestException("Nguồn mẫu không hợp lệ hoặc bị trùng.");
        }
    }

    private static string DisplayCode(string? code) =>
        code?.StartsWith("NVL_", StringComparison.OrdinalIgnoreCase) == true ? code[4..] : code ?? "";
}
