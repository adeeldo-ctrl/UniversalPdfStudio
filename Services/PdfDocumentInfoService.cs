using System.IO;
using PdfSharp.Pdf.IO;

namespace UniversalPdfStudio.Services;

public sealed record PdfPageInspection(
    int PageNumber,
    double WidthPoints,
    double HeightPoints,
    int RotationDegrees);

public sealed record PdfDocumentInspection(
    string Title,
    string Author,
    string Subject,
    string Keywords,
    string Creator,
    string Producer,
    DateTime CreationDate,
    DateTime ModificationDate,
    int PageCount,
    IReadOnlyList<PdfPageInspection> Pages);

/// <summary>
/// Reads document metadata and page geometry without modifying or saving the source PDF.
/// </summary>
public static class PdfDocumentInfoService
{
    /// <summary>
    /// Writes standard document information fields to a new PDF byte array.
    /// The supplied source bytes are never modified.
    /// </summary>
    public static byte[] UpdateMetadata(
        byte[] pdfBytes,
        string? title,
        string? author,
        string? subject,
        string? keywords)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        if (pdfBytes.Length == 0)
            throw new InvalidDataException("The source PDF is empty.");

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        document.Info.Title = title?.Trim() ?? string.Empty;
        document.Info.Author = author?.Trim() ?? string.Empty;
        document.Info.Subject = subject?.Trim() ?? string.Empty;
        document.Info.Keywords = keywords?.Trim() ?? string.Empty;

        using var output = new MemoryStream();
        document.Save(output, false);
        return output.ToArray();
    }

    public static PdfDocumentInspection Inspect(byte[] pdfBytes)
    {
        ArgumentNullException.ThrowIfNull(pdfBytes);
        if (pdfBytes.Length == 0)
            throw new InvalidDataException("The source PDF is empty.");

        using var input = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfReader.Open(input, PdfDocumentOpenMode.Import);

        var pages = new List<PdfPageInspection>(document.PageCount);
        for (int index = 0; index < document.PageCount; index++)
        {
            var page = document.Pages[index];
            pages.Add(new PdfPageInspection(
                index + 1,
                page.Width.Point,
                page.Height.Point,
                ((page.Rotate % 360) + 360) % 360));
        }

        var info = document.Info;
        return new PdfDocumentInspection(
            info.Title ?? string.Empty,
            info.Author ?? string.Empty,
            info.Subject ?? string.Empty,
            info.Keywords ?? string.Empty,
            info.Creator ?? string.Empty,
            info.Producer ?? string.Empty,
            info.CreationDate,
            info.ModificationDate,
            document.PageCount,
            pages);
    }
}
