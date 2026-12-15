using System.IO;
using System.Text.Json;
using VTMediaConvert.Helpers;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

/// <summary>Stores resumable conversion queue state in the current user's profile.</summary>
public sealed class ConversionQueueStore
{
    private const int CurrentSchemaVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public ConversionQueueStore(string? filePath = null)
    {
        FilePath = filePath ?? Path.Combine(AppPaths.RoamingDirectory, "conversion-queue.json");
    }

    public string FilePath { get; }
    public string? LastSaveError { get; private set; }

    // Writes are ordered by a sequence number so a slow background write can never
    // overwrite a newer snapshot (or resurrect a queue that was cleared meanwhile).
    private readonly object _writeLock = new();
    private readonly object _pendingLock = new();
    private long _sequence;
    private long _writtenSequence;
    private (long Sequence, PersistedConversionQueue Snapshot)? _pending;
    private bool _draining;
    private Task _drainTask = Task.CompletedTask;

    /// <summary>Builds the snapshot now and writes it synchronously.</summary>
    public int Save(
        IEnumerable<AudioFileItem> items,
        ConversionPreset? currentSettings,
        string outputDirectory,
        string outputFilePattern,
        bool saveInSourceFolder,
        bool preserveFolderStructure)
    {
        var snapshot = BuildSnapshot(items, currentSettings, outputDirectory, outputFilePattern, saveInSourceFolder, preserveFolderStructure);
        WriteSnapshot(Interlocked.Increment(ref _sequence), snapshot);
        return snapshot.Items.Count;
    }

    /// <summary>
    /// Captures the queue on the calling (UI) thread, then serializes and writes it on a
    /// background thread. Bursts collapse into one write of the latest snapshot. The
    /// returned task completes when no write is pending.
    /// </summary>
    public Task SaveInBackground(
        IEnumerable<AudioFileItem> items,
        ConversionPreset? currentSettings,
        string outputDirectory,
        string outputFilePattern,
        bool saveInSourceFolder,
        bool preserveFolderStructure)
    {
        var snapshot = BuildSnapshot(items, currentSettings, outputDirectory, outputFilePattern, saveInSourceFolder, preserveFolderStructure);
        long sequence = Interlocked.Increment(ref _sequence);
        lock (_pendingLock)
        {
            _pending = (sequence, snapshot);
            if (!_draining)
            {
                _draining = true;
                _drainTask = Task.Run(DrainPending);
            }
            return _drainTask;
        }
    }

    /// <summary>Waits for a pending background write (used on shutdown).</summary>
    public void Flush(TimeSpan timeout)
    {
        Task task;
        lock (_pendingLock) task = _drainTask;
        try { task.Wait(timeout); }
        catch (AggregateException ex) { AppLogService.Write("Queue", "Lỗi khi chờ ghi hàng đợi nền.", ex); }
    }

    private void DrainPending()
    {
        while (true)
        {
            (long Sequence, PersistedConversionQueue Snapshot) work;
            lock (_pendingLock)
            {
                if (_pending is null)
                {
                    _draining = false;
                    return;
                }
                work = _pending.Value;
                _pending = null;
            }
            WriteSnapshot(work.Sequence, work.Snapshot);
        }
    }

