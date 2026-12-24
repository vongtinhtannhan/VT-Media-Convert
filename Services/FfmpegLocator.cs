using System.IO;

namespace VTMediaConvert.Services;

/// <summary>
/// Single source of truth for locating ffmpeg/ffprobe executables.
/// Replaces 5+ duplicated ResolveFfmpegPath() copies across services.
/// </summary>
public static class FfmpegLocator
{
    private static string? _cachedFfmpeg;
    private static string? _cachedFfprobe;
    private static readonly object _gate = new();

    /// <summary>Resolve ffmpeg path. Returns "ffmpeg" (PATH fallback) when no file found.</summary>
    public static string ResolveFfmpegPath()
    {
        lock (_gate)
        {
            if (_cachedFfmpeg != null) return _cachedFfmpeg;

            string appDir = AppDomain.CurrentDomain.BaseDirectory;
            string local = Path.Combine(appDir, "tools", "ffmpeg.exe");
            if (File.Exists(local)) return _cachedFfmpeg = local;

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (var p in pathEnv.Split(Path.PathSeparator))
                {
                    try
                    {
                        string candidate = Path.Combine(p.Trim(), "ffmpeg.exe");
                        if (File.Exists(candidate)) return _cachedFfmpeg = candidate;
                    }
                    catch { }
                }
            }

            string winget = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Microsoft\WinGet\Links\ffmpeg.exe");
            if (File.Exists(winget)) return _cachedFfmpeg = winget;

            string choco = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"chocolatey\bin\ffmpeg.exe");
            if (File.Exists(choco)) return _cachedFfmpeg = choco;

            return _cachedFfmpeg = "ffmpeg";
        }
    }

    /// <summary>Where <see cref="FfprobeInstaller"/> puts the downloaded ffprobe; the app folder may be read-only.</summary>
    internal static string DownloadedFfprobePath => Path.Combine(AppPaths.LocalDirectory, "tools", "ffprobe.exe");

    /// <summary>Resolve ffprobe path (sibling of ffmpeg, or PATH). Returns null when unavailable.</summary>
    public static string? ResolveFfprobePath()
    {
        lock (_gate)
        {
            if (_cachedFfprobe != null) return _cachedFfprobe == string.Empty ? null : _cachedFfprobe;

            // 1. Sibling of resolved ffmpeg
            string ffmpeg = ResolveFfmpegPath();
            if (File.Exists(ffmpeg))
            {
                string? dir = Path.GetDirectoryName(ffmpeg);
                if (dir != null)
                {
                    string sibling = Path.Combine(dir, "ffprobe.exe");
                    if (File.Exists(sibling)) return _cachedFfprobe = sibling;
                }
            }

            // 2. tools/ffprobe.exe bundled
            string bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools", "ffprobe.exe");
            if (File.Exists(bundled)) return _cachedFfprobe = bundled;

            // 3. Downloaded on demand
            if (File.Exists(DownloadedFfprobePath)) return _cachedFfprobe = DownloadedFfprobePath;

            // 4. PATH lookup
            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathEnv))
            {
                foreach (var p in pathEnv.Split(Path.PathSeparator))
                {
                    try
                    {
                        string candidate = Path.Combine(p.Trim(), "ffprobe.exe");
                        if (File.Exists(candidate)) return _cachedFfprobe = candidate;
                    }
                    catch { }
                }
            }

            _cachedFfprobe = string.Empty;
            return null;
        }
    }

    /// <summary>
    /// True when the path can be executed: either an existing file,
    /// or a PATH fallback name ("ffmpeg"/"ffprobe").
    /// Fixes WaveformService bug where File.Exists("ffmpeg") == false blocked PATH usage.
    /// </summary>
    public static bool IsExecutableAvailable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (File.Exists(path)) return true;
        return path is "ffmpeg" or "ffprobe";
    }

    public static bool IsFfmpegAvailable() => IsExecutableAvailable(ResolveFfmpegPath());

    /// <summary>Notify locator that tools/ffmpeg.exe was (re)installed — clears cache.</summary>
    public static void Invalidate()
    {
        lock (_gate)
        {
            _cachedFfmpeg = null;
            _cachedFfprobe = null;
        }
    }
}
