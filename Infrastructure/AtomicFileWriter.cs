using System.IO;

namespace UniversalPdfStudio.Infrastructure;

/// <summary>
/// Writes a complete file beside its destination and replaces the destination only
/// after all bytes have been written. Existing files remain intact on write failure.
/// </summary>
public static class AtomicFileWriter
{
    public static async Task WriteAllBytesAsync(
        string outputPath,
        ReadOnlyMemory<byte> contents,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("An output file path is required.", nameof(outputPath));
        if (contents.IsEmpty)
            throw new ArgumentException("The output content is empty.", nameof(contents));

        string fullPath = Path.GetFullPath(outputPath);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("The output directory could not be resolved.");
        Directory.CreateDirectory(directory);

        string name = Path.GetFileNameWithoutExtension(fullPath);
        string extension = Path.GetExtension(fullPath);
        string temporaryPath = Path.Combine(directory, $".{name}.{Guid.NewGuid():N}.tmp{extension}");

        try
        {
            await using (var stream = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true))
            {
                await stream.WriteAsync(contents, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            var temporaryInfo = new FileInfo(temporaryPath);
            if (!temporaryInfo.Exists || temporaryInfo.Length != contents.Length)
                throw new IOException("The temporary output file is incomplete.");

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch
            {
                // Preserve the original write or replacement exception.
            }
        }
    }
}
