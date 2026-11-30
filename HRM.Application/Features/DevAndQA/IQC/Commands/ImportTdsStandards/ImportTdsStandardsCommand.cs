using HRM.Application.Commons.Models;
using MediatR;

namespace HRM.Application.Features.DevAndQA.IQC.Commands.ImportTdsStandards;

public sealed record ImportTdsStandardsCommand(bool Apply = false) : IRequest<OperationResult<TdsStandardImportResult>>;

public sealed record TdsStandardImportResult(Guid CompanyId, bool Applied, int Created, int Pending,
    int Existing, int Conflicts, IReadOnlyList<TdsStandardImportRow> Rows);

public sealed record TdsStandardImportRow(string Code, string Name, string NameEn, string Status, string? ExistingCode);
