namespace HRM.Application.Features.PLM.Materials.TdsExtraction;

public interface IMaterialSpecificationImport
{
    Task<MaterialSpecificationImportResult> ImportAsync(Guid companyId, Guid employeeId,
        bool apply, CancellationToken ct);
}

public sealed record MaterialSpecificationImportResult(bool Applied, int SourceRows, int NewDocuments,
    int NewProperties, IReadOnlyDictionary<string, int> Skipped);
public sealed class MaterialSpecificationImportConflictException : Exception { }
