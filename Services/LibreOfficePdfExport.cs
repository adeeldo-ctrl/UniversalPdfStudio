using System.Diagnostics;
using System.IO;

namespace UniversalPdfStudio.Services;

/// <summary>
/// Optional free local Office-to-PDF fallback using an installed LibreOffice executable.
/// PDF EDITOR does not download or bundle LibreOffice.
/// </summary>
public static class LibreOfficePdfExport
{
    private static readonly string[] CommonExecutablePaths =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreOffice", "program", "soffice.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "LibreOffice", "program", "soffice.exe")
    ];

    public static bool IsAvailable => FindExecutable() is not null;

    public static async Task<byte[]?> TryExportToPdfAsync(string inputPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(inputPath) || !File.Exists(inputPath))
            throw new FileNotFoundException("The Office document could not be found.", inputPath);

        string? executable = FindExecutable();
        if (executable is null) return null;

        string workRoot = Path.Combine(Path.GetTempPath(), "PdfEditorLibreOffice", Guid.NewGuid().ToString("N"));
        string outputDirectory = Path.Combine(workRoot, "output");
        string profileDirectory = Path.Combine(workRoot, "profile");
        Directory.CreateDirectory(outputDirectory);
        Directory.CreateDirectory(profileDirectory);

        string outputPath = Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(inputPath) + ".pdf");
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workRoot
        };

        startInfo.ArgumentList.Add("--headless");
        startInfo.ArgumentList.Add("--nologo");
        startInfo.ArgumentList.Add("--nodefault");
        startInfo.ArgumentList.Add("--norestore");
        startInfo.ArgumentList.Add("--nolockcheck");
        startInfo.ArgumentList.Add("-env:UserInstallation=" + new Uri(profileDirectory).AbsoluteUri);
        startInfo.ArgumentList.Add("--convert-to");
        startInfo.ArgumentList.Add("pdf");
        startInfo.ArgumentList.Add("--outdir");
        startInfo.ArgumentList.Add(outputDirectory);
        startInfo.ArgumentList.Add(Path.GetFullPath(inputPath));

        try
        {
            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
                throw new InvalidOperationException("LibreOffice could not be started.");

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));

            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch { /* Best-effort process cleanup. */ }

                if (cancellationToken.IsCancellationRequested) throw;
                throw new TimeoutException("LibreOffice conversion exceeded the 90-second limit.");
            }

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0 || !File.Exists(outputPath))
            {
                string details = string.Join(Environment.NewLine, new[] { stderr.Trim(), stdout.Trim() }.Where(s => s.Length > 0));
                throw new InvalidOperationException("LibreOffice could not convert this document to PDF." +
                    (details.Length > 0 ? Environment.NewLine + details : string.Empty));
            }

            byte[] result = await File.ReadAllBytesAsync(outputPath, cancellationToken).ConfigureAwait(false);
            if (result.Length == 0) throw new InvalidDataException("LibreOffice produced an empty PDF.");
            return result;
        }
        finally
        {
            try { if (Directory.Exists(workRoot)) Directory.Delete(workRoot, recursive: true); }
            catch { /* Temporary files are best-effort cleanup only. */ }
        }
    }

    private static string? FindExecutable()
    {
        foreach (string candidate in CommonExecutablePaths)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                return candidate;
        }

        string? pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathValue)) return null;

        foreach (string directory in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                string candidate = Path.Combine(directory.Trim('"'), "soffice.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // Ignore malformed PATH entries.
            }
        }

        return null;
    }
}
