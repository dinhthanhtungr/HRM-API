using HRM.Application.Abstractions.Security;
using HRM.Application.Features.PLM.Materials.TdsExtraction;
using HRM.Domain.Security.Rules.Roles;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HRM.Api.Controllers.PLM;

[ApiController]
[Authorize(Roles = RoleSets.Admins)]
[Route("api/v1/plm/materials/document-import/specifications")]
public sealed class MaterialSpecificationImportController(
    IMaterialSpecificationImport importer, ICurrentUser user) : ControllerBase
{
    /// <summary>Đối chiếu Specifications trong Excel với danh mục chỉ tiêu và NVL của công ty hiện tại.</summary>
    [HttpPost]
    public async Task<IActionResult> Import(CancellationToken ct, [FromQuery] bool apply = false)
    {
        if (user.CompanyId is not Guid company || company == Guid.Empty ||
            user.EmployeeId is not Guid employee || employee == Guid.Empty) return Forbid();

        try { return Ok(await importer.ImportAsync(company, employee, apply, ct)); }
        catch (InvalidDataException) { return BadRequest(new { errorCode = "invalid_specifications_workbook" }); }
        catch (MaterialSpecificationImportConflictException) { return Conflict(new { errorCode = "import_changed_retry_preview" }); }
    }
}
