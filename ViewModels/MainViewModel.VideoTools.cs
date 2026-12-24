using System.ComponentModel;
using VTMediaConvert.Models;
using VTMediaConvert.Services;

namespace VTMediaConvert.ViewModels;

/// <summary>Connects the video tools window to the rest of the app.</summary>
public partial class MainViewModel : IVideoToolsHost
{
    /// <summary>Lives as long as the app, so closing the window keeps the open file and the merge list.</summary>
    public VideoToolsViewModel VideoTools { get; }

    IDialogService IVideoToolsHost.Dialogs => _dialogs;

    string IVideoToolsHost.ResolveOutputDirectory(string sourcePath) =>
        ResolveFileOutputDirectory(sourcePath, OutputDirectory, SaveInSourceFolder);

    ConversionPreset IVideoToolsHost.CloneCurrentSettings() => CurrentSettings.Clone();

    void IVideoToolsHost.ReportFailure() => HasUnseenFailure = true;

    private void OnVideoToolsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VideoToolsViewModel.IsVideoToolBusy)) OnBusyChanged();
        else if (e.PropertyName == nameof(VideoToolsViewModel.VideoToolProgress)) OnPropertyChanged(nameof(RunningTaskPercent));
    }
}
