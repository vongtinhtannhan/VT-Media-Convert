using System.Text;

namespace VTMediaConvert.Services.AudioCd;

public sealed class CdTextInfo
{
    public string AlbumTitle { get; set; } = string.Empty;
    public string AlbumPerformer { get; set; } = string.Empty;
    public Dictionary<int, string> TrackTitles { get; } = new();
    public Dictionary<int, string> TrackPerformers { get; } = new();
    public bool IsEmpty => AlbumTitle.Length == 0 && AlbumPerformer.Length == 0 && TrackTitles.Count == 0;
}

/// <summary>
/// Parses CD-Text packs (18 bytes: type, track, sequence, block/char-position, 12 text bytes, CRC).
/// Only block 0 (the first language) and the Latin-1 title/performer packs are used.
/// </summary>
public static class CdTextParser
{
    private const int PackSize = 18;
    private const byte PackTitle = 0x80;
    private const byte PackPerformer = 0x81;

    public static CdTextInfo Parse(ReadOnlySpan<byte> packs)
    {
        var info = new CdTextInfo();
        var titles = new Dictionary<int, string>();
        var performers = new Dictionary<int, string>();
        var builders = new Dictionary<byte, (int Track, StringBuilder Text)>();
        Encoding latin1 = Encoding.Latin1;

        for (int pos = 0; pos + PackSize <= packs.Length; pos += PackSize)
        {
            byte type = packs[pos];
            if (type is not (PackTitle or PackPerformer)) continue;
            int block = (packs[pos + 3] >> 4) & 0x07;
            bool doubleByte = (packs[pos + 3] & 0x80) != 0;
            if (block != 0 || doubleByte) continue;

            var target = type == PackTitle ? titles : performers;
            int track = packs[pos + 1] & 0x7F;
            if (!builders.TryGetValue(type, out var state) || state.Track != track && state.Text.Length == 0)
                state = (track, new StringBuilder());

            foreach (byte b in packs.Slice(pos + 4, 12))
            {
                if (b == 0)
                {
                    string text = state.Text.ToString();
                    // A single TAB means "same as the previous track".
                    if (text == "\t" && target.TryGetValue(state.Track - 1, out string? previous)) text = previous;
                    if (!target.ContainsKey(state.Track)) target[state.Track] = text.Trim();
                    state = (state.Track + 1, new StringBuilder());
                }
                else
                {
                    state.Text.Append(latin1.GetString([b]));
                }
            }
            builders[type] = state;
        }

        info.AlbumTitle = titles.GetValueOrDefault(0, string.Empty);
        info.AlbumPerformer = performers.GetValueOrDefault(0, string.Empty);
        foreach (var (track, title) in titles.Where(t => t.Key > 0 && t.Value.Length > 0)) info.TrackTitles[track] = title;
        foreach (var (track, performer) in performers.Where(t => t.Key > 0 && t.Value.Length > 0)) info.TrackPerformers[track] = performer;
        return info;
    }
}
