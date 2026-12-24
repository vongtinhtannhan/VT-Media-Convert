using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

public partial class MainViewModel
{
    internal const int ShutdownCountdownSeconds = 60;

    /// <summary>Starts a program after a batch. Tests replace it, so they never shut the PC down.</summary>
    internal Action<ProcessStartInfo> LaunchProcess { get; set; } = info =>
    {
        using var process = Process.Start(info);
        // Opening a folder may reuse a running Explorer, which gives no process back.
        if (process is null && !info.UseShellExecute)
            throw new InvalidOperationException("Windows không khởi chạy được chương trình đã chọn.");
    };

    [ObservableProperty] private bool _isShutdownPending;
    [ObservableProperty] private string _shutdownCountdownText = string.Empty;

    private DispatcherTimer? _shutdownTimer;
    private int _shutdownSecondsLeft;
    private bool _postActionDeclined;
    private (string Path, string Arguments)? _approvedCommand;

    partial void OnSelectedPostActionChanged(PostConversionAction value)
    {
        OnPropertyChanged(nameof(IsCustomPostCommandSelected));
        _postActionDeclined = false;
        if (value != PostConversionAction.ShutdownPc) CancelShutdown();
    }

    /// <summary>
    /// Asks what has to be asked while somebody is still at the PC. Declining only drops the
    /// action; the result is false when the batch must not start.
    /// </summary>
    private bool PreparePostConversionAction(bool unattended)
    {
        CancelShutdown();
        _postActionDeclined = false;
        _approvedCommand = null;
        if (unattended) return true;

        switch (SelectedPostAction)
        {
            case PostConversionAction.ShutdownPc:
                _postActionDeclined = !_dialogs.Confirm(
                    $"Máy tính sẽ tự tắt khi chuyển đổi xong, sau {ShutdownCountdownSeconds} giây đếm ngược (có nút Hủy).\n\n" +
                    "Chọn Có để tự tắt máy, chọn Không để chỉ chuyển đổi.", "Tự tắt máy khi xong");
                break;
            case PostConversionAction.CustomCommand:
                if (ResolveCustomPostCommand() is not { } executable) return false;
                if (ConfirmCustomPostCommand(executable))
                    _approvedCommand = (executable, CustomPostCommandArguments);
                else
                    _postActionDeclined = true;
                break;
        }
        return true;
    }

    private void StartShutdownCountdown()
    {
        _shutdownSecondsLeft = ShutdownCountdownSeconds;
        UpdateShutdownCountdownText();
        IsShutdownPending = true;
        if (_shutdownTimer is null)
        {
            _shutdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _shutdownTimer.Tick += (_, _) => TickShutdownCountdown();
        }
        _shutdownTimer.Start();
        AppLogService.Write("PostAction", "Bắt đầu đếm ngược tắt máy.");
    }

    internal void TickShutdownCountdown()
    {
        if (!IsShutdownPending) return;
        if (IsAnyTaskRunning || IsImporting || IsImageImporting || IsMidiTranscriptionInProgress)
        {
            _shutdownSecondsLeft = ShutdownCountdownSeconds;
            ShutdownCountdownText = "Đang chờ tác vụ khác hoàn tất rồi mới đếm ngược.";
            return;
        }
        if (--_shutdownSecondsLeft <= 0)
            ShutdownNow();
        else
            UpdateShutdownCountdownText();
    }

    private void UpdateShutdownCountdownText() =>
        ShutdownCountdownText = $"Máy tính sẽ tắt sau {_shutdownSecondsLeft} giây.";

    [RelayCommand]
    public void CancelShutdown()
    {
        _shutdownTimer?.Stop();
        if (!IsShutdownPending) return;
        IsShutdownPending = false;
        AppLogService.Write("PostAction", "Đã hủy tắt máy.");
    }

    [RelayCommand]
    public void ShutdownNow()
    {
        if (!IsShutdownPending) return;
        _shutdownTimer?.Stop();
        IsShutdownPending = false;
        try
        {
            AppLogService.Write("PostAction", "Tắt máy sau khi chuyển đổi.");
            // Windows implies /f for any time-out above zero, which would discard unsaved documents
            // of other programs. The countdown is therefore ours, and this call has no time-out.
            LaunchProcess(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            AppLogService.Write("PostAction", "Không tắt được máy.", ex);
            _dialogs.Error($"Không tắt được máy: {ex.Message}", "Tắt máy");
        }
    }

    private void ExecutePostConversionAction(IEnumerable<AudioFileItem> completedItems)
    {
        if (_postActionDeclined) return;
        try
        {
            string actualOutputDirectory = ResolveCompletedOutputDirectory(completedItems) ?? OutputDirectory;
            switch (SelectedPostAction)
            {
                case PostConversionAction.OpenOutputFolder:
                    if (Directory.Exists(actualOutputDirectory))
                        LaunchProcess(new ProcessStartInfo("explorer.exe", actualOutputDirectory) { UseShellExecute = true });
                    break;
                case PostConversionAction.PlayBeep:
                    System.Media.SystemSounds.Asterisk.Play();
                    break;
                case PostConversionAction.ShutdownPc:
                    StartShutdownCountdown();
                    break;
                case PostConversionAction.CustomCommand:
                    ExecuteCustomPostCommand(actualOutputDirectory);
                    break;
            }
        }
        catch (Exception ex) { AppLogService.Write("PostAction", "Tác vụ sau chuyển đổi thất bại.", ex); }
    }

    private static string? ResolveCompletedOutputDirectory(IEnumerable<AudioFileItem> completedItems) =>
        completedItems
            .Where(item => !string.IsNullOrWhiteSpace(item.OutputFilePath))
            .Select(item => Path.GetDirectoryName(item.OutputFilePath!))
            .FirstOrDefault(directory => !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory));

    private string? ResolveCustomPostCommand()
    {
        string executable = CustomPostCommandPath.Trim().Trim('"');
        if (File.Exists(executable)) return executable;
        _dialogs.Warning("Hãy chọn đường dẫn tới tệp chương trình tồn tại trước khi bật lệnh tùy chỉnh.", "Lệnh sau chuyển đổi");
        return null;
    }

    private bool ConfirmCustomPostCommand(string executable) =>
        _dialogs.Confirm($"Cho phép chạy chương trình bên ngoài sau khi chuyển đổi?\n\n{executable}", "Xác nhận chạy lệnh ngoài");

    private void ExecuteCustomPostCommand(string actualOutputDirectory)
    {
        if (ResolveCustomPostCommand() is not { } executable) return;
        // Approved before the batch, unless it was chosen or changed while converting.
        if (_approvedCommand != (executable, CustomPostCommandArguments) && !ConfirmCustomPostCommand(executable)) return;

        string args = CustomPostCommandArguments
            .Replace("{OutputDirectory}", QuoteCommandArgument(actualOutputDirectory), StringComparison.OrdinalIgnoreCase)
            .Replace("{CompletedCount}", CompletedFilesCount.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.GetFullPath(executable),
            Arguments = args,
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        LaunchProcess(startInfo);
        AppLogService.Write("PostAction", "Đã khởi chạy lệnh hậu xử lý.");
    }
}
