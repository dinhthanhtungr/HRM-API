using HRM.Application.Commons.Models;
using HRM.Application.Features.DevAndQA.IQC.Commands.ImportTdsStandards;
using HRM.Domain.Entities.DevandqaSchema;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HRM.Application.Features.DevAndQA.IQC.Services.EvaluationStandards;

internal sealed partial class EvaluationStandardService
{
    private sealed record ExistingStandard(string Code, string Name, string? NameEn, bool Active, int SortOrder);

    internal async Task<OperationResult<TdsStandardImportResult>> ImportTdsAsync(bool apply, CancellationToken ct)
    {
        var error = Access(true, out var companyId);
        if (error != null) return OperationResult<TdsStandardImportResult>.Fail(error);
        var employeeId = await EmployeeAsync(companyId, ct);
        if (employeeId is null) return OperationResult<TdsStandardImportResult>.Fail("Nhân viên không thuộc công ty hiện tại.");

        using var guard = await mutationLock.AcquireAsync($"iqc:{companyId}", ct);
        await using var transaction = await context.BeginIqcTransactionAsync(ct);
        var existing = await context.EvaluationStandards.AsNoTracking().Where(x => x.CompanyId == companyId)
            .Select(x => new ExistingStandard(x.Code, x.Name, x.NameEn, x.IsActive, x.SortOrder)).ToListAsync(ct);
        var order = existing.Select(x => x.SortOrder).DefaultIfEmpty().Max();
        var rows = new List<TdsStandardImportRow>();
        var now = DateTime.Now;
        foreach (var item in TdsStandardCatalog.Items)
        {
            var matches = existing.Where(x => Same(x.Code, item.Code) || Same(x.NameEn, item.NameEn)
                || Same(x.Name, item.Name) || Same(x.Name, item.NameEn)).ToList();
            var status = "pending";
            if (matches.Count > 0)
            {
                var match = matches[0];
                var sameMeaning = Same(match.NameEn, item.NameEn) || string.IsNullOrWhiteSpace(match.NameEn)
                    && (Same(match.Name, item.Name) || Same(match.Name, item.NameEn));
                status = matches.Count == 1 && sameMeaning && match.Active ? "existing" : "conflict";
            }
            else if (apply)
            {
                context.EvaluationStandards.Add(new EvaluationStandard
                {
                    Id = Guid.CreateVersion7(), CompanyId = companyId, Code = item.Code, Name = item.Name,
                    NameEn = item.NameEn, DataType = item.DataType, Unit = item.Unit, TestMethod = item.TestMethod,
                    Description = item.Description, IsActive = true, IsRequired = false,
                    SortOrder = checked(++order), CreatedDate = now, CreatedBy = employeeId.Value
                });
                status = "created";
            }
            rows.Add(new(item.Code, item.Name, item.NameEn, status,
                matches.Count == 0 ? null : string.Join(", ", matches.Select(x => x.Code))));
        }

        if (apply)
        {
            try
            {
                await context.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                { SqlState: "23505", ConstraintName: "ux_evaluationstandard_company_code" })
            {
                return OperationResult<TdsStandardImportResult>.Fail("Danh mục vừa thay đổi. Hãy chạy lại để đối chiếu dữ liệu mới.");
            }
            await transaction.CommitAsync(ct);
        }
        return OperationResult<TdsStandardImportResult>.Ok(new TdsStandardImportResult(companyId, apply,
            rows.Count(x => x.Status == "created"), rows.Count(x => x.Status == "pending"),
            rows.Count(x => x.Status == "existing"), rows.Count(x => x.Status == "conflict"), rows));
    }

    private static bool Same(string? left, string right)
        => string.Equals(left?.Trim(), right, StringComparison.OrdinalIgnoreCase);
}
