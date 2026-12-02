using HRM.Application.Commons.Models;
using HRM.Application.Features.Timeline.Dtos;
using MediatR;

namespace HRM.Application.Features.Timeline.Queries.GetSaleOrderProductionProgress;

public sealed record GetSaleOrderProductionProgressQuery(Guid OrderId, Guid DetailId)
    : IRequest<OperationResult<SaleOrderProductionProgressDto>>;