    private void WriteSnapshot(long sequence, PersistedConversionQueue snapshot)
    {
        string json;
        try
        {
            json = JsonSerializer.Serialize(snapshot, JsonOptions);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
        {
            LastSaveError = ex.GetBaseException().Message;
            AppLogService.Write("Queue", "Không thể tuần tự hoá hàng đợi.", ex);
            return;
        }

        lock (_writeLock)
        {
            if (sequence <= _writtenSequence) return; // a newer snapshot already landed
            LastSaveError = AtomicWrite(FilePath, json, out string? error) ? null : error ?? "Không thể lưu hàng đợi.";
            _writtenSequence = sequence;
        }
    }

    private static PersistedConversionQueue BuildSnapshot(
        IEnumerable<AudioFileItem> items,
        ConversionPreset? currentSettings,
        string outputDirectory,
        string outputFilePattern,
        bool saveInSourceFolder,
        bool preserveFolderStructure)
    {
        ArgumentNullException.ThrowIfNull(items);

        var snapshot = new PersistedConversionQueue
        {
            SchemaVersion = CurrentSchemaVersion,
            SavedAtUtc = DateTimeOffset.UtcNow,
            CurrentSettings = currentSettings?.Clone(),
            OutputDirectory = outputDirectory,
            OutputFilePattern = outputFilePattern,
            SaveInSourceFolder = saveInSourceFolder,
            PreserveFolderStructure = preserveFolderStructure
        };
        var coverIds = new Dictionary<byte[], string>(ReferenceEqualityComparer.Instance);
        foreach (var item in items.Where(item => string.IsNullOrWhiteSpace(item.TemporarySourcePath)))
        {
            var entry = PersistedQueueItem.FromItem(item);
            if (item.CoverArtOverrideBytes is { Length: > 0 } cover)
            {
                if (!coverIds.TryGetValue(cover, out string? id))
                {
                    id = Guid.NewGuid().ToString("N");
                    coverIds.Add(cover, id);
                    snapshot.CoverArtOverrides.Add(id, cover);
                }

                entry.CoverArtId = id;
            }
            snapshot.Items.Add(entry);
        }
        return snapshot;
    }

    public PersistedConversionQueue? Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return null;

            var snapshot = JsonSerializer.Deserialize<PersistedConversionQueue>(File.ReadAllText(FilePath));
            if (snapshot is null || snapshot.SchemaVersion != CurrentSchemaVersion)
            {
                AppLogService.Write("Queue", $"Bỏ qua hàng đợi có schema không tương thích trong '{FilePath}'.");
                return null;
            }

            return snapshot;
        }
        catch (Exception ex)
        {
            AppLogService.Write("Queue", "Không thể đọc hàng đợi đã lưu; file nguồn được giữ nguyên để khôi phục thủ công.", ex);
            return null;
        }
    }

    public void Clear()
    {
        long sequence = Interlocked.Increment(ref _sequence);
        lock (_writeLock)
        {
            if (sequence <= _writtenSequence) return;
            _writtenSequence = sequence; // older pending background writes are now obsolete
            LastSaveError = null;
            try
            {
                if (File.Exists(FilePath))
                    File.Delete(FilePath);
            }
            catch (Exception ex)
            {
                LastSaveError = ex.GetBaseException().Message;
                AppLogService.Write("Queue", "Không thể xóa snapshot hàng đợi trống.", ex);
            }
        }
    }

    private static bool AtomicWrite(string path, string content, out string? error)
    {
        string? temporaryPath = null;
        error = null;
        try
        {
            string directory = Path.GetDirectoryName(path) ?? throw new IOException("Không xác định được thư mục lưu hàng đợi.");
            Directory.CreateDirectory(directory);
            temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temporaryPath, content);
            File.Move(temporaryPath, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetBaseException().Message;
            AppLogService.Write("Queue", $"Không thể lưu snapshot hàng đợi '{Path.GetFileName(path)}'.", ex);
            return false;
        }
        finally
        {
            try
            {
                if (temporaryPath is not null && File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (Exception ex)
            {
                AppLogService.Write("Queue", "Không thể dọn file snapshot tạm.", ex);
            }
        }
    }
}

public sealed class PersistedConversionQueue
{
    public int SchemaVersion { get; set; }
    public DateTimeOffset SavedAtUtc { get; set; }
    public ConversionPreset? CurrentSettings { get; set; }
    public string OutputDirectory { get; set; } = string.Empty;
    public string OutputFilePattern { get; set; } = "{OriginalName}";
    public bool SaveInSourceFolder { get; set; }
    public bool PreserveFolderStructure { get; set; }
    public List<PersistedQueueItem> Items { get; set; } = [];
    public Dictionary<string, byte[]> CoverArtOverrides { get; set; } = [];
}

public sealed class PersistedQueueItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public string FileSizeFormatted { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public uint Year { get; set; }
    public uint Track { get; set; }
    public string Genre { get; set; } = string.Empty;
    public TimeSpan Duration { get; set; }
    public int SampleRate { get; set; }
    public int BitsPerSample { get; set; }
    public int Channels { get; set; }
    public int Bitrate { get; set; }
    public string AudioFormatDescription { get; set; } = string.Empty;
    public bool IsHiRes { get; set; }
    public ConversionStatus Status { get; set; }
    public string? OutputFilePath { get; set; }
    public string? ErrorMessage { get; set; }
    public string VerificationSummary { get; set; } = string.Empty;
    public TimeSpan? SegmentStart { get; set; }
    public TimeSpan? SegmentEnd { get; set; }
    public string? SuggestedOutputBaseName { get; set; }
    public bool IsOutputBaseNameFromPattern { get; set; }
    public string? SourceFilePath { get; set; }
    public string? ImportRootDirectory { get; set; }
    public long? WatchSourceLastWriteUtcTicks { get; set; }
    public string? CoverArtId { get; set; }
    public bool IsDirectDvdVideoInput { get; set; }
    public string? DiscSourcePath { get; set; }
    public int? DiscTitleIndex { get; set; }
    public int DvdVideoTitleNumber { get; set; }
    public int? DvdVideoChapterStart { get; set; }
    public int? DvdVideoChapterEnd { get; set; }
    public int? DiscChapterIndex { get; set; }
    public int? SelectedAudioStreamIndex { get; set; }
    public int? SelectedSubtitleStreamIndex { get; set; }
    public string? SelectedSubtitleFormat { get; set; }
    public ConversionPreset? PresetOverride { get; set; }
    public string? OutputDirectoryOverride { get; set; }
    public string? ExternalSubtitlePath { get; set; }
    public List<MediaChapterMarker> ChapterMarkers { get; set; } = new();
    public bool IsSuspectedFakeHiRes { get; set; }
    public string SpectralAnalysisSummary { get; set; } = string.Empty;
    public string? SpectrogramImagePath { get; set; }
    public MediaType MediaType { get; set; }
    public int VideoWidth { get; set; }
    public int VideoHeight { get; set; }
    public double VideoFps { get; set; }
    public string VideoCodec { get; set; } = string.Empty;

    public static PersistedQueueItem FromItem(AudioFileItem item) => new()
    {
        Id = item.Id,
        FilePath = item.FilePath,
        FileName = item.FileName,
        FileSizeBytes = item.FileSizeBytes,
        FileSizeFormatted = item.FileSizeFormatted,
        Title = item.Title,
        Artist = item.Artist,
        Album = item.Album,
        Year = item.Year,
        Track = item.Track,
        Genre = item.Genre,
        Duration = item.Duration,
        SampleRate = item.SampleRate,
        BitsPerSample = item.BitsPerSample,
        Channels = item.Channels,
        Bitrate = item.Bitrate,
        AudioFormatDescription = item.AudioFormatDescription,
        IsHiRes = item.IsHiRes,
        Status = item.Status == ConversionStatus.Converting ? ConversionStatus.Ready : item.Status,
        OutputFilePath = item.OutputFilePath,
        ErrorMessage = item.ErrorMessage,
        VerificationSummary = item.VerificationSummary,
        SegmentStart = item.SegmentStart,
        SegmentEnd = item.SegmentEnd,
        SuggestedOutputBaseName = item.SuggestedOutputBaseName,
        IsOutputBaseNameFromPattern = item.IsOutputBaseNameFromPattern,
        SourceFilePath = item.SourceFilePath,
        ImportRootDirectory = item.ImportRootDirectory,
        WatchSourceLastWriteUtcTicks = item.WatchSourceLastWriteUtcTicks,
        IsDirectDvdVideoInput = item.IsDirectDvdVideoInput,
        DiscSourcePath = item.DiscSourcePath,
        DiscTitleIndex = item.DiscTitleIndex,
        DvdVideoTitleNumber = item.DvdVideoTitleNumber,
        DvdVideoChapterStart = item.DvdVideoChapterStart,
        DvdVideoChapterEnd = item.DvdVideoChapterEnd,
        DiscChapterIndex = item.DiscChapterIndex,
        SelectedAudioStreamIndex = item.SelectedAudioStreamIndex,
        SelectedSubtitleStreamIndex = item.SelectedSubtitleStreamIndex,
        SelectedSubtitleFormat = item.SelectedSubtitleFormat,
        PresetOverride = item.PresetOverride?.Clone(),
        OutputDirectoryOverride = item.OutputDirectoryOverride,
        ExternalSubtitlePath = item.ExternalSubtitlePath,
        ChapterMarkers = item.ChapterMarkers.ToList(),
        IsSuspectedFakeHiRes = item.IsSuspectedFakeHiRes,
        SpectralAnalysisSummary = item.SpectralAnalysisSummary,
        SpectrogramImagePath = item.SpectrogramImagePath,
        MediaType = item.MediaType,
        VideoWidth = item.VideoWidth,
        VideoHeight = item.VideoHeight,
        VideoFps = item.VideoFps,
        VideoCodec = item.VideoCodec
    };

    public AudioFileItem ToAudioFileItem(byte[]? coverArtOverride = null)
    {
        var item = new AudioFileItem
        {
            Id = Id,
            FilePath = FilePath,
            FileName = FileName,
            FileSizeBytes = FileSizeBytes,
            FileSizeFormatted = FileSizeFormatted,
            Title = Title,
            Artist = Artist,
            Album = Album,
            Year = Year,
            Track = Track,
            Genre = Genre,
            Duration = Duration,
            SampleRate = SampleRate,
            BitsPerSample = BitsPerSample,
            Channels = Channels,
            Bitrate = Bitrate,
            AudioFormatDescription = AudioFormatDescription,
            IsHiRes = IsHiRes,
            Status = Status == ConversionStatus.Converting ? ConversionStatus.Ready : Status,
            Progress = 0,
            Speed = string.Empty,
            OutputFilePath = OutputFilePath,
            ErrorMessage = ErrorMessage,
            VerificationSummary = VerificationSummary,
            SegmentStart = SegmentStart,
            SegmentEnd = SegmentEnd,
            SuggestedOutputBaseName = SuggestedOutputBaseName,
            IsOutputBaseNameFromPattern = IsOutputBaseNameFromPattern,
            SourceFilePath = SourceFilePath,
            ImportRootDirectory = ImportRootDirectory,
            WatchSourceLastWriteUtcTicks = WatchSourceLastWriteUtcTicks,
            CoverArtOverrideBytes = coverArtOverride,
            HasCoverArt = coverArtOverride is { Length: > 0 },
            CoverArtThumbnail = FormatHelpers.BytesToBitmapImage(coverArtOverride, 200),
            IsDirectDvdVideoInput = IsDirectDvdVideoInput,
            DiscSourcePath = DiscSourcePath,
            DiscTitleIndex = DiscTitleIndex,
            DvdVideoTitleNumber = DvdVideoTitleNumber,
            DvdVideoChapterStart = DvdVideoChapterStart,
            DvdVideoChapterEnd = DvdVideoChapterEnd,
            DiscChapterIndex = DiscChapterIndex,
            SelectedAudioStreamIndex = SelectedAudioStreamIndex,
            SelectedSubtitleStreamIndex = SelectedSubtitleStreamIndex,
            SelectedSubtitleFormat = SelectedSubtitleFormat,
            PresetOverride = PresetOverride?.Clone(),
            OutputDirectoryOverride = OutputDirectoryOverride,
            ExternalSubtitlePath = ExternalSubtitlePath,
            ChapterMarkers = ChapterMarkers.ToList(),
            IsSuspectedFakeHiRes = IsSuspectedFakeHiRes,
            SpectralAnalysisSummary = SpectralAnalysisSummary,
            SpectrogramImagePath = SpectrogramImagePath,
            MediaType = MediaType,
            VideoWidth = VideoWidth,
            VideoHeight = VideoHeight,
            VideoFps = VideoFps,
            VideoCodec = VideoCodec
        };

        // Older snapshots stored the whole DVD title's duration for direct chapter jobs.
        if (item.IsDirectDvdVideoInput && item.DvdVideoChapterStart.HasValue &&
            item.ChapterMarkers is [var chapter] && chapter.End > chapter.Start)
            item.Duration = chapter.End - chapter.Start;

        item.DurationFormatted = FormatHelpers.FormatDuration(item.Duration);
        return item;
    }
}
