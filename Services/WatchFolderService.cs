using System.IO;
using System.IO.Enumeration;

namespace VTMediaConvert.Services;

public class WatchFolderService : IDisposable
{
    internal readonly record struct WatchedFileFingerprint(string Path, long Length, long LastWriteUtcTicks);

    internal sealed class ProcessingCache
    {
        private readonly TimeSpan _ttl;
        private readonly int _capacity;
        private readonly Dictionary<WatchedFileFingerprint, DateTimeOffset> _entries = new();

        internal ProcessingCache(TimeSpan ttl, int capacity)
        {
            if (ttl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(ttl));
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            _ttl = ttl;
            _capacity = capacity;
        }

        internal int Count => _entries.Count;

        internal bool TryMarkForProcessing(WatchedFileFingerprint fingerprint, DateTimeOffset now)
        {
            if (Contains(fingerprint, now))
                return false;

            MarkProcessed(fingerprint, now);
            return true;
        }

        internal bool Contains(WatchedFileFingerprint fingerprint, DateTimeOffset now)
        {
            Prune(now);
            return _entries.ContainsKey(fingerprint);
        }

        internal void MarkProcessed(WatchedFileFingerprint fingerprint, DateTimeOffset now)
        {
            Prune(now);
            if (_entries.ContainsKey(fingerprint)) return;

            if (_entries.Count >= _capacity)
            {
                var oldest = _entries.MinBy(entry => entry.Value);
                if (oldest.Key != default)
                    _entries.Remove(oldest.Key);
            }

            _entries[fingerprint] = now;
        }

        private void Prune(DateTimeOffset now)
        {
            foreach (var entry in _entries.Where(entry => entry.Value + _ttl <= now).ToArray())
                _entries.Remove(entry.Key);
        }
    }

    /// <summary>Every audio/video type the importer accepts; disc images are left for manual import.</summary>
    private static bool IsWatchedExtension(string extension) =>
        AudioMetadataService.IsAudioExtension(extension) || AudioMetadataService.IsVideoExtension(extension);

    private sealed class WatchSession(string directory, bool includeSubdirectories, IReadOnlyList<string> exclusions)
    {
        public readonly CancellationTokenSource Stop = new();
        public readonly FileSystemWatcher Watcher = new(directory) { IncludeSubdirectories = includeSubdirectories };
        public readonly string Root = directory;
        public readonly bool IncludeSubdirectories = includeSubdirectories;
        public readonly HashSet<string> PendingFiles = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<WatchedFileFingerprint> InFlight = [];
        public readonly IReadOnlyList<string> Exclusions = exclusions;
        public int IsRescanning;
    }

    private WatchSession? _session;
    private readonly ProcessingCache _processingCache = new(TimeSpan.FromMinutes(30), 4096);
    private readonly object _lock = new();

    public event Func<string, CancellationToken, Task>? FileDetectedAsync;
    public event Action<string>? WatcherError;
    public bool IsWatching => _session is not null;
    public string? MonitoredDirectory => _session?.Root;
    public bool IncludeSubdirectories => _session?.IncludeSubdirectories == true;
    public IReadOnlyList<string> ExcludedPatterns => _session?.Exclusions ?? [];

    public void Start(string folderPath)
        => Start(folderPath, includeSubdirectories: false, excludedPatterns: null);

