using HRM.Application.Commons.Models;
using HRM.Application.Features.DevAndQA.IQC.Queries.ExportComparisonExcel;
using HRM.Application.Features.DevAndQA.Shared.Evaluations;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRM.Api.Controllers.DevAndQA;

[ApiController]
[Authorize]
[RequestSizeLimit(8192)]
[Route("api/v1/dev-and-qa/iqc/comparisons/export-excel")]
public sealed class IqcComparisonExportsController(ISender sender) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Export(ExportComparisonExcelQuery request, CancellationToken ct)
    {
        try
        {
            var file = await sender.Send(request, ct);
            return File(file.Content, file.ContentType, file.FileName);
        }
        catch (EvaluationRequestException ex)
        {
            return StatusCode(ex.StatusCode, OperationResult.Fail(ex.Message));
        }
    }
}
