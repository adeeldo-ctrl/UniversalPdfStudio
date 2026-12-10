using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;

namespace UniversalPdfStudio.Services;

/// <summary>
/// Uses the installed Microsoft Excel application as the authoritative workbook
/// layout engine for PDF export. Returns null when Excel is not installed.
/// </summary>
internal static class ExcelNativePdfExport
{
    public static bool IsAvailable =>
        OperatingSystem.IsWindows() && Type.GetTypeFromProgID("Excel.Application") is not null;

    public static byte[]? TryExportWithInstalledExcel(string xlsxPath)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        Type? excelType = Type.GetTypeFromProgID("Excel.Application");
        if (excelType is null)
            return null;

        string tempPdf = Path.Combine(Path.GetTempPath(), $"PdfEditor_Excel_{Guid.NewGuid():N}.pdf");
        Exception? failure = null;
        byte[]? result = null;

        var thread = new Thread(() =>
        {
            object? application = null;
            object? workbooks = null;
            object? workbook = null;

            try
            {
                dynamic excel = Activator.CreateInstance(excelType)
                    ?? throw new InvalidOperationException("Microsoft Excel could not be started.");

                application = excel;
                excel.Visible = false;
                excel.DisplayAlerts = false;
                excel.ScreenUpdating = false;
                excel.EnableEvents = false;
                excel.AutomationSecurity = 3; // msoAutomationSecurityForceDisable

                workbooks = excel.Workbooks;
                dynamic books = workbooks;
                workbook = books.Open(Path.GetFullPath(xlsxPath), 0, true);
                dynamic book = workbook;

                // Recalculate before publishing so formula results are current.
                try { book.Calculate(); } catch { /* Some protected workbooks disallow explicit calculation. */ }

                // Type=0 is xlTypePDF. IgnorePrintAreas=false honors each sheet's
                // print area, orientation, margins, scaling and page setup.
                book.ExportAsFixedFormat(
                    0,
                    tempPdf,
                    0,
                    true,
                    false,
                    Type.Missing,
                    Type.Missing,
                    false);

                if (!File.Exists(tempPdf))
                    throw new IOException("Excel completed PDF export but did not create the output file.");

                result = File.ReadAllBytes(tempPdf);
                if (result.Length == 0)
                    throw new IOException("Excel produced an empty PDF.");
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                try
                {
                    if (workbook is not null)
                    {
                        ((dynamic)workbook).Close(false);
                        Marshal.FinalReleaseComObject(workbook);
                    }
                }
                catch { }

                try
                {
                    if (workbooks is not null)
                        Marshal.FinalReleaseComObject(workbooks);
                }
                catch { }

                try
                {
                    if (application is not null)
                    {
                        ((dynamic)application).Quit();
                        Marshal.FinalReleaseComObject(application);
                    }
                }
                catch { }
            }
        });

        thread.IsBackground = true;
        thread.Name = "Excel native PDF export";
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        try
        {
            if (failure is not null)
                ExceptionDispatchInfo.Capture(failure).Throw();

            return result;
        }
        finally
        {
            try { if (File.Exists(tempPdf)) File.Delete(tempPdf); } catch { }
        }
    }
}
