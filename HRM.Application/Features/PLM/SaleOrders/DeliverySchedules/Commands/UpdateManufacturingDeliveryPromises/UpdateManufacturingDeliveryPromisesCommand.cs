using System.Text.Json.Serialization;
using HRM.Application.Commons.Models;
using MediatR;

namespace HRM.Application.Features.PLM.SaleOrders.DeliverySchedules.Commands.UpdateManufacturingDeliveryPromises;

public sealed record UpdateManufacturingDeliveryPromisesCommand(
    [property: JsonRequired] string ExternalId,
    [property: JsonRequired] IReadOnlyList<ManufacturingDeliveryPromiseDetailInput> Details)
    : IRequest<OperationResult<ManufacturingDeliverySchedulesDto>>;

public sealed record ManufacturingDeliveryPromiseDetailInput(
    [property: JsonRequired] Guid DetailId,
    [property: JsonRequired] string Revision,
    [property: JsonRequired] IReadOnlyList<DeliveryPromiseDateInput> Items);
