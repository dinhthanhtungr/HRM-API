using System.IO.Compression;
using ClosedXML.Excel;
using HRM.Application.Features.PLM.Materials.TdsExtraction;

namespace HRM.Infrastructure.Services.Geminis.Materials;

internal sealed record SpecificationSource(string File, string Hash, string Type, string MaterialCode,
    string Product, string Grade, string Manufacturer, string Revision, string IssueDate, string Language);

internal sealed record SpecificationSourceRow(SpecificationSource? Document, int Ordinal, string MaterialCode,
    string Standard, string Name, string Value, string Unit, string Method, string Conditions, string Location, string Evidence);

internal static class MaterialSpecificationWorkbook
{
    public static List<SpecificationSourceRow> Read(Stream stream, Stream qc, CancellationToken ct)
    {
        try
        {
            var decisions = WithWorkbook(qc, book => ReadDecisions(book, ct));
            return WithWorkbook(stream, book => ReadSheets(book, decisions, ct));
        }
        catch (Exception e) when (e is ArgumentException or FormatException or IOException or System.Xml.XmlException or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException)
        { throw new InvalidDataException("Invalid XLSX.", e); }
    }
    private static T WithWorkbook<T>(Stream stream, Func<XLWorkbook, T> read)
    {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
            {
                if (zip.Entries.Count > 1000 || zip.Entries.Sum(e => e.Length) > 96 * 1024 * 1024 ||
                    zip.GetEntry("xl/workbook.xml") == null ||
                    zip.Entries.Any(e => e.FullName.StartsWith("xl/externalLinks/", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException();
            }
            stream.Position = 0;
            using var book = new XLWorkbook(stream);
            return read(book);
    }
    private static List<SpecificationSourceRow> ReadSheets(XLWorkbook book, Dictionary<int, Decision> decisions, CancellationToken ct)
    {
        var docs = Sheet(book, "Documents", "File", "SHA256", "Status", "Document type", "Material code");
        var sources = new Dictionary<(string, string), SpecificationSource?>();
        foreach (var row in docs.Rows())
        {
            ct.ThrowIfCancellationRequested();
            if (docs.Text(row, "Status") != "extracted") continue;
            var file = docs.Text(row, "File");
            var hash = docs.Text(row, "SHA256").Trim().ToUpperInvariant();
            var type = docs.Text(row, "Document type");
            if (file.Length == 0 || hash.Length != 64 || !hash.All(Uri.IsHexDigit) ||
                (!TdsExtractionRules.IsTechnicalOrSafetySheet(type) && type.Trim().ToUpperInvariant() is not ("PDS" or "TDS / ANALYSIS CERTIFICATE"))) continue;
            var doc = new SpecificationSource(file, hash, type, docs.Text(row, "Material code"),
                docs.Text(row, "Product"), docs.Text(row, "Product code / grade"), docs.Text(row, "Manufacturer"),
                docs.Text(row, "Revision"), docs.Text(row, "Issue date (source)"), docs.Text(row, "Language"));
            if (!sources.TryAdd((file, hash), doc)) sources[(file, hash)] = null;
        }

        var specs = Sheet(book, "Specifications", "File", "SHA256", "Specification", "Material code", "Value / range (original)");
        var ordinals = new Dictionary<(string, string), int>();
        var rows = new List<SpecificationSourceRow>();
        foreach (var row in specs.Rows())
        {
            ct.ThrowIfCancellationRequested();
            var key = (specs.Text(row, "File"), specs.Text(row, "SHA256").Trim().ToUpperInvariant());
            var ordinal = ordinals[key] = ordinals.GetValueOrDefault(key) + 1;
            var name = specs.Text(row, "Specification");
            if (!decisions.Remove(row.RowNumber(), out var decision)) throw new InvalidDataException("QC source row missing.");
            if (decision.Keep && !decision.Names.Contains(name.Trim())) throw new InvalidDataException("QC row and source name differ.");
            rows.Add(new(sources.GetValueOrDefault(key), ordinal, specs.Text(row, "Material code"),
                decision.Standard, name, specs.Text(row, "Value / range (original)"),
                specs.Text(row, "Unit"), specs.Text(row, "Test method"), specs.Text(row, "Conditions"),
                specs.Text(row, "Source location"), specs.Text(row, "Evidence (original)")));
        }
        if (decisions.Count != 0) throw new InvalidDataException("QC rows exceed source workbook.");
        return rows;
    }

    private sealed record Decision(bool Keep, string Standard, HashSet<string> Names);

    private static Dictionary<int, Decision> ReadDecisions(XLWorkbook book, CancellationToken ct)
    {
        var mapping = Sheet(book, "Name mapping", "Decision", "Specification", "Original specification variants",
            "Specifications source rows");
        var decisions = new Dictionary<int, Decision>();
        foreach (var row in mapping.Rows())
        {
            ct.ThrowIfCancellationRequested();
            var keep = mapping.Text(row, "Decision").Trim().Equals("Keep", StringComparison.OrdinalIgnoreCase);
            var standard = keep ? mapping.Text(row, "Specification").Trim() : "";
            if (keep && standard.Length == 0) throw new InvalidDataException("Keep requires a QC standard.");
            var names = mapping.Text(row, "Original specification variants").Split(" | ", StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var decision = new Decision(keep, standard, names);
            foreach (var part in mapping.Text(row, "Specifications source rows").Split(','))
            {
                var bounds = part.Split('-', StringSplitOptions.TrimEntries);
                if (bounds.Length > 2 || !int.TryParse(bounds[0], out int first) ||
                    !int.TryParse(bounds[^1], out int last) || first < 2 || last < first || last > 120000)
                    throw new InvalidDataException("Invalid QC source row range.");
                for (int i = first; i <= last; i++)
                    if (!decisions.TryAdd(i, decision)) throw new InvalidDataException("Repeated QC decision for source row.");
            }
        }
        return decisions;
    }
    private sealed record Table(IXLWorksheet Sheet, Dictionary<string, int> Columns)
    {
        public IEnumerable<IXLRow> Rows() => Sheet.RowsUsed(XLCellsUsedOptions.Contents).Skip(1);
        public string Text(IXLRow row, string name)
        {
            if (!Columns.TryGetValue(name, out var column)) return "";
            var cell = row.Cell(column);
            if (cell.HasFormula) throw new InvalidDataException("Expected a source value.");
            return cell.GetString();
        }
    }

    private static Table Sheet(XLWorkbook book, string name, params string[] required)
    {
        if (!book.TryGetWorksheet(name, out var sheet) || sheet.LastRowUsed()?.RowNumber() > 120000)
            throw new InvalidDataException();
        var columns = sheet.Row(1).CellsUsed().ToDictionary(c => c.GetString().Trim(), c => c.Address.ColumnNumber,
            StringComparer.OrdinalIgnoreCase);
        if (!required.All(columns.ContainsKey)) throw new InvalidDataException();
        return new(sheet, columns);
    }
}

