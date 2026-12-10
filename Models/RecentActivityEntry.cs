namespace UniversalPdfStudio.Models;

public sealed class RecentActivityEntry
{
    public string Action { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public DateTimeOffset TimestampUtc { get; set; }

    public string DisplayTime => TimestampUtc.ToLocalTime().ToString("dd MMM, HH:mm");

    public RecentActivityEntry() { }

    public RecentActivityEntry(string action, string fileName, DateTimeOffset timestampUtc)
    {
        Action = action;
        FileName = fileName;
        TimestampUtc = timestampUtc;
    }
}
