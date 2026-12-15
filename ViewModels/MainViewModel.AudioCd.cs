using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VTMediaConvert.Helpers;
using VTMediaConvert.Services;
using VTMediaConvert.Services.AudioCd;

namespace VTMediaConvert.ViewModels;

/// <summary>One audio track row in the "Rip Audio CD" panel (title/artist are editable).</summary>
public partial class AudioCdTrackRow : ObservableObject
{
    public int Number { get; init; }
    public string DurationFormatted { get; init; } = string.Empty;
    [ObservableProperty] private bool _isSelected = true;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _artist = string.Empty;
}

public partial class MainViewModel
{
    private readonly AudioCdRipService _audioCdRipService = new();
    private CdToc? _audioCdToc;
    private DiscMetadata? _audioCdMetadata;
    private CancellationTokenSource? _audioCdCts;

    public ObservableCollection<string> AudioCdDrives { get; } = new();
    public ObservableCollection<AudioCdTrackRow> AudioCdTracks { get; } = new();

    [ObservableProperty] private string? _selectedAudioCdDrive;
    [ObservableProperty] private string _audioCdAlbum = string.Empty;
    [ObservableProperty] private string _audioCdAlbumArtist = string.Empty;
    [ObservableProperty] private string _audioCdStatusText = "Cho đĩa CD nhạc vào ổ rồi bấm \"Đọc đĩa\".";
    [ObservableProperty] private double _audioCdProgress;
    [ObservableProperty] private bool _isAudioCdBusy;
    [ObservableProperty] private bool _hasAudioCdLoaded;
    [ObservableProperty] private bool _useOnlineDiscLookup = true;
    [ObservableProperty] private int _cdReadOffsetSamples;
    [ObservableProperty] private bool _cdVerifyRip = true;

    partial void OnUseOnlineDiscLookupChanged(bool value) { if (_settingsLoaded) SaveSettings(); }
    partial void OnCdReadOffsetSamplesChanged(int value) { if (_settingsLoaded) SaveSettings(); }
    partial void OnCdVerifyRipChanged(bool value) { if (_settingsLoaded) SaveSettings(); }

    [RelayCommand]
    public void RefreshAudioCdDrives() => ApplyAudioCdDrives(CdDriveReader.GetOpticalDrives());

    private bool _refreshingCdDrives;

    /// <summary>
    /// Drive enumeration can stall on sleeping optical drives or disconnected network
    /// mappings; run it off the UI thread when the tab opens.
    /// </summary>
    private async Task RefreshAudioCdDrivesInBackgroundAsync()
    {
        if (_refreshingCdDrives) return;
        _refreshingCdDrives = true;
        try
        {
            var drives = await Task.Run(CdDriveReader.GetOpticalDrives);
            ApplyAudioCdDrives(drives);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogService.Write("AudioCd", "Không liệt kê được ổ CD/DVD.", ex);
        }
        finally
        {
            _refreshingCdDrives = false;
        }
    }

    private void ApplyAudioCdDrives(IReadOnlyList<string> drives)
    {
        string? previous = SelectedAudioCdDrive;
        AudioCdDrives.Clear();
        foreach (string drive in drives)
            AudioCdDrives.Add(drive);
        SelectedAudioCdDrive = AudioCdDrives.Contains(previous ?? "") ? previous : AudioCdDrives.FirstOrDefault();
        if (AudioCdDrives.Count == 0)
            AudioCdStatusText = "Không tìm thấy ổ CD/DVD trên máy.";
    }

