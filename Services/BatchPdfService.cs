using System.IO;
using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Services;

public enum BatchPdfOperation
{
    Rotate,
    AddPageNumbers,
    Compress,
    Watermark,
    Protect,
    Ocr
}

public sealed record BatchPdfOptions(
    BatchPdfOperation Operation,
    int RotationDegrees = 90,
    string PageNumberPrefix = "",
    string PageNumberSuffix = "",
    string HeaderText = "",
    string FooterText = "",
    int StartingPageNumber = 1,
    int DigitWidth = 1,
    bool IncludeTotalPages = false,
    double FontSize = 10,
    PdfEditorService.PdfPageNumberPosition PageNumberPosition = PdfEditorService.PdfPageNumberPosition.BottomCenter,
    CompressionLevel CompressionLevel = CompressionLevel.Medium,
    WatermarkConfig? Watermark = null,
    PdfProtectionOptions? Protection = null,
    string? OcrLanguageTag = null,
    bool OcrVisibleEditableText = false);

public sealed record BatchPdfFileResult(
    string SourcePath,
    string? OutputPath,
    bool Succeeded,
    string? Error);

public sealed record BatchPdfProgress(int Completed, int Total, string CurrentFile, string? Detail = null);

/// <summary>
/// Runs supported PDF operations across a list of files without modifying their sources.
/// Each output is created exclusively; existing files are never overwritten.
/// </summary>
public static class BatchPdfService
{
    public static IReadOnlyList<BatchPdfFileResult> ProcessFiles(
        IEnumerable<string> inputPaths,
        string outputDirectory,
        BatchPdfOptions options,
        IProgress<BatchPdfProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Operation == BatchPdfOperation.Ocr)
            throw new InvalidOperationException("Batch OCR is asynchronous. Call ProcessFilesAsync for the OCR operation.");
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new ArgumentException("Choose an output folder.", nameof(outputDirectory));

