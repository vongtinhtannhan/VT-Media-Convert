using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

/// <summary>"Is anything running?" for keep-awake and the taskbar button.</summary>
public partial class MainViewModel
{
    internal KeepAwakeService KeepAwake { get; set; } = new();

    /// <summary>The last finished run had failures; cleared when the window is looked at.</summary>
    [ObservableProperty]
    private bool _hasUnseenFailure;

    private bool _wasAnyTaskRunning;

    public bool IsAnyTaskRunning => IsConverting || IsImageConverting || IsAiBusy || IsAudioEditing || IsAudioCdBusy ||
        IsReplayGainScanning || IsVideoToolBusy;

    /// <summary>Progress (0-100) of the running task, whichever tab is open.</summary>
    public double RunningTaskPercent =>
        IsConverting ? OverallProgress
        : IsImageConverting ? ImageOverallProgress
        : IsAiBusy ? AiProgress
        : IsAudioEditing ? AudioEditProgress
        : IsAudioCdBusy ? AudioCdProgress
        : IsReplayGainScanning ? ReplayGainProgress
        : IsVideoToolBusy ? VideoToolProgress
        : 0;

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        switch (e.PropertyName)
        {
            case nameof(IsConverting) or nameof(IsImageConverting) or nameof(IsAiBusy)
                or nameof(IsAudioEditing) or nameof(IsAudioCdBusy) or nameof(IsReplayGainScanning)
                or nameof(IsVideoToolBusy):
                // Only a run that starts from idle clears it: tasks can overlap.
                if (IsAnyTaskRunning && !_wasAnyTaskRunning) HasUnseenFailure = false;
                _wasAnyTaskRunning = IsAnyTaskRunning;
                KeepAwake.Set(ShouldStayAwake);
                base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(IsAnyTaskRunning)));
                base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(RunningTaskPercent)));
                break;
            case nameof(IsQueuePaused) or nameof(IsShutdownPending):
                KeepAwake.Set(ShouldStayAwake);
                break;
            case nameof(OverallProgress) or nameof(ImageOverallProgress) or nameof(AiProgress)
                or nameof(AudioEditProgress) or nameof(AudioCdProgress) or nameof(ReplayGainProgress)
                or nameof(VideoToolProgress):
                base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(RunningTaskPercent)));
                break;
        }
    }

    // A paused queue does no work, so the computer may sleep unless something else is running.
    private bool ShouldStayAwake =>
        (IsConverting && !IsQueuePaused) || IsImageConverting || IsAiBusy || IsAudioEditing || IsAudioCdBusy ||
        IsReplayGainScanning || IsVideoToolBusy || IsShutdownPending;
}
