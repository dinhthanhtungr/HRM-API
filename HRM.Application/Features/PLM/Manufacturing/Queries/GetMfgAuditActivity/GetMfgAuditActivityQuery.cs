using HRM.Application.Commons.Models;
using HRM.Application.Features.PLM.Manufacturing.Dtos;
using MediatR;

namespace HRM.Application.Features.PLM.Manufacturing.Queries.GetMfgAuditActivity;

public sealed record GetMfgAuditActivityQuery(Guid OrderId, Guid ActivityId)
    : IRequest<OperationResult<MfgAuditActivityDto>>;