        var paths = inputPaths.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0)
            throw new ArgumentException("Add at least one PDF file to the batch.", nameof(inputPaths));
        if (options.Operation == BatchPdfOperation.Rotate && options.RotationDegrees % 90 != 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Rotation must be a multiple of 90 degrees.");
        if (options.Operation == BatchPdfOperation.AddPageNumbers &&
            (options.StartingPageNumber < 0 || options.DigitWidth is < 1 or > 12 || options.FontSize is < 5 or > 48))
            throw new ArgumentOutOfRangeException(nameof(options), "Check the page-number settings.");

        Directory.CreateDirectory(outputDirectory);
        string outputRoot = Path.GetFullPath(outputDirectory);
        var results = new List<BatchPdfFileResult>(paths.Length);

        foreach (string sourcePath in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? outputPath = null;
            try
            {
                if (!File.Exists(sourcePath))
                    throw new FileNotFoundException("The source PDF was not found.", sourcePath);

                byte[] sourceBytes = File.ReadAllBytes(sourcePath);
                if (sourceBytes.Length == 0)
                    throw new InvalidDataException("The source PDF is empty.");

                byte[] outputBytes = options.Operation switch
                {
                    BatchPdfOperation.Rotate => PdfEditorService.RotatePages(
                        sourceBytes, Enumerable.Range(0, GetPageCount(sourceBytes)).ToArray(), options.RotationDegrees),
                    BatchPdfOperation.AddPageNumbers => PdfEditorService.AddPageNumbers(
                        sourceBytes, options.PageNumberPrefix, options.PageNumberSuffix,
                        options.HeaderText, options.FooterText, options.StartingPageNumber,
                        options.DigitWidth, options.IncludeTotalPages, options.FontSize, options.PageNumberPosition),
                    BatchPdfOperation.Compress => PdfEditorService.CompressPdf(sourceBytes, options.CompressionLevel),
                    BatchPdfOperation.Watermark when options.Watermark is { IsEnabled: true } watermark =>
                        WatermarkService.SyncWatermarksToPdf(sourceBytes, new[] { watermark.Clone() }),
                    BatchPdfOperation.Watermark =>
                        throw new ArgumentException("Choose and enable a watermark before running the batch."),
                    BatchPdfOperation.Protect when options.Protection is { } protection =>
                        PdfSecurityService.Protect(sourceBytes, protection),
                    BatchPdfOperation.Protect =>
                        throw new ArgumentException("Enter separate open and owner passwords before running batch protection."),
                    _ => throw new ArgumentOutOfRangeException(nameof(options), "Unsupported batch operation.")
                };

                cancellationToken.ThrowIfCancellationRequested();
                outputPath = WriteUniqueOutputFile(
                    outputRoot,
                    Path.GetFileNameWithoutExtension(sourcePath),
                    options.Operation.ToString().ToLowerInvariant(),
                    outputBytes);

                results.Add(new BatchPdfFileResult(sourcePath, outputPath, true, null));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                results.Add(new BatchPdfFileResult(sourcePath, null, false, ex.Message));
            }
            finally
            {
                progress?.Report(new BatchPdfProgress(results.Count, paths.Length, Path.GetFileName(sourcePath)));
            }
        }

        return results;
    }

    /// <summary>
    /// Runs batch operations that may require asynchronous platform services. OCR is
    /// performed on detected scanned pages and adds a searchable text layer or reconstructed visible text; source files
    /// are preserved and every result is written to a new collision-safe path.
    /// </summary>
    public static async Task<IReadOnlyList<BatchPdfFileResult>> ProcessFilesAsync(
        IEnumerable<string> inputPaths,
        string outputDirectory,
        BatchPdfOptions options,
        IProgress<BatchPdfProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPaths);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Operation != BatchPdfOperation.Ocr)
            return await Task.Run(() => ProcessFiles(inputPaths, outputDirectory, options, progress, cancellationToken), cancellationToken);
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new ArgumentException("Choose an output folder.", nameof(outputDirectory));

        var paths = inputPaths.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0)
            throw new ArgumentException("Add at least one PDF file to the batch.", nameof(inputPaths));

        Directory.CreateDirectory(outputDirectory);
        string outputRoot = Path.GetFullPath(outputDirectory);
        var results = new List<BatchPdfFileResult>(paths.Length);
        foreach (string sourcePath in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(sourcePath))
                    throw new FileNotFoundException("The source PDF was not found.", sourcePath);
                byte[] sourceBytes = await File.ReadAllBytesAsync(sourcePath, cancellationToken);
                if (sourceBytes.Length == 0)
                    throw new InvalidDataException("The source PDF is empty.");

                var scannedPages = await OcrService.DetectScannedPagesAsync(sourceBytes, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (scannedPages.Count == 0)
                    throw new InvalidDataException("No scanned or image-only pages were detected. This PDF may already contain selectable text.");

                int totalPages = GetPageCount(sourceBytes);
                var ocrProgress = new Progress<OcrProgressUpdate>(update =>
                {
                    string detail = $"{update.Stage} — page {update.CurrentPageNumber}/{update.TotalDocumentPages}, " +
                        $"scanned pages {update.CompletedScannedPages}/{update.TotalScannedPages}, " +
                        $"recognized words {update.RecognizedWords}";
                    progress?.Report(new BatchPdfProgress(results.Count, paths.Length, Path.GetFileName(sourcePath), detail));
                });
                var ocr = await OcrService.RunOcrAsync(
                    sourceBytes,
                    scannedPages,
                    languageTag: options.OcrLanguageTag,
                    visibleEditableText: options.OcrVisibleEditableText,
                    progress: ocrProgress,
                    totalDocumentPages: totalPages,
                    cancellationToken: cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();
                string outputPath = await WriteUniqueOutputFileAsync(
                    outputRoot,
                    Path.GetFileNameWithoutExtension(sourcePath),
                    "ocr",
                    ocr.SearchablePdfBytes,
                    cancellationToken);
                results.Add(new BatchPdfFileResult(sourcePath, outputPath, true, null));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                results.Add(new BatchPdfFileResult(sourcePath, null, false, ex.Message));
            }
            finally
            {
                progress?.Report(new BatchPdfProgress(results.Count, paths.Length, Path.GetFileName(sourcePath)));
            }
        }
        return results;
    }

    private static int GetPageCount(byte[] pdfBytes)
    {
        using var stream = new MemoryStream(pdfBytes, writable: false);
        using var document = PdfSharp.Pdf.IO.PdfReader.Open(stream, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
        return document.PageCount;
    }

    // Reserve the output name atomically. A separate File.Exists check followed by
    // FileMode.CreateNew has a race when two batch jobs target the same folder.
    private static string WriteUniqueOutputFile(
        string directory,
        string baseName,
        string operation,
        byte[] bytes)
    {
        string stem = $"{baseName}_{operation}";
        for (int suffix = 1; ; suffix++)
        {
            string candidate = Path.Combine(directory, suffix == 1 ? stem + ".pdf" : $"{stem}_{suffix}.pdf");
            FileStream output;
            try
            {
                output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (File.Exists(candidate))
            {
                // Another process/job already reserved this name. Try the next suffix.
                continue;
            }

            using (output)
            {
                try
                {
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                    return candidate;
                }
                catch
                {
                    output.Dispose();
                    if (File.Exists(candidate)) File.Delete(candidate);
                    throw;
                }
            }
        }
    }

    private static async Task<string> WriteUniqueOutputFileAsync(
        string directory,
        string baseName,
        string operation,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        string stem = $"{baseName}_{operation}";
        for (int suffix = 1; ; suffix++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string candidate = Path.Combine(directory, suffix == 1 ? stem + ".pdf" : $"{stem}_{suffix}.pdf");
            FileStream output;
            try
            {
                output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (File.Exists(candidate))
            {
                // Another process/job already reserved this name. Try the next suffix.
                continue;
            }

            await using (output)
            {
                try
                {
                    await output.WriteAsync(bytes, cancellationToken);
                    await output.FlushAsync(cancellationToken);
                    output.Flush(true);
                    return candidate;
                }
                catch
                {
                    await output.DisposeAsync();
                    if (File.Exists(candidate)) File.Delete(candidate);
                    throw;
                }
            }
        }
    }
}
