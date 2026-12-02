using HRM.Application.Commons.Models;
using HRM.Application.Features.PLM.Manufacturing.Dtos;
using MediatR;

namespace HRM.Application.Features.PLM.Manufacturing.Queries.GetMfgAuditActivities;

public sealed record GetMfgAuditActivitiesQuery(Guid OrderId, Guid? Cursor = null, int PageSize = 20,
    string Filter = "all") : IRequest<OperationResult<MfgAuditActivityPageDto>>;
