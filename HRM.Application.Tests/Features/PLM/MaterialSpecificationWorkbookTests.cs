using ClosedXML.Excel;
using HRM.Infrastructure.Services.Geminis.Materials;
using Xunit;

namespace HRM.Application.Tests.Features.PLM;

public sealed class MaterialSpecificationWorkbookTests
{
    [Fact]
    public void ReadsQcNameAndKeepsOriginalValuesAndDocumentOrdinals()
    {
        var hash = new string('A', 64);
        using var book = new XLWorkbook();
        var docs = book.AddWorksheet("Documents");
        Write(docs, 1, "File", "SHA256", "Status", "Document type", "Material code");
        Write(docs, 2, "a.pdf", hash, "extracted", "TDS", "HH_129");
        var specs = book.AddWorksheet("Specifications");
        Write(specs, 1, "File", "SHA256", "Material code", "Specification", "Value / range (original)", "Conditions");
        Write(specs, 2, "a.pdf", hash, "", "Viscosité", "≤ 500", "25 °C");
        Write(specs, 3, "a.pdf", hash, "", "Viscosité", "327", "45 °C");
        Write(specs, 4, "other.pdf", hash, "", "Viscosité", "123");
        using var qcBook = new XLWorkbook();
        var mapping = qcBook.AddWorksheet("Name mapping");
        Write(mapping, 1, "Decision", "Specification", "Original specification variants", "Specifications source rows");
        Write(mapping, 2, "Keep", "Viscosity", "Viscosity | Viscosité", "2, 4");
        Write(mapping, 3, "Review", "Viscosity", "Viscosité", "3");
        using var qc = new MemoryStream();
        qcBook.SaveAs(qc);
        qc.Position = 0;
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        stream.Position = 0;
        var rows = MaterialSpecificationWorkbook.Read(stream, qc, default);
        Assert.Equal("Viscosity", rows[0].Standard);
        Assert.Equal("Viscosité", rows[0].Name);
        Assert.Equal("≤ 500", rows[0].Value);
        Assert.Equal("HH_129", rows[0].Document!.MaterialCode);
        Assert.Empty(rows[1].Standard);
        Assert.Equal(2, rows[1].Ordinal);
        Assert.Equal("45 °C", rows[1].Conditions);
        Assert.Null(rows[2].Document);
    }

    [Fact]
    public void ImportsOnlyUniqueStandardsAndMaterialsAndCanFillPreviouslySkippedOrdinals()
    {
        var company = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var material = Guid.NewGuid();
        var standard = Guid.NewGuid();
        var materials = new[] { ("HH_129", material) }.ToLookup(p => p.Item1, p => p.Item2);
        var standards = new[] { ("Viscosity", standard), ("Ambiguous", standard), ("Ambiguous", Guid.NewGuid()) }
            .ToLookup(p => p.Item1, p => p.Item2, StringComparer.OrdinalIgnoreCase);
        var doc = new SpecificationSource("a.pdf", new string('A', 64), "TDS", "HH_129", "", "", "", "", "", "");
        var first = new SpecificationSourceRow(doc, 1, "", "viscosity", "Original", "12", "cP", "", "", "", "");
        List<SpecificationSourceRow> rows = [first, first with { Ordinal = 2, Standard = "unknown" },
            first with { Ordinal = 3, Standard = "Ambiguous" }, first with { Ordinal = 4, MaterialCode = "HH_888" },
            first with { Ordinal = 5, Standard = "" }];
        var plan = MaterialSpecificationImport.Plan(rows, materials, standards, [], company, employee, default);
        var revision = Assert.Single(plan.Documents);
        var property = Assert.Single(plan.Properties);
        Assert.Equal(standard, property.EvaluationStandardId);
        Assert.Equal(material, revision.MaterialId);
        Assert.Equal(4, plan.Skipped.Values.Sum());
        Assert.Equal(1, plan.Skipped["qc_not_keep"]);
        revision.Properties.Add(property);
        rows[1] = rows[1] with { Standard = "Viscosity" };
        var next = MaterialSpecificationImport.Plan(rows, materials, standards, [revision], company, employee, default);
        Assert.Empty(next.Documents);
        Assert.Equal(2, Assert.Single(next.Properties).SourceRowNumber);
        Assert.Equal(1, next.Skipped["already_imported"]);
    }

    private static void Write(IXLWorksheet sheet, int row, params string[] cells)
    {
        for (var i = 0; i < cells.Length; i++) sheet.Cell(row, i + 1).Value = cells[i];
    }
}
