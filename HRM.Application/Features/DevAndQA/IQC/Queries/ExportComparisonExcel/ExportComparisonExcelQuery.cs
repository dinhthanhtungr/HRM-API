using HRM.Application.Features.DevAndQA.IQC.Dtos;
using MediatR;

namespace HRM.Application.Features.DevAndQA.IQC.Queries.ExportComparisonExcel;

public sealed record ComparisonExportSource(string Source, string Id);

/// <summary>Chỉ nhận nguồn/ID; metadata và kết quả đọc lại từ snapshot trong company.</summary>
public sealed record ExportComparisonExcelQuery(IReadOnlyList<ComparisonExportSource> Samples) : IRequest<IqcFileDto>;
