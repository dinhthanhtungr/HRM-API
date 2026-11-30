using ClosedXML.Excel;
using HRM.Application.Features.PLM.Materials.TdsExtraction;

namespace HRM.Infrastructure.Services.Geminis.Materials;

/// <summary>Reads a server-selected prior export. Never imports company, user or material associations.</summary>
internal static class TdsWorkbookRecovery
{
    public static TdsRecoverySeed Load(string path)
    {
        using var book = new XLWorkbook(path);
        var documents = new Dictionary<string, TdsDocumentData>(StringComparer.OrdinalIgnoreCase);
        var quotaNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in DataRows(book, "Review", "File", 2, "Code"))
        {
            var name = Text(row, 1);
            if (name.Contains("TDS", StringComparison.OrdinalIgnoreCase) && Text(row, 2) == "gemini_local_quota_exceeded")
                quotaNames.Add(name);
        }

        var priority = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in DataRows(book, "Documents", "File", 6, "Document type"))
        {
            var status = Text(row, 3);
            if (status == "failed" && quotaNames.Contains(Text(row, 1))) priority.Add(Text(row, 1));
            if (status is not ("extracted" or "excluded")) continue;
            var hash = Text(row, 2);
            if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid recovery hash.");
            documents.Add(hash, new()
            {
                DocumentType = Text(row, 6), ProductName = Text(row, 7), ProductCode = Text(row, 8),
                Manufacturer = Text(row, 9), Revision = Text(row, 10), IssueDate = Text(row, 11),
                Language = Text(row, 12), Applications = Text(row, 13), Storage = Text(row, 14)
            });
        }
        foreach (var row in DataRows(book, "Specifications", "File", 12, "SHA256"))
        {
            documents[Text(row, 12)].Specifications.Add(new()
            {
                Name = Text(row, 3), Value = Text(row, 4), Unit = Text(row, 5), TestMethod = Text(row, 6),
                Conditions = Text(row, 7), SourceLocation = Text(row, 8), Evidence = Text(row, 9)
            });
        }
        return new(priority.ToArray(), documents);
    }

    private static IEnumerable<IXLRow> DataRows(XLWorkbook book, string name, string first, int column, string header)
    {
        var sheet = book.Worksheet(name);
        if (sheet.Cell(1, 1).GetString() != first || sheet.Cell(1, column).GetString() != header)
            throw new InvalidDataException("Invalid recovery worksheet.");
        return sheet.RowsUsed().Skip(1);
    }

    private static string Text(IXLRow row, int column) => row.Cell(column).GetString();
}
