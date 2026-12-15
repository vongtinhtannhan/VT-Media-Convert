using System.IO;
using System.Windows.Media;
using System.Windows.Threading;

namespace VTMediaConvert.Services;

public class AudioPlayerService : IDisposable
{
    private readonly MediaPlayer _mediaPlayer;
    private readonly DispatcherTimer _positionTimer;
    private bool _isDisposed;

    public event EventHandler<TimeSpan>? PositionChanged;
    public event EventHandler<bool>? PlaybackStateChanged;
    public event EventHandler? MediaEnded;

    public string? CurrentFilePath { get; private set; }
    public bool IsPlaying { get; private set; }
    public TimeSpan Duration { get; private set; } = TimeSpan.Zero;
    public TimeSpan Position => _mediaPlayer.Position;

    public double Volume
    {
        get => _mediaPlayer.Volume;
        set => _mediaPlayer.Volume = Math.Clamp(value, 0.0, 1.0);
    }

    public AudioPlayerService()
    {
        _mediaPlayer = new MediaPlayer();
        _mediaPlayer.MediaOpened += OnMediaOpened;
        _mediaPlayer.MediaEnded += OnMediaEnded;
        _mediaPlayer.MediaFailed += OnMediaFailed;

        _positionTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _positionTimer.Tick += (s, e) =>
        {
            if (IsPlaying)
            {
                PositionChanged?.Invoke(this, _mediaPlayer.Position);
            }
        };
    }

    public void Play(string filePath, TimeSpan? startAt = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return;

        if (CurrentFilePath != filePath)
        {
            CurrentFilePath = filePath;
            _mediaPlayer.Open(new Uri(filePath));
        }

        if (startAt.HasValue)
        {
            _mediaPlayer.Position = startAt.Value;
        }

        _mediaPlayer.Play();
        IsPlaying = true;
        _positionTimer.Start();
        PlaybackStateChanged?.Invoke(this, true);
    }

    public void Pause()
    {
        _mediaPlayer.Pause();
        IsPlaying = false;
        _positionTimer.Stop();
        PlaybackStateChanged?.Invoke(this, false);
    }

    public void TogglePlayPause()
    {
        if (IsPlaying)
            Pause();
        else if (!string.IsNullOrEmpty(CurrentFilePath))
        {
            _mediaPlayer.Play();
            IsPlaying = true;
            _positionTimer.Start();
            PlaybackStateChanged?.Invoke(this, true);
        }
    }

    public void Stop()
    {
        _mediaPlayer.Stop();
        _mediaPlayer.Position = TimeSpan.Zero;
        IsPlaying = false;
        _positionTimer.Stop();
        PlaybackStateChanged?.Invoke(this, false);
        PositionChanged?.Invoke(this, TimeSpan.Zero);
    }

    public void Seek(TimeSpan position)
    {
        _mediaPlayer.Position = position;
        PositionChanged?.Invoke(this, position);
    }

    /// <summary>
    /// Seamlessly switches track (for A/B Test between Original vs Converted) without losing current playback position
    /// </summary>
    public void SwitchTrackSeamless(string newFilePath)
    {
        if (string.IsNullOrWhiteSpace(newFilePath) || !File.Exists(newFilePath))
            return;

        TimeSpan currentPos = _mediaPlayer.Position;
        bool wasPlaying = IsPlaying;

        CurrentFilePath = newFilePath;
        _mediaPlayer.Open(new Uri(newFilePath));
        _mediaPlayer.Position = currentPos;

        if (wasPlaying)
        {
            _mediaPlayer.Play();
            IsPlaying = true;
            _positionTimer.Start();
        }
    }

    private void OnMediaOpened(object? sender, EventArgs e)
    {
        if (_mediaPlayer.NaturalDuration.HasTimeSpan)
        {
            Duration = _mediaPlayer.NaturalDuration.TimeSpan;
        }
    }

    private void OnMediaEnded(object? sender, EventArgs e)
    {
        IsPlaying = false;
        _positionTimer.Stop();
        PlaybackStateChanged?.Invoke(this, false);
        MediaEnded?.Invoke(this, EventArgs.Empty);
    }

    private void OnMediaFailed(object? sender, ExceptionEventArgs e)
    {
        Stop();
    }

    public void Dispose()
    {
        if (!_isDisposed)
        {
            _isDisposed = true;
            _positionTimer.Stop();
            _mediaPlayer.Close();
        }
    }
}
