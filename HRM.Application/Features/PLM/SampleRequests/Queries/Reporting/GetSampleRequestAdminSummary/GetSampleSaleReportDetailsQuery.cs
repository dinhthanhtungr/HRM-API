using HRM.Application.Commons.Pagination;
using HRM.Application.Features.PLM.SampleRequests.Dtos.Reports;
using MediatR;

namespace HRM.Application.Features.PLM.SampleRequests.Queries.GetSampleRequestAdminSummary;

public sealed class GetSampleSaleReportDetailsQuery : PaginationQuery, IRequest<PagedResult<SampleSaleReportDetailDto>>
{
    public DateOnly FromDate { get; init; }
    public DateOnly ToDate { get; init; }
    public Guid? SaleGroupId { get; init; }
    public Guid? SaleEmployeeId { get; init; }
    public string Metric { get; init; } = "created";
    public bool HasValidFilters() => SampleSaleReportReader.Metrics.Contains(Metric) && SaleGroupId != Guid.Empty && SaleEmployeeId != Guid.Empty;
}
