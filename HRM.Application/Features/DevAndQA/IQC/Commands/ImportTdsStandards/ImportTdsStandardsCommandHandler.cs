using HRM.Application.Commons.Models;
using HRM.Application.Features.DevAndQA.IQC.Services.EvaluationStandards;
using MediatR;

namespace HRM.Application.Features.DevAndQA.IQC.Commands.ImportTdsStandards;

internal sealed class ImportTdsStandardsCommandHandler(EvaluationStandardService service)
    : IRequestHandler<ImportTdsStandardsCommand, OperationResult<TdsStandardImportResult>>
{
    public Task<OperationResult<TdsStandardImportResult>> Handle(ImportTdsStandardsCommand request, CancellationToken ct)
        => service.ImportTdsAsync(request.Apply, ct);
}
