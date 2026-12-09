using System.IO;

namespace UniversalPdfStudio.Models;

public sealed class CombineFileItem
{
    public string FilePath { get; }
    public string DisplayName { get; }
    public string Details { get; }

    public CombineFileItem(string filePath)
    {
        FilePath = filePath;
        DisplayName = Path.GetFileName(filePath);
        try
        {
            var info = new FileInfo(filePath);
            Details = $"{info.Length / 1024d:N0} KB · Modified {info.LastWriteTime:dd MMM yyyy}";
        }
        catch
        {
            Details = filePath;
        }
    }
}
