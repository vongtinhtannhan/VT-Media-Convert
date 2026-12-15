using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

public partial class MainViewModel
{
    private readonly StoreUpdateChecker _storeUpdateChecker = new();

    private static Version CurrentAppVersion => typeof(MainViewModel).Assembly.GetName().Version ?? new Version(0, 0, 0);

    public string AppTitle { get; } = $"VT Media Convert v{CurrentAppVersion.ToString(3)}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAvailableUpdate))]
    [NotifyPropertyChangedFor(nameof(AvailableUpdateText))]
    private StoreRelease? _availableUpdate;

    public bool HasAvailableUpdate => AvailableUpdate is not null;

    public string AvailableUpdateText => AvailableUpdate is null ? string.Empty : $"Có bản mới v{AvailableUpdate.Version}";

    /// <summary>Kiểm tra nền khi khởi động: mất mạng hoặc lỗi trang chỉ ghi log, không làm phiền người dùng.</summary>
    internal async Task DetectNewVersionAsync()
    {
        try
        {
            AvailableUpdate = await _storeUpdateChecker.CheckAsync(CurrentAppVersion);
        }
        catch (Exception ex)
        {
            AppLogService.Write("Update", "Không tự kiểm tra được phiên bản mới.", ex);
        }
    }

    [RelayCommand]
    public void OpenUpdatePage()
    {
        if (AvailableUpdate is null) return;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = AvailableUpdate.PageUrl, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogService.Write("Update", "Không mở được trang tải bản mới.", ex);
            _dialogs.Error($"Không mở được trình duyệt. Hãy truy cập: {AvailableUpdate.PageUrl}", "Lỗi cập nhật");
        }
    }

    private async Task CheckStoreForUpdateInteractiveAsync()
    {
        AvailableUpdate = await _storeUpdateChecker.CheckAsync(CurrentAppVersion);
        if (AvailableUpdate is null)
            _dialogs.Info($"Bạn đang dùng phiên bản mới nhất (v{CurrentAppVersion.ToString(3)}).", "Cập nhật");
        else if (_dialogs.Confirm($"Đã có phiên bản {AvailableUpdate.Version}. Mở trang tải về?", "Cập nhật"))
            OpenUpdatePage();
    }
}
