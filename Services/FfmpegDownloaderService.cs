namespace VTMediaConvert.Services;

/// <summary>
/// Keeps the former one-click downloader disabled until publisher authenticity can be verified.
/// </summary>
public sealed class FfmpegDownloaderService
{
    public const string DisabledReason =
        "Tải FFmpeg tự động đang tạm dừng vì chưa có chữ ký hoặc khóa công khai chính thức để xác thực nhà phát hành.";

    public Task<string?> DownloadAndInstallAsync(
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AppLogService.Write("FFmpeg", DisabledReason);
        return Task.FromResult<string?>(null);
    }
}
