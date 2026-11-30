using HRM.Application.Abstractions.Persistence.PLM;
using HRM.Application.Abstractions.Persistence.CRM.CustomerCare;
using HRM.Application.Abstractions.Security;
using HRM.Application.Commons.Pagination;
using HRM.Application.Features.CRM.CustomerCare.Visibility;
using HRM.Application.Features.PLM.SampleRequests.Dtos.Reports;
using HRM.Application.Features.PLM.SampleRequests.Queries.GetSampleRequestDailyWork;
using MediatR;

namespace HRM.Application.Features.PLM.SampleRequests.Queries.GetSampleRequestAdminSummary;

internal sealed class GetSampleSaleReportDetailsQueryHandler(IPLMReadDbContext db, ICRMReadDbContext crm,
    ICurrentUser user, ICustomerVisibilityService visibility, ISender sender)
    : IRequestHandler<GetSampleSaleReportDetailsQuery, PagedResult<SampleSaleReportDetailDto>>
{
    public async Task<PagedResult<SampleSaleReportDetailDto>> Handle(GetSampleSaleReportDetailsQuery request, CancellationToken ct)
    {
        if (!SampleSaleReportReader.Metrics.Contains(request.Metric)) throw new ArgumentException("Invalid Sale report metric.");
        var snapshot = await SampleSaleReportReader.ReadAsync(new()
        { FromDate = request.FromDate, ToDate = request.ToDate, Audience = "sale",
          SaleGroupId = request.SaleGroupId, SaleEmployeeId = request.SaleEmployeeId }, db, crm, user, visibility, ct);
        var rows = snapshot.Entries.Where(e => SampleSaleReportReader.Matches(e, request.Metric))
            .OrderBy(e => e.Detail.RequestCode, StringComparer.Ordinal).ThenBy(e => e.Detail.SampleRequestId).ToArray();
        var items = rows.Skip((request.NormalizedPageNumber - 1) * request.NormalizedPageSize).Take(request.NormalizedPageSize)
            .Select(e => e.Detail).ToArray();
        if (items.Length > 0)
        {
            // Hydrate only the authorized report page, using the same visibility/masking
            // pipeline as the Lab drawer. Read permission never grants workflow write access.
            var page = await sender.Send(new GetSampleRequestDailyWorkQuery
            {
                Date = request.ToDate, View = SampleRequestDailyView.All,
                SampleRequestIds = items.Select(item => item.SampleRequestId).ToArray(),
                ReadSelectedReportPage = true, SkipUnread = true, PageNumber = 1, PageSize = items.Length
            }, ct);
            var byId = page.Items.GroupBy(item => item.SampleRequestId).ToDictionary(group => group.Key, group => group.First());
            foreach (var item in items) item.WorkItem = byId.GetValueOrDefault(item.SampleRequestId);
        }
        return new(items, rows.Length, request.NormalizedPageNumber, request.NormalizedPageSize);
    }
}
