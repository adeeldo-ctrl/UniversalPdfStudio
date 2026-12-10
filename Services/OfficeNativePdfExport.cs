using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace UniversalPdfStudio.Services;

/// <summary>Native Microsoft Office PDF export on dedicated STA threads.</summary>
internal static class OfficeNativePdfExport
{
    public static bool IsWordAvailable => OperatingSystem.IsWindows() && Type.GetTypeFromProgID("Word.Application") is not null;
    public static bool IsPowerPointAvailable => OperatingSystem.IsWindows() && Type.GetTypeFromProgID("PowerPoint.Application") is not null;

    public static byte[]? TryExportWordToPdf(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        Type? type = Type.GetTypeFromProgID("Word.Application");
        if (type is null) return null;
        return RunOnSta("Word native PDF export", () =>
        {
            object? appObject = null, docsObject = null, docObject = null;
            string output = Path.Combine(Path.GetTempPath(), $"PdfEditor_Word_{Guid.NewGuid():N}.pdf");
            try
            {
                dynamic app = Activator.CreateInstance(type) ?? throw new InvalidOperationException("Microsoft Word could not be started.");
                appObject = app;
                app.Visible = false;
                app.DisplayAlerts = 0;
                app.AutomationSecurity = 3; // msoAutomationSecurityForceDisable
                docsObject = app.Documents;
                dynamic docs = docsObject;
                docObject = docs.Open(Path.GetFullPath(path), false, true, false);
                ((dynamic)docObject).ExportAsFixedFormat(output, 17); // wdExportFormatPDF
                return ReadAndDelete(output);
            }
            finally
            {
                try { if (docObject is not null) { ((dynamic)docObject).Close(0); Marshal.FinalReleaseComObject(docObject); } } catch { }
                try { if (docsObject is not null) Marshal.FinalReleaseComObject(docsObject); } catch { }
                try { if (appObject is not null) { ((dynamic)appObject).Quit(0); Marshal.FinalReleaseComObject(appObject); } } catch { }
            }
        });
    }

    public static byte[]? TryExportPowerPointToPdf(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        Type? type = Type.GetTypeFromProgID("PowerPoint.Application");
        if (type is null) return null;
        return RunOnSta("PowerPoint native PDF export", () =>
        {
            object? appObject = null, presentationsObject = null, presentationObject = null;
            string output = Path.Combine(Path.GetTempPath(), $"PdfEditor_PowerPoint_{Guid.NewGuid():N}.pdf");
            try
            {
                dynamic app = Activator.CreateInstance(type) ?? throw new InvalidOperationException("Microsoft PowerPoint could not be started.");
                appObject = app;
                app.AutomationSecurity = 3; // msoAutomationSecurityForceDisable
                presentationsObject = app.Presentations;
                dynamic presentations = presentationsObject;
                presentationObject = presentations.Open(Path.GetFullPath(path), -1, 0, 0);
                ((dynamic)presentationObject).SaveAs(output, 32); // ppSaveAsPDF
                return ReadAndDelete(output);
            }
            finally
            {
                try { if (presentationObject is not null) { ((dynamic)presentationObject).Close(); Marshal.FinalReleaseComObject(presentationObject); } } catch { }
                try { if (presentationsObject is not null) Marshal.FinalReleaseComObject(presentationsObject); } catch { }
                try { if (appObject is not null) { ((dynamic)appObject).Quit(); Marshal.FinalReleaseComObject(appObject); } } catch { }
            }
        });
    }

    private static byte[] RunOnSta(string name, Func<byte[]> action)
    {
        byte[]? result = null;
        Exception? failure = null;
        var thread = new Thread(() => { try { result = action(); } catch (Exception ex) { failure = ex; } })
        { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
        return result ?? throw new InvalidOperationException("Office did not produce a PDF.");
    }

    private static byte[] ReadAndDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) throw new IOException("Office completed export but did not create a PDF.");
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0) throw new IOException("Office produced an empty PDF.");
            return bytes;
        }
        finally { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    }
}
