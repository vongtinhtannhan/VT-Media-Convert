using System.Diagnostics;
using System.IO;

namespace VTMediaConvert.Services;

/// <summary>Builds and executes safe FFmpeg commands for subtitle extraction and text-format conversion.</summary>
public sealed class SubtitleService
{
    public static List<string> BuildExtractArguments(string inputPath, int subtitleOrdinal, string outputPath)
    {
        if (subtitleOrdinal < 0) throw new ArgumentOutOfRangeException(nameof(subtitleOrdinal));
        string codec = Path.GetExtension(outputPath).ToLowerInvariant() switch
        {
            ".srt" => "srt",
            ".ass" or ".ssa" => "ass",
            ".sup" => "copy",
            ".idx" or ".sub" => throw new NotSupportedException("FFmpeg đi kèm không xuất được cặp VobSub .idx/.sub. Hãy chọn giữ track phụ đề khi xuất MKV."),
            _ => throw new ArgumentException("Xuất phụ đề hỗ trợ SRT, ASS/SSA và PGS (.sup).", nameof(outputPath))
        };
        var arguments = new List<string> { "-y", "-hide_banner", "-i", inputPath, "-map", $"0:s:{subtitleOrdinal}", "-vn", "-an", "-c:s", codec };
        string extension = Path.GetExtension(outputPath).ToLowerInvariant();
        if (extension == ".sup")
            arguments.AddRange(["-f", "sup"]);
        arguments.Add(outputPath);
        return arguments;
    }

    public static List<string> BuildConvertArguments(string inputPath, string outputPath)
    {
        string sourceExtension = Path.GetExtension(inputPath).ToLowerInvariant();
        string outputExtension = Path.GetExtension(outputPath).ToLowerInvariant();
        if (sourceExtension is not (".srt" or ".ass" or ".ssa") || outputExtension is not (".srt" or ".ass" or ".ssa"))
            throw new ArgumentException("Chuyển đổi phụ đề hiện hỗ trợ SRT và ASS/SSA.");
        string codec = outputExtension == ".srt" ? "srt" : "ass";
        return ["-y", "-hide_banner", "-i", inputPath, "-map", "0:s:0", "-c:s", codec, outputPath];
    }

    public async Task RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
    {
        string ffmpegPath = FfmpegLocator.ResolveFfmpegPath()
            ?? throw new FileNotFoundException("Không tìm thấy FFmpeg để xử lý phụ đề.");
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (string argument in arguments) startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Không thể khởi chạy FFmpeg.");
        using var registration = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        string error = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error)
                ? $"FFmpeg kết thúc với mã lỗi {process.ExitCode}."
                : $"FFmpeg không xử lý được subtitle: {error.Trim()}");
    }
}
