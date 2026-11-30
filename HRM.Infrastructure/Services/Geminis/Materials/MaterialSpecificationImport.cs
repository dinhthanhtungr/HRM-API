using HRM.Application.Features.PLM.Materials.TdsExtraction;
using HRM.Domain.Entities.DevandqaSchema;
using HRM.Domain.Entities.MaterialSchema;
using HRM.Infrastructure.DatabaseContext.ApplicationDbs;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HRM.Infrastructure.Services.Geminis.Materials;

internal sealed class MaterialSpecificationImport(ApplicationDbContext db) : IMaterialSpecificationImport
{
    public async Task<MaterialSpecificationImportResult> ImportAsync(Guid companyId, Guid employeeId,
        bool apply, CancellationToken ct)
    {
        using var workbook = typeof(MaterialSpecificationImport).Assembly.GetManifestResourceStream("MaterialSpecificationSource.xlsx")
            ?? throw new InvalidOperationException("Missing embedded source workbook.");
        using var qcWorkbook = typeof(MaterialSpecificationImport).Assembly.GetManifestResourceStream("MaterialSpecificationQc.xlsx")
            ?? throw new InvalidOperationException("Missing embedded QC workbook.");
        var rows = MaterialSpecificationWorkbook.Read(workbook, qcWorkbook, ct);
        var materials = await db.Materials.AsNoTracking().Where(m => m.CompanyId == companyId && m.IsActive == true &&
            m.ExternalId != null).Select(m => new { m.ExternalId, m.MaterialId }).ToListAsync(ct);
        var materialIds = materials.ToLookup(m => TdsExtractionRules.NormalizeMaterialCode(m.ExternalId!), m => m.MaterialId);
        var standards = await db.Set<EvaluationStandard>().AsNoTracking().Where(s => s.CompanyId == companyId && s.IsActive)
            .Select(s => new { s.Id, s.Code, s.Name, s.NameEn }).ToListAsync(ct);
        var standardIds = standards.SelectMany(s => new[] { s.Code, s.Name, s.NameEn }
                .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => (Key: n!.Trim(), s.Id)))
            .ToLookup(s => s.Key, s => s.Id, StringComparer.OrdinalIgnoreCase);
        var hashes = rows.Where(x => x.Document != null).Select(x => x.Document!.Hash).Distinct().ToArray();
        var existing = await db.MaterialDocumentRevisions.AsNoTracking()
            .Where(r => r.CompanyId == companyId && hashes.Contains(r.Sha256))
            .Include(r => r.Properties).ToListAsync(ct);
        var plan = Plan(rows, materialIds, standardIds, existing, companyId, employeeId, ct);
        if (apply && plan.Properties.Count > 0)
        {
            db.MaterialDocumentRevisions.AddRange(plan.Documents);
            db.MaterialDocumentProperties.AddRange(plan.Properties);
            try { await db.SaveChangesAsync(ct); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" or "23503" })
            {
                throw new MaterialSpecificationImportConflictException();
            }
        }
        return new(apply, rows.Count, plan.Documents.Count, plan.Properties.Count, plan.Skipped);
    }

    internal static (List<MaterialDocumentRevision> Documents, List<MaterialDocumentProperty> Properties,
        Dictionary<string, int> Skipped) Plan(List<SpecificationSourceRow> rows, ILookup<string, Guid> materialIds,
        ILookup<string, Guid> standardIds, List<MaterialDocumentRevision> existing, Guid companyId, Guid employeeId,
        CancellationToken ct)
    {
        var revisions = existing.ToDictionary(r => (r.MaterialId, r.Sha256.ToUpperInvariant()));
        var occupied = existing.SelectMany(r => r.Properties).ToDictionary(p => (p.MaterialDocumentRevisionId, p.SourceRowNumber));
        var skipped = new Dictionary<string, int>();
        void Skip(string reason) => skipped[reason] = skipped.GetValueOrDefault(reason) + 1;
        var newDocs = new List<MaterialDocumentRevision>();
        var newRows = new List<MaterialDocumentProperty>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row.Standard.Length == 0) { Skip("qc_not_keep"); continue; }
            if (row.Document is not { } doc) { Skip("invalid_source_document"); continue; }
            if (string.IsNullOrWhiteSpace(row.Value) || string.IsNullOrWhiteSpace(row.Name)) { Skip("missing_name_or_value"); continue; }
            var code = TdsExtractionRules.NormalizeMaterialCode(row.MaterialCode);
            var docCode = TdsExtractionRules.NormalizeMaterialCode(doc.MaterialCode);
            if (code.Length > 0 && docCode.Length > 0 && code != docCode) { Skip("material_code_conflict"); continue; }
            var material = materialIds[code.Length > 0 ? code : docCode].Distinct().Take(2).ToArray();
            if (material.Length != 1 || (code.Length == 0 && docCode.Length == 0)) { Skip("material_unmatched_or_ambiguous"); continue; }
            var standard = standardIds[row.Standard].Distinct().Take(2).ToArray();
            if (standard.Length != 1) { Skip("standard_unmatched_or_ambiguous"); continue; }
            var key = (material[0], doc.Hash);
            if (!revisions.TryGetValue(key, out var revision))
            {
                revision = new MaterialDocumentRevision
                {
                    Id = Guid.NewGuid(), MaterialId = material[0], CompanyId = companyId, ConfirmedByEmployeeId = employeeId,
                    Sha256 = doc.Hash, DocumentType = doc.Type, FileName = doc.File, Revision = doc.Revision,
                    Manufacturer = doc.Manufacturer, ProductName = doc.Product, ProductCode = doc.Grade,
                    IssueDateOriginal = doc.IssueDate, Language = doc.Language
                };
                revisions.Add(key, revision);
                newDocs.Add(revision);
            }
            var position = (revision.Id, row.Ordinal);
            if (occupied.TryGetValue(position, out var prior))
            {
                var same = prior.EvaluationStandardId == standard[0] && prior.OriginalName == row.Name &&
                    prior.OriginalValue == row.Value && (prior.Unit ?? "") == row.Unit && (prior.TestMethod ?? "") == row.Method &&
                    (prior.Conditions ?? "") == row.Conditions && (prior.SourceLocation ?? "") == row.Location &&
                    (prior.Evidence ?? "") == row.Evidence;
                Skip(same ? "already_imported" : "source_row_conflict");
                continue;
            }
            var property = new MaterialDocumentProperty
            {
                MaterialDocumentRevisionId = revision.Id, SourceRowNumber = row.Ordinal, CompanyId = companyId,
                EvaluationStandardId = standard[0], OriginalName = row.Name, OriginalValue = row.Value, Unit = row.Unit,
                TestMethod = row.Method, Conditions = row.Conditions, SourceLocation = row.Location, Evidence = row.Evidence
            };
            occupied.Add(position, property);
            newRows.Add(property);
        }
        return (newDocs, newRows, skipped);
    }
}