    public void Start(string folderPath, bool includeSubdirectories, IEnumerable<string>? excludedPatterns)
    {
        Stop();

        if (!Directory.Exists(folderPath))
            Directory.CreateDirectory(folderPath);

        var exclusions = (excludedPatterns ?? Array.Empty<string>())
            .Select(pattern => pattern.Trim().Replace('/', '\\'))
            .Where(pattern => pattern.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var session = new WatchSession(Path.GetFullPath(folderPath), includeSubdirectories, exclusions);
        CancellationToken token = session.Stop.Token;
        session.Watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
        session.Watcher.Created += (_, e) => OnFileChanged(e, session, token);
        session.Watcher.Changed += (_, e) => OnFileChanged(e, session, token);
        session.Watcher.Renamed += (_, e) => OnFileChanged(e, session, token);
        session.Watcher.Error += (_, e) => OnWatcherError(e, session, token);
        _session = session;
        try { session.Watcher.EnableRaisingEvents = true; }
        catch { Stop(); throw; }
    }

    public void Stop()
    {
        var session = Interlocked.Exchange(ref _session, null);
        if (session is null) return;

        session.Stop.Cancel();
        session.Watcher.Dispose();
        session.Stop.Dispose();
    }

    private void OnFileChanged(FileSystemEventArgs e, WatchSession session, CancellationToken token)
    {
        string filePath = e.FullPath;
        if (token.IsCancellationRequested || string.IsNullOrWhiteSpace(filePath)) return;

        if (!IsWatchedExtension(Path.GetExtension(filePath))) return;
        if (IsExcluded(filePath, session)) return;

        try
        {
            filePath = Path.GetFullPath(filePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            AppLogService.Write("WatchFolder", $"Bỏ qua đường dẫn file không hợp lệ: '{e.FullPath}'.", ex);
            return;
        }

        // Chờ file ghi xong (không còn bị khóa bởi tiến trình tải hoặc sao chép). Đồng thời giữ
        // mọi sự kiện duplicate cho cùng file path/size/write-time trong trạng thái "in flight".
        _ = ProcessWatchedFileAsync(filePath, session, token);
    }

    private async Task ProcessWatchedFileAsync(string filePath, WatchSession session, CancellationToken token)
    {
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if (attempt > 0)
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt), token);

                lock (_lock)
                {
                    if (!session.PendingFiles.Add(filePath))
                        return;
                }

                bool ready;
                try
                {
                    ready = await WaitForFileUnlockedAsync(filePath, TimeSpan.FromSeconds(20), token);
                }
                finally
                {
                    lock (_lock) session.PendingFiles.Remove(filePath);
                }
                if (!ready) continue;

                try
                {
                    var info = new FileInfo(filePath);
                    var fingerprint = new WatchedFileFingerprint(filePath, info.Length, info.LastWriteTimeUtc.Ticks);
                    lock (_lock)
                    {
                        if (_processingCache.Contains(fingerprint, DateTimeOffset.UtcNow) || !session.InFlight.Add(fingerprint))
                            return;
                    }

                    try
                    {
                        token.ThrowIfCancellationRequested();
                        if (FileDetectedAsync is not { } handler) return;
                        await handler(filePath, token);
                        token.ThrowIfCancellationRequested();
                        lock (_lock) _processingCache.MarkProcessed(fingerprint, DateTimeOffset.UtcNow);
                        return;
                    }
                    finally
                    {
                        lock (_lock) session.InFlight.Remove(fingerprint);
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    AppLogService.Write("WatchFolder", $"Lần nhập {attempt + 1}/3 thất bại cho '{filePath}'.", ex);
                    if (attempt == 2)
                        WatcherError?.Invoke($"Không thể nhập '{Path.GetFileName(filePath)}': {ex.GetBaseException().Message}");
                }
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
    }

    private void OnWatcherError(ErrorEventArgs e, WatchSession session, CancellationToken token)
    {
        if (token.IsCancellationRequested || Interlocked.Exchange(ref session.IsRescanning, 1) != 0) return;
        WatcherError?.Invoke($"Bộ theo dõi thư mục gặp lỗi: {e.GetException().Message}. Đang quét lại thư mục.");

        _ = Task.Run(async () =>
        {
            try
            {
                string root = session.Root;
                if (!Directory.Exists(root)) return;
                var pendingDirectories = new Stack<string>();
                pendingDirectories.Push(root);
                while (pendingDirectories.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    string directory = pendingDirectories.Pop();
                    string[] files;
                    try { files = Directory.GetFiles(directory); }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or DirectoryNotFoundException)
                    {
                        AppLogService.Write("WatchFolder", $"Bỏ qua thư mục không đọc được khi quét phục hồi: '{directory}'.", ex);
                        continue;
                    }

                    foreach (string path in files)
                    {
                        if (IsWatchedExtension(Path.GetExtension(path)) && !IsExcluded(path, session))
                        {
                            token.ThrowIfCancellationRequested();
                            await ProcessWatchedFileAsync(path, session, token);
                        }
                    }

                    if (!session.IncludeSubdirectories) continue;
                    try
                    {
                        foreach (string subdirectory in Directory.GetDirectories(directory))
                        {
                            try
                            {
                                if ((File.GetAttributes(subdirectory) & FileAttributes.ReparsePoint) == 0)
                                    pendingDirectories.Push(subdirectory);
                            }
                            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or DirectoryNotFoundException)
                            {
                                AppLogService.Write("WatchFolder", $"Bỏ qua thư mục con không thể truy cập: '{subdirectory}'.", ex);
                            }
                        }
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or DirectoryNotFoundException)
                    {
                        AppLogService.Write("WatchFolder", $"Không thể liệt kê thư mục con của '{directory}'; tiếp tục các nhánh khác.", ex);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                AppLogService.Write("WatchFolder", "Quét phục hồi thư mục theo dõi thất bại.", ex);
                WatcherError?.Invoke($"Không thể quét lại thư mục: {ex.GetBaseException().Message}");
            }
            finally
            {
                Volatile.Write(ref session.IsRescanning, 0);
            }
        });
    }

    private static bool IsExcluded(string path, WatchSession session)
    {
        string relativePath;
        try { relativePath = Path.GetRelativePath(session.Root, path).Replace('/', '\\'); }
        catch { relativePath = Path.GetFileName(path); }

        foreach (string pattern in session.Exclusions)
        {
            if (FileSystemName.MatchesSimpleExpression(pattern, Path.GetFileName(path), ignoreCase: true) ||
                FileSystemName.MatchesSimpleExpression(pattern, relativePath, ignoreCase: true))
                return true;
        }
        return false;
    }

    private static async Task<bool> WaitForFileUnlockedAsync(string filePath, TimeSpan timeout, CancellationToken token)
    {
        var start = DateTime.UtcNow;
        while (DateTime.UtcNow - start < timeout)
        {
            try
            {
                using var stream = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.None);
                if (stream.Length > 0)
                    return true;
            }
            catch (IOException)
            {
                // File đang bị ghi hoặc bị khóa
            }
            catch (Exception)
            {
                return false;
            }

            await Task.Delay(800, token);
        }
        return false;
    }

    public void Dispose()
    {
        Stop();
    }
}
