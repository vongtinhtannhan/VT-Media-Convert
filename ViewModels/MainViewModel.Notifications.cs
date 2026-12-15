using CommunityToolkit.Mvvm.ComponentModel;

namespace VTMediaConvert.ViewModels;

public sealed record AppNotification(string Title, string Message, bool IsWarning);

public partial class MainViewModel
{
    [ObservableProperty] private bool _notifyOnQueueComplete = true;
    [ObservableProperty] private bool _minimizeToTrayWhenWatching = true;

    partial void OnNotifyOnQueueCompleteChanged(bool value) { if (_settingsLoaded) SaveSettings(); }
    partial void OnMinimizeToTrayWhenWatchingChanged(bool value) { if (_settingsLoaded) SaveSettings(); }

    /// <summary>The window shows these as Windows notifications when it is not in front.</summary>
    public event Action<AppNotification>? NotificationRequested;

    internal void RaiseNotification(string title, string message, bool warning = false)
    {
        if (NotifyOnQueueComplete)
            NotificationRequested?.Invoke(new AppNotification(title, message, warning));
    }
}
