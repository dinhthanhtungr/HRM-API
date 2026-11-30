using HRM.Application.Commons.Models;
using MediatR;

namespace HRM.Application.Features.PLM.SaleOrders.DeliverySchedules.Queries.GetManufacturingDeliverySchedules;

public sealed record GetManufacturingDeliverySchedulesQuery(string ExternalId)
    : IRequest<OperationResult<ManufacturingDeliverySchedulesDto>>;
