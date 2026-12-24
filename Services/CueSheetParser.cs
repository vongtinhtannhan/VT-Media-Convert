using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace VTMediaConvert.Services;

public class CueTrackInfo
{
    public int TrackNumber { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Performer { get; set; } = string.Empty;
    public TimeSpan StartTime { get; set; }
    public TimeSpan? EndTime { get; set; }
    public string AudioFilePath { get; set; } = string.Empty;

    /// <summary>Absolute byte offset of the track inside a disc image (set for NRG tracks).</summary>
    public long? ImageByteOffset { get; set; }

    /// <summary>Byte length of the track inside a disc image, including any subchannel bytes.</summary>
    public long? ImageByteLength { get; set; }

    /// <summary>Physical sector size inside the image: 2352 (raw audio) or 2448 (audio + subchannel).</summary>
    public int ImageSectorSize { get; set; } = 2352;
}

public class CueSheet
{
    public string CueFilePath { get; set; } = string.Empty;
    public string AlbumTitle { get; set; } = string.Empty;
    public string AlbumPerformer { get; set; } = string.Empty;
    public string ReferencedAudioFile { get; set; } = string.Empty;
    public List<CueTrackInfo> Tracks { get; set; } = new();
}

public static class CueSheetParser
{
    private static readonly Regex FileRegex = new(@"^\s*FILE\s+(?:""(?<name>[^""]+)""|'(?<name>[^']+)'|(?<name>.+?))(?:\s+\w+)?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TrackRegex = new(@"^\s*TRACK\s+(\d+)\s+AUDIO", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TitleRegex = new(@"^\s*TITLE\s+[""']?(.+?)[""']?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PerformerRegex = new(@"^\s*PERFORMER\s+[""']?(.+?)[""']?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex IndexRegex = new(@"^\s*INDEX\s+01\s+(\d{2,3}):(\d{2}):(\d{2})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Tried in this order after the PC's own code page: Western, Vietnamese, Japanese, Chinese, Korean, Cyrillic.
    private static readonly int[] LegacyCodePages = [0, 1252, 1258, 932, 936, 950, 949, 1251];

    /// <summary>
    /// CUE sheets carry no encoding. Unicode is recognised by itself; for older sheets the first code page that
    /// yields the names of audio files that really exist wins, otherwise the PC's own code page is used.
    /// </summary>
    private static string ReadText(string cueFilePath, string cueDir)
    {
        byte[] bytes = File.ReadAllBytes(cueFilePath);
        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException) { }

        var texts = LegacyCodePages.Select(CodePagesEncodingProvider.Instance.GetEncoding).OfType<Encoding>()
            .Select(encoding => encoding.GetString(bytes)).ToList();
        return texts.FirstOrDefault(text => ReferencesExistingFiles(text, cueDir)) ?? texts.FirstOrDefault() ?? Encoding.Latin1.GetString(bytes);
    }

    private static bool ReferencesExistingFiles(string text, string cueDir)
    {
        var names = text.Split('\n').Select(line => FileRegex.Match(line)).Where(match => match.Success)
            .Select(match => match.Groups["name"].Value).ToList();
        return names.Count > 0 && names.All(name => File.Exists(Path.Combine(cueDir, name)));
    }

    public static CueSheet? Parse(string cueFilePath)
    {
        if (!File.Exists(cueFilePath)) return null;

        try
        {
            var cue = new CueSheet { CueFilePath = cueFilePath };
            var cueDir = Path.GetDirectoryName(cueFilePath) ?? string.Empty;
            var lines = ReadText(cueFilePath, cueDir).Split('\n');

            CueTrackInfo? currentTrack = null;
            string currentAudioFile = string.Empty;

            foreach (var line in lines)
            {
                var fileMatch = FileRegex.Match(line);
                if (fileMatch.Success)
                {
                    string refName = fileMatch.Groups["name"].Value;
                    string candidate = Path.Combine(cueDir, refName);
                    if (File.Exists(candidate))
                    {
                        currentAudioFile = candidate;
                    }
                    else
                    {
                        // Check if file with same base name but .flac / .wav exists
                        var found = Directory.GetFiles(cueDir)
                            .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(Path.GetFileNameWithoutExtension(refName), StringComparison.OrdinalIgnoreCase) &&
                                                !f.EndsWith(".cue", StringComparison.OrdinalIgnoreCase));
                        currentAudioFile = found ?? candidate;
                    }
                    cue.ReferencedAudioFile = currentAudioFile;
                    continue;
                }

                var trackMatch = TrackRegex.Match(line);
                if (trackMatch.Success)
                {
                    currentTrack = new CueTrackInfo
                    {
                        TrackNumber = int.Parse(trackMatch.Groups[1].Value),
                        AudioFilePath = currentAudioFile,
                        Performer = cue.AlbumPerformer
                    };
                    cue.Tracks.Add(currentTrack);
                    continue;
                }

                var titleMatch = TitleRegex.Match(line);
                if (titleMatch.Success)
                {
                    string title = titleMatch.Groups[1].Value.Trim();
                    if (currentTrack != null)
                        currentTrack.Title = title;
                    else
                        cue.AlbumTitle = title;
                    continue;
                }

                var performerMatch = PerformerRegex.Match(line);
                if (performerMatch.Success)
                {
                    string perf = performerMatch.Groups[1].Value.Trim();
                    if (currentTrack != null)
                        currentTrack.Performer = perf;
                    else
                        cue.AlbumPerformer = perf;
                    continue;
                }

                var indexMatch = IndexRegex.Match(line);
                if (indexMatch.Success && currentTrack != null)
                {
                    int m = int.Parse(indexMatch.Groups[1].Value);
                    int s = int.Parse(indexMatch.Groups[2].Value);
                    int frames = int.Parse(indexMatch.Groups[3].Value); // 75 frames per second
                    currentTrack.StartTime = TimeSpan.FromMinutes(m) + TimeSpan.FromSeconds(s) + TimeSpan.FromMilliseconds(frames * 1000.0 / 75.0);
                }
            }

            // Calculate EndTimes for tracks
            for (int i = 0; i < cue.Tracks.Count - 1; i++)
            {
                var current = cue.Tracks[i];
                var next = cue.Tracks[i + 1];
                if (string.Equals(current.AudioFilePath, next.AudioFilePath, StringComparison.OrdinalIgnoreCase) &&
                    next.StartTime > current.StartTime)
                {
                    current.EndTime = next.StartTime;
                }
            }

            return cue;
        }
        catch
        {
            return null;
        }
    }
}