    [RelayCommand]
    public async Task ReadAudioCdAsync()
    {
        if (IsAudioCdBusy) return;
        if (AudioCdDrives.Count == 0) RefreshAudioCdDrives();
        if (string.IsNullOrWhiteSpace(SelectedAudioCdDrive))
        {
            _dialogs.Warning("Không tìm thấy ổ CD/DVD. Hãy cắm ổ đĩa rồi thử lại.", "Rip Audio CD");
            return;
        }

        IsAudioCdBusy = true;
        _audioCdCts = new CancellationTokenSource();
        AudioCdStatusText = $"Đang đọc mục lục đĩa ở ổ {SelectedAudioCdDrive}:...";
        try
        {
            string drive = SelectedAudioCdDrive;
            bool online = UseOnlineDiscLookup;
            var token = _audioCdCts.Token;
            var (toc, metadata) = await Task.Run(async () =>
            {
                using var reader = CdDriveReader.Open(drive);
                var readToc = reader.ReadToc();
                if (readToc.AudioTracks.Count == 0)
                    throw new InvalidDataException("Đĩa này không có track âm thanh (có thể là CD dữ liệu).");
                return (readToc, await _audioCdRipService.ReadMetadataAsync(reader, readToc, online, token));
            }, token);

            _audioCdToc = toc;
            _audioCdMetadata = metadata;
            AudioCdAlbum = metadata.Album;
            AudioCdAlbumArtist = metadata.AlbumArtist;
            AudioCdTracks.Clear();
            foreach (var track in toc.AudioTracks)
            {
                var info = metadata.Track(track.Number)!;
                AudioCdTracks.Add(new AudioCdTrackRow
                {
                    Number = track.Number,
                    Title = info.Title,
                    Artist = info.Artist,
                    DurationFormatted = FormatHelpers.FormatDuration(TimeSpan.FromSeconds(toc.GetTrackLengthSectors(track) / 75.0))
                });
            }
            HasAudioCdLoaded = true;
            AudioCdStatusText = $"{toc.AudioTracks.Count} track • thông tin từ {metadata.Source}" +
                (metadata.CoverArt is { Length: > 0 } ? " • có ảnh bìa" : "");
        }
        catch (OperationCanceledException)
        {
            AudioCdStatusText = "Đã hủy đọc đĩa.";
        }
        catch (Exception ex)
        {
            HasAudioCdLoaded = false;
            AudioCdStatusText = $"Không đọc được đĩa: {ex.Message}";
            AppLogService.Write("AudioCD", "Đọc đĩa CD thất bại.", ex);
        }
        finally
        {
            IsAudioCdBusy = false;
            _audioCdCts?.Dispose();
            _audioCdCts = null;
        }
    }

