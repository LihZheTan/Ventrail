using Ventrail.Models;

namespace Ventrail.Services.Implementations;

/// <summary>Picks the comparison for a document's type: Word, Excel, PowerPoint, CSV or PDF.</summary>
public static class DocumentDiff
{
    public static bool IsDocument(string filePath) => KindOf(filePath) is not null;

    /// <summary>What to call the file in a message, or null if it isn't one of these types.</summary>
    public static string? KindOf(string filePath) =>
        WordDocumentDiff.IsWordDocument(filePath) ? "Word document"
        : SpreadsheetDiff.IsSpreadsheet(filePath) ? "Excel workbook"
        : PresentationDiff.IsPresentation(filePath) ? "PowerPoint presentation"
        : CsvDiff.IsCsv(filePath) ? "CSV file"
        : PdfDiff.IsPdf(filePath) ? "PDF"
        : null;

    /// <summary>
    /// What changed between two copies (null = the file didn't exist on that side), or null if a copy
    /// can't be read as its type, for example because it is damaged or password-protected.
    /// </summary>
    public static FileDiff? Build(string filePath, byte[]? before, byte[]? after, int maxLines) =>
        WordDocumentDiff.IsWordDocument(filePath) ? WordDocumentDiff.Build(filePath, before, after, maxLines)
        : SpreadsheetDiff.IsSpreadsheet(filePath) ? SpreadsheetDiff.Build(filePath, before, after, maxLines)
        : PresentationDiff.IsPresentation(filePath) ? PresentationDiff.Build(filePath, before, after, maxLines)
        : CsvDiff.IsCsv(filePath) ? CsvDiff.Build(filePath, before, after, maxLines)
        : PdfDiff.IsPdf(filePath) ? PdfDiff.Build(filePath, before, after, maxLines)
        : null;
}
