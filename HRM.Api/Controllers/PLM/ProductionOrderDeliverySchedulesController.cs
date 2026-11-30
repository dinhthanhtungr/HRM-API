using HRM.Application.Features.PLM.SaleOrders.DeliverySchedules.Queries.GetManufacturingDeliverySchedules;
using HRM.Application.Features.PLM.SaleOrders.DeliverySchedules.Commands.UpdateManufacturingDeliveryPromises;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRM.Api.Controllers.PLM;

[ApiController, Authorize(Policy = HRM.Api.Security.Authorization.SensitiveDataAuthorization.PolicyName)]
[Route("api/v1/plm/production-orders/delivery-schedules")]
public sealed class ProductionOrderDeliverySchedulesController(ISender sender) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] string externalId, CancellationToken ct)
    {
        var result = await sender.Send(new GetManufacturingDeliverySchedulesQuery(externalId), ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpPatch("promises")]
    public async Task<IActionResult> UpdatePromises([FromBody] UpdateManufacturingDeliveryPromisesCommand request, CancellationToken ct)
    {
        var result = await sender.Send(request, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }
}
