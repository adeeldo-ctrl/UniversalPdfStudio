using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace UniversalPdfStudio.Services;

public static class FileAssociationService
{
    public const string AppDisplayName = "PDF EDITOR";
    public const string PublisherName = "MADE BY M ADEEL";
    private const string LegacyAppDisplayName = "Universal PDF Studio";
    public const string ProgId = "UniversalPdfStudio.Document";
    private const string CapabilitiesKey = @"Software\UniversalPdfStudio\Capabilities";

    [DllImport("shell32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    [ComImport]
    [Guid("1f76a169-f994-40ac-8fc8-0959e8874710")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationAssociationRegistrationUI
    {
        [PreserveSig]
        int LaunchAdvancedAssociationUI([MarshalAs(UnmanagedType.LPWStr)] string pszAppRegistryName);
    }

    [ComImport]
    [Guid("1968106d-f3b5-44cf-890e-116fcb9ecef1")]
    private class ApplicationAssociationRegistrationUI { }

    public static void RegisterPdfFileAssociation()
    {
        try
        {
            string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "UniversalPdfStudio.exe");
            string pdfIconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "PdfFileIcon.ico");
            string iconRef = File.Exists(pdfIconPath) ? $"\"{pdfIconPath}\",0" : $"\"{exePath}\",0";
            string appIconRef = $"\"{exePath}\",0";
            string openCmd = $"\"{exePath}\" \"%1\"";

            // 1. ProgID for PDF EDITOR. Keep the stable ProgID so existing user defaults still work.
            using (var progKey = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
            {
                progKey.SetValue(null, "PDF Document (PDF EDITOR)");
                progKey.SetValue("FriendlyTypeName", "PDF Document");
                using var iconKey = progKey.CreateSubKey("DefaultIcon");
                iconKey.SetValue(null, iconRef);
                using var cmdKey = progKey.CreateSubKey(@"shell\open\command");
                cmdKey.SetValue(null, openCmd);
                using var openKey = progKey.CreateSubKey(@"shell\open");
                openKey.SetValue("FriendlyAppName", AppDisplayName);
            }

            // 2. OpenWithProgids under .pdf (non-destructive; never touches UserChoice)
            using (var extKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.pdf\OpenWithProgids"))
            {
                extKey.SetValue(ProgId, string.Empty, RegistryValueKind.String);
            }

            // 3. Applications\UniversalPdfStudio.exe for Windows "Open With" dialog
            using (var appKey = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\UniversalPdfStudio.exe"))
            {
                appKey.SetValue("FriendlyAppName", AppDisplayName);
                using var iconKey = appKey.CreateSubKey("DefaultIcon");
                iconKey.SetValue(null, appIconRef);
                using var supKey = appKey.CreateSubKey("SupportedTypes");
                supKey.SetValue(".pdf", string.Empty);
                using var cmdKey = appKey.CreateSubKey(@"shell\open\command");
                cmdKey.SetValue(null, openCmd);
            }

            // 4. Capabilities & RegisteredApplications for Windows 10/11 Default Apps Settings
            using (var capKey = Registry.CurrentUser.CreateSubKey(CapabilitiesKey))
            {
                capKey.SetValue("ApplicationName", AppDisplayName);
                capKey.SetValue("ApplicationDescription", "PDF EDITOR — PDF editing and conversion by M Adeel.");
                capKey.SetValue("ApplicationIcon", appIconRef);
                capKey.SetValue("Publisher", PublisherName);

                using var assocKey = capKey.CreateSubKey("FileAssociations");
                assocKey.SetValue(".pdf", ProgId);
            }

            using (var regApps = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            {
                // Remove the old display label only; never modify the user's protected UserChoice.
                regApps.DeleteValue(LegacyAppDisplayName, throwOnMissingValue: false);
                regApps.SetValue(AppDisplayName, CapabilitiesKey);
            }

            SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // Non-fatal if registry write is restricted by policy
        }
    }

    public static bool IsDefaultPdfHandler()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.pdf\UserChoice");
            var progId = key?.GetValue("ProgId") as string;
            return string.Equals(progId, ProgId, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void OpenWindowsDefaultAppsSettings()
    {
        RegisterPdfFileAssociation();

        // Try Windows classic association UI first (when supported), then Windows 10/11 Settings Default Apps
        try
        {
            if (Environment.OSVersion.Version.Build < 22000)
            {
                var ui = (IApplicationAssociationRegistrationUI)new ApplicationAssociationRegistrationUI();
                int hr = ui.LaunchAdvancedAssociationUI(AppDisplayName);
                if (hr == 0) return;
            }
        }
        catch
        {
            // Fall through to modern ms-settings URI
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"ms-settings:defaultapps?registeredAppUser={Uri.EscapeDataString(AppDisplayName)}",
                UseShellExecute = true
            });
        }
        catch
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:defaultapps",
                UseShellExecute = true
            });
        }
    }
}