    [RelayCommand]
    public async Task RipAudioCdAsync()
    {
        if (IsAudioCdBusy) return;
        if (_audioCdToc is null || _audioCdMetadata is null || string.IsNullOrWhiteSpace(SelectedAudioCdDrive))
        {
            _dialogs.Warning("Hãy bấm \"Đọc đĩa\" trước khi rip.", "Rip Audio CD");
            return;
        }
        var selected = AudioCdTracks.Where(t => t.IsSelected).Select(t => t.Number).ToList();
        if (selected.Count == 0)
        {
            _dialogs.Warning("Chưa chọn track nào để rip.", "Rip Audio CD");
            return;
        }

        // Apply the user's edits to the metadata used for tags, CUE and file names.
        _audioCdMetadata.Album = AudioCdAlbum.Trim();
        _audioCdMetadata.AlbumArtist = AudioCdAlbumArtist.Trim();
        foreach (var row in AudioCdTracks)
        {
            var info = _audioCdMetadata.Track(row.Number)!;
            info.Title = row.Title.Trim();
            info.Artist = row.Artist.Trim();
        }
        AudioCdRipService.FillMissingTracks(_audioCdMetadata, _audioCdToc);

        IsAudioCdBusy = true;
        AudioCdProgress = 0;
        _audioCdCts = new CancellationTokenSource();
        var options = new AudioCdRipOptions
        {
            ReadOffsetSamples = CdReadOffsetSamples,
            Verify = CdVerifyRip,
            UseOnlineServices = UseOnlineDiscLookup
        };
        var progress = new Progress<AudioCdRipProgress>(p =>
        {
            AudioCdProgress = (p.TrackIndex + p.Fraction) / p.TrackCount * 100;
            AudioCdStatusText = p.Message;
        });
        try
        {
            string drive = SelectedAudioCdDrive;
            var toc = _audioCdToc;
            var metadata = _audioCdMetadata;
            string outputRoot = OutputDirectory;
            var token = _audioCdCts.Token;
            var result = await Task.Run(async () =>
            {
                using var reader = CdDriveReader.Open(drive);
                return await _audioCdRipService.RipAsync(reader, toc, metadata, selected, outputRoot, options, progress, token);
            }, token);

            AudioCdProgress = 100;
            string verdict = result.AllAccurate ? "tất cả track khớp AccurateRip"
                : result.Tracks.Any(t => t.AccurateRip.Status == AccurateRipStatus.Mismatch) ? "có track KHÔNG khớp AccurateRip"
                : "chưa được AccurateRip xác nhận";
            AudioCdStatusText = $"Đã rip {result.Tracks.Count} track ({verdict})" +
                (result.SuspiciousTrackCount > 0 ? $", {result.SuspiciousTrackCount} track nghi lỗi đọc — xem log." : ".");
            AppLogService.Write("AudioCD", $"Rip xong vào {result.OutputDirectory}: {AudioCdStatusText}");
            RaiseNotification("Rip CD xong", $"{_audioCdMetadata.AlbumArtist} - {_audioCdMetadata.Album}: {AudioCdStatusText}",
                warning: !result.AllAccurate || result.SuspiciousTrackCount > 0);
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{result.OutputDirectory}\"") { UseShellExecute = true }); }
            catch (Exception ex) { AppLogService.Write("AudioCD", "Không mở được thư mục đầu ra.", ex); }
        }
        catch (OperationCanceledException)
        {
            AudioCdStatusText = "Đã hủy rip CD. Các track đã xong vẫn được giữ trong thư mục đầu ra.";
        }
        catch (Exception ex)
        {
            AudioCdStatusText = $"Rip CD thất bại: {ex.Message}";
            AppLogService.Write("AudioCD", "Rip CD thất bại.", ex);
        }
        finally
        {
            IsAudioCdBusy = false;
            _audioCdCts?.Dispose();
            _audioCdCts = null;
        }
    }

    [RelayCommand]
    public void CancelAudioCd() => _audioCdCts?.Cancel();

    /// <summary>"Track 01", "Album - Track 01" or empty: titles that online metadata may replace.</summary>
    internal static bool IsPlaceholderTrackTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) ||
        System.Text.RegularExpressions.Regex.IsMatch(title, @"(^|\s-\s)Track\s*\d{1,2}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Identifies imported CD images (CUE/BIN, NRG, ISO) on MusicBrainz by their rebuilt TOC.</summary>
    private async Task<Dictionary<string, DiscMetadata>> LookupDiscImageMetadataAsync(
        IEnumerable<(string ImagePath, CueTrackInfo Track)> discImageTracks, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, DiscMetadata>(StringComparer.OrdinalIgnoreCase);
        var musicBrainz = new MusicBrainzService();
        foreach (var image in discImageTracks.GroupBy(pair => pair.ImagePath, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tracks = image.Select(pair => pair.Track).ToList();
            if (!tracks.Any(t => IsPlaceholderTrackTitle(t.Title))) continue;
            var toc = DiscImageAudioService.BuildTocFromTracks(tracks);
            if (toc is null) continue;
            try
            {
                OverallProgressText = $"Đang tra thông tin đĩa {Path.GetFileName(image.Key)} trên MusicBrainz...";
                if (await musicBrainz.LookupAsync(toc, downloadCover: true, cancellationToken) is { } metadata)
                {
                    result[image.Key] = metadata;
                    AppLogService.Write("MusicBrainz", $"'{Path.GetFileName(image.Key)}' = {metadata.AlbumArtist} - {metadata.Album} ({toc.MusicBrainzDiscId}).");
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                AppLogService.Write("MusicBrainz", $"Không tra được '{Path.GetFileName(image.Key)}'.", ex);
            }
        }
        return result;
    }
}
