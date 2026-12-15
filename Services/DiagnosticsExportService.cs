using System.IO.Compression;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace VTMediaConvert.Services;

/// <summary>Creates a minimal support archive without copying user settings or media files.</summary>
public static class DiagnosticsExportService
{
    public static void CreateArchive(string destinationPath, string? ffmpegPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        string fullPath = Path.GetFullPath(destinationPath);
        string? destinationDirectory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(destinationDirectory))
            throw new ArgumentException("Đường dẫn lưu gói chẩn đoán không hợp lệ.", nameof(destinationPath));
        Directory.CreateDirectory(destinationDirectory);

        using var archive = ZipFile.Open(fullPath, ZipArchiveMode.Create);
        foreach (string logPath in Directory.Exists(AppLogService.LogDirectory)
                     ? Directory.EnumerateFiles(AppLogService.LogDirectory, "*.log*", SearchOption.TopDirectoryOnly)
                     : Enumerable.Empty<string>())
        {
            if (string.Equals(Path.GetFullPath(logPath), fullPath, StringComparison.OrdinalIgnoreCase)) continue;
            archive.CreateEntryFromFile(logPath, $"logs/{Path.GetFileName(logPath)}", CompressionLevel.Fastest);
        }

        string appVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";
        var report = new StringBuilder()
            .AppendLine("VT Media Convert - Diagnostic report")
            .AppendLine($"CreatedUtc: {DateTimeOffset.UtcNow:O}")
            .AppendLine($"AppVersion: {appVersion}")
            .AppendLine($"OS: {RuntimeInformation.OSDescription}")
            .AppendLine($"OSArchitecture: {RuntimeInformation.OSArchitecture}")
            .AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}")
            .AppendLine($"ProcessArchitecture: {RuntimeInformation.ProcessArchitecture}")
            .AppendLine($"ProcessorCount: {Environment.ProcessorCount}")
            .AppendLine($"FFmpegConfigured: {!string.IsNullOrWhiteSpace(ffmpegPath)}")
            .ToString();
        using var reportStream = archive.CreateEntry("system-info.txt", CompressionLevel.Fastest).Open();
        using var writer = new StreamWriter(reportStream, new UTF8Encoding(false));
        writer.Write(report);
    }
}
