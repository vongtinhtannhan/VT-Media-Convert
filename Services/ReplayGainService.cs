using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public class ReplayGainResult
{
    public double IntegratedLoudnessLufs { get; set; }
    public double LoudnessRangeLu { get; set; }
    public double TruePeakDbfs { get; set; }
    public double TrackGainDb { get; set; }
    public double TrackPeakRatio { get; set; }
    public string FormattedSummary => $"Độ to: {IntegratedLoudnessLufs:0.0} LUFS | Gain cần bù: {TrackGainDb:+0.0;-0.0;0.0} dB | True Peak: {TruePeakDbfs:0.0} dBFS";
}

/// <summary>Loudness of an album played as one piece, plus the result of each of its tracks.</summary>
public sealed record AlbumReplayGainResult(double AlbumGainDb, double AlbumPeakRatio,
    IReadOnlyDictionary<string, ReplayGainResult> Tracks);

public class ReplayGainService
{
    private readonly string _ffmpegPath;
    private static readonly Regex ILufsRegex = new(@"Integrated loudness:\s*I:\s*(-?[\d\.]+)\s*LUFS", RegexOptions.Compiled);
    private static readonly Regex LraRegex = new(@"Loudness range:\s*LRA:\s*([\d\.]+)\s*LU", RegexOptions.Compiled);
    private static readonly Regex TruePeakRegex = new(@"True peak:\s*Peak:\s*(-?[\d\.]+)\s*dBFS", RegexOptions.Compiled);

    public ReplayGainService()
    {
        _ffmpegPath = FfmpegLocator.ResolveFfmpegPath();
    }

    public async Task<ReplayGainResult?> ScanAudioAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!FfmpegLocator.IsExecutableAvailable(_ffmpegPath) || !File.Exists(filePath))
            return null;

        string? output = await RunFfmpegAsync(
            ["-hide_banner", "-nostats", "-i", filePath, "-filter_complex", "ebur128=peak=true:framelog=verbose", "-f", "null", "-"],
            cancellationToken);
        if (output is null || ILufsRegex.Match(output) is not { Success: true } iMatch)
            return null;

        var lraMatch = LraRegex.Match(output);
        var tpMatch = TruePeakRegex.Match(output);
        double iLufs = double.Parse(iMatch.Groups[1].Value, CultureInfo.InvariantCulture);
        double lra = lraMatch.Success ? double.Parse(lraMatch.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        double tp = tpMatch.Success ? double.Parse(tpMatch.Groups[1].Value, CultureInfo.InvariantCulture) : 0;

        return new ReplayGainResult
        {
            IntegratedLoudnessLufs = iLufs,
            LoudnessRangeLu = lra,
            TruePeakDbfs = tp,
            // ReplayGain 2.0 reference level: -18.0 LUFS
            TrackGainDb = -18.0 - iLufs,
            TrackPeakRatio = Math.Pow(10, tp / 20.0)
        };
    }

    /// <returns>Null when any track cannot be measured.</returns>
    public async Task<AlbumReplayGainResult?> ScanAlbumAsync(IReadOnlyList<string> files,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (files.Count == 0) return null;

        var tracks = new Dictionary<string, ReplayGainResult>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < files.Count; i++)
        {
            var track = await ScanAudioAsync(files[i], cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (track is null) return null;
            tracks[files[i]] = track;
            progress?.Report((i + 1d) / (files.Count + 1));
        }

        // Album loudness is gated over the whole album, so it is measured on the joined audio,
        // not averaged from the track values.
        var arguments = new List<string> { "-hide_banner", "-nostats" };
        foreach (string file in files)
        {
            arguments.Add("-i");
            arguments.Add(file);
        }
        var filter = new System.Text.StringBuilder();
        for (int i = 0; i < files.Count; i++)
            filter.Append($"[{i}:a:0]aformat=sample_rates=48000:channel_layouts=stereo[a{i}];");
        for (int i = 0; i < files.Count; i++)
            filter.Append($"[a{i}]");
        filter.Append($"concat=n={files.Count}:v=0:a=1,ebur128=framelog=verbose");
        arguments.AddRange(["-filter_complex", filter.ToString(), "-f", "null", "-"]);

        string? output = await RunFfmpegAsync(arguments, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (output is null || ILufsRegex.Match(output) is not { Success: true } match) return null;

        double loudness = double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        progress?.Report(1);
        return new AlbumReplayGainResult(-18.0 - loudness, tracks.Values.Max(t => t.TrackPeakRatio), tracks);
    }

    private async Task<string?> RunFfmpegAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _ffmpegPath,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in arguments)
                startInfo.ArgumentList.Add(argument);

            using var proc = Process.Start(startInfo);
            if (proc == null) return null;

            using var registration = cancellationToken.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });
            Task<string> outputTask = proc.StandardError.ReadToEndAsync(cancellationToken);
            await proc.WaitForExitAsync(cancellationToken);
            string output = await outputTask;
            return proc.ExitCode == 0 ? output : null;
        }
        catch (OperationCanceledException) { return null; }
        catch { return null; } // also covers a command line too long for Windows
    }

    public bool ApplyTagsToFile(string filePath, ReplayGainResult result, AlbumReplayGainResult? album = null)
    {
        try
        {
            using var file = TagLib.File.Create(filePath);
            if (file == null) return false;

            var values = new List<(string Name, string Value)>
            {
                ("REPLAYGAIN_TRACK_GAIN", FormatGain(result.TrackGainDb)),
                ("REPLAYGAIN_TRACK_PEAK", FormatPeak(result.TrackPeakRatio))
            };
            if (album is not null)
            {
                values.Add(("REPLAYGAIN_ALBUM_GAIN", FormatGain(album.AlbumGainDb)));
                values.Add(("REPLAYGAIN_ALBUM_PEAK", FormatPeak(album.AlbumPeakRatio)));
            }
            bool wroteAny = false;

            // MP3 / ID3v2
            if (file.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag id3Tag)
            {
                foreach (var (name, value) in values)
                    TagLib.Id3v2.UserTextInformationFrame.Get(id3Tag, name, true).Text = new[] { value };
                wroteAny = true;
            }

            // FLAC / Vorbis / Opus (Xiph comments) — the core Hi-Res audience.
            if (file.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment xiph)
            {
                foreach (var (name, value) in values)
                    xiph.SetField(name, value);
                wroteAny = true;
            }

            // MP4/M4A (ALAC/AAC)
            if (file.GetTag(TagLib.TagTypes.Apple) is TagLib.Mpeg4.AppleTag apple)
            {
                foreach (var (name, value) in values)
                    apple.SetDashBox("com.apple.iTunes", name, value);
                wroteAny = true;
            }

            if (!wroteAny) return false;
            file.Save();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatGain(double db) => db.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + " dB";

    private static string FormatPeak(double ratio) => ratio.ToString("0.000000", CultureInfo.InvariantCulture);
}
