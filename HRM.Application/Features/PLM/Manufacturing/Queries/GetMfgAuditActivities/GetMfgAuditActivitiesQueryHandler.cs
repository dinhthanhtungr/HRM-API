using HRM.Application.Commons.Models;
using HRM.Application.Features.PLM.Manufacturing.Dtos;
using HRM.Application.Features.PLM.Manufacturing.Services.Audit;
using MediatR;

namespace HRM.Application.Features.PLM.Manufacturing.Queries.GetMfgAuditActivities;

internal sealed class GetMfgAuditActivitiesQueryHandler(MfgAuditActivityReader reader)
    : IRequestHandler<GetMfgAuditActivitiesQuery, OperationResult<MfgAuditActivityPageDto>>
{
    public Task<OperationResult<MfgAuditActivityPageDto>> Handle(GetMfgAuditActivitiesQuery request, CancellationToken ct)
        => reader.ListAsync(request.OrderId, request.Cursor, request.PageSize, request.Filter, ct);
}
