using System.IO;
using System.Text.Json;
using UniversalPdfStudio.Models;

namespace UniversalPdfStudio.Services;

public sealed class AppSettings
{
    // Existing installations retain their saved dark/light preference. New installs
    // start in the Hybrid theme (light canvas + navy navigation).
    public bool IsDarkTheme { get; set; } = false;
    public List<string> RecentFiles { get; set; } = [];
    public List<string> PinnedFiles { get; set; } = [];
    public Dictionary<string, DateTimeOffset> LastOpenedUtc { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<RecentActivityEntry> RecentActivity { get; set; } = [];
    public string AiEndpoint { get; set; } = "http://localhost:11434/v1";
    public string AiModel { get; set; } = "qwen2.5:7b";
    public bool IncludePdfTextContext { get; set; } = false;
}

public static class AppSettingsService
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "UniversalPdfStudio",
        "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch
        {
            // Return default settings if file is unreadable.
        }

        return new AppSettings();
    }

    public static bool TrySave(AppSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath)!;
            Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            var temporaryPath = SettingsPath + ".tmp";
            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, SettingsPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings,
                new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Ignore settings write failure.
        }
    }
}
