using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

public partial class MainViewModel
{
    private bool _ffprobeOffered;

    internal Func<bool> HasFfprobe { get; set; } = () => FfmpegLocator.ResolveFfprobePath() is not null;

    internal Func<IProgress<double>, CancellationToken, Task> DownloadFfprobe { get; set; } = async (progress, token) =>
    {
        await new FfprobeInstaller().InstallAsync(progress, token);
        FfmpegLocator.Invalidate();
    };

    /// <summary>
    /// Offers to download ffprobe when it is missing, at most once per session.
    /// Without it, media details are still read through FFmpeg, only less accurately.
    /// </summary>
    public async Task OfferFfprobeAsync(CancellationToken token = default)
    {
        if (_ffprobeOffered || HasFfprobe()) return;
        _ffprobeOffered = true;

        if (!_dialogs.Confirm(
                $"Để đọc chính xác thông tin video (khung hình/giây, góc xoay, track), ứng dụng cần ffprobe.\n\n" +
                $"Tải ngay khoảng {FfprobeInstaller.PackageBytes / 1024 / 1024} MB từ bản phát hành FFmpeg của gyan.dev trên GitHub?\n" +
                "Chỉ tải một lần. Chọn Không thì vẫn chuyển đổi được, thông tin đọc qua FFmpeg có thể thiếu.",
                "Tải ffprobe"))
            return;

        try
        {
            var progress = new Progress<double>(percent =>
            {
                OverallProgress = percent;
                OverallProgressText = $"Đang tải ffprobe… {percent:0}%";
            });
            await DownloadFfprobe(progress, token);
            OverallProgressText = "Đã tải xong ffprobe.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _ffprobeOffered = false;
            throw;
        }
        catch (Exception ex)
        {
            _ffprobeOffered = false;
            AppLogService.Write("FFmpeg", "Không tải được ffprobe.", ex);
            _dialogs.Warning($"Không tải được ffprobe: {ex.Message}\n\nỨng dụng tiếp tục đọc thông tin qua FFmpeg.", "Tải ffprobe");
        }
    }
}
