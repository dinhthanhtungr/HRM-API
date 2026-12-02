using HRM.Application.Commons.Models;
using HRM.Application.Features.PLM.Manufacturing.Dtos;
using HRM.Application.Features.PLM.Manufacturing.Services.Audit;
using MediatR;

namespace HRM.Application.Features.PLM.Manufacturing.Queries.GetMfgAuditActivity;

internal sealed class GetMfgAuditActivityQueryHandler(MfgAuditActivityReader reader)
    : IRequestHandler<GetMfgAuditActivityQuery, OperationResult<MfgAuditActivityDto>>
{
    public Task<OperationResult<MfgAuditActivityDto>> Handle(GetMfgAuditActivityQuery request, CancellationToken ct)
        => reader.DetailAsync(request.OrderId, request.ActivityId, ct);
}
