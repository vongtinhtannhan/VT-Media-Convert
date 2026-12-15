using CommunityToolkit.Mvvm.ComponentModel;

namespace VTMediaConvert.Models;

public enum AudioEditMode
{
    Trim,
    Merge
}

/// <summary>FFT noise reduction (afftdn) strength for tape/vinyl hiss and steady background noise.</summary>
public enum NoiseReductionLevel
{
    Off,
    Light,
    Medium,
    Strong
}

public enum AudioMergeTransitionMode
{
    Direct,
    Crossfade,
    SilenceGap
}

public partial class AudioEditSegment : ObservableObject
{
    [ObservableProperty] private int _displayIndex = 1;
    [ObservableProperty] private string _filePath = string.Empty;
    [ObservableProperty] private string _fileName = string.Empty;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _artist = string.Empty;
    [ObservableProperty] private double _startSeconds;
    [ObservableProperty] private double _endSeconds;
    [ObservableProperty] private TimeSpan _sourceDuration;
    [ObservableProperty] private int _sampleRate;
    [ObservableProperty] private int _bitsPerSample;
    [ObservableProperty] private int _channels;
    [ObservableProperty] private double _fadeInSeconds;
    [ObservableProperty] private double _fadeOutSeconds;
    [ObservableProperty] private string? _waveformImagePath;
    [ObservableProperty] private bool _isSelected;

    public double DurationSeconds => Math.Max(0, EndSeconds - StartSeconds);
    public string DurationFormatted => TimeSpan.FromSeconds(DurationSeconds).ToString(@"mm\:ss\.fff");
    public string SourceDurationFormatted => SourceDuration.ToString(@"mm\:ss");
    public string StartFormatted => TimeSpan.FromSeconds(StartSeconds).ToString(@"mm\:ss\.fff");
    public string EndFormatted => TimeSpan.FromSeconds(EndSeconds).ToString(@"mm\:ss\.fff");

    partial void OnStartSecondsChanged(double value)
    {
        OnPropertyChanged(nameof(DurationSeconds));
        OnPropertyChanged(nameof(DurationFormatted));
        OnPropertyChanged(nameof(StartFormatted));
    }

    partial void OnEndSecondsChanged(double value)
    {
        OnPropertyChanged(nameof(DurationSeconds));
        OnPropertyChanged(nameof(DurationFormatted));
        OnPropertyChanged(nameof(EndFormatted));
    }
}
