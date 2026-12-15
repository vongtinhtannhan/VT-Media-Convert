using System.Security.Cryptography;
using System.Text;

namespace VTMediaConvert.Services.AudioCd;

/// <summary>One TOC entry. LBA 0 = 00:02:00 MSF (the first 150 sectors are the lead-in pregap).</summary>
public sealed record CdTocTrack(int Number, long StartLba, bool IsAudio);

/// <summary>
/// Table of contents of a CD, plus the disc identifiers used by online databases
/// (MusicBrainz DiscID, AccurateRip and FreeDB/CDDB).
/// </summary>
public sealed class CdToc
{
    public const int SectorBytes = 2352;
    public const int SamplesPerSector = 588;
    public const int PregapSectors = 150;
    /// <summary>Gap between the audio session and the data session of an Enhanced CD (CD-Extra).</summary>
    public const int SessionGapSectors = 11_400;

    public CdToc(IReadOnlyList<CdTocTrack> tracks, long leadOutLba)
    {
        if (tracks.Count == 0) throw new ArgumentException("TOC không có track nào.", nameof(tracks));
        Tracks = tracks.OrderBy(t => t.Number).ToList();
        LeadOutLba = leadOutLba;
    }

    public IReadOnlyList<CdTocTrack> Tracks { get; }
    public long LeadOutLba { get; }
    public IReadOnlyList<CdTocTrack> AudioTracks => Tracks.Where(t => t.IsAudio).ToList();

    /// <summary>
    /// End of the audio session. For an Enhanced CD (audio tracks followed by a data track)
    /// the audio ends 11400 sectors before the data track starts.
    /// </summary>
    public long AudioLeadOutLba
    {
        get
        {
            var lastAudio = AudioTracks.LastOrDefault();
            var dataAfter = lastAudio is null ? null : Tracks.FirstOrDefault(t => !t.IsAudio && t.Number > lastAudio.Number);
            return dataAfter is null ? LeadOutLba : dataAfter.StartLba - SessionGapSectors;
        }
    }

    /// <summary>Sector after the last sector that belongs to <paramref name="track"/>.</summary>
    public long GetTrackEndLba(CdTocTrack track)
    {
        var next = Tracks.FirstOrDefault(t => t.Number > track.Number);
        if (next is null) return LeadOutLba;
        return track.IsAudio && !next.IsAudio ? next.StartLba - SessionGapSectors : next.StartLba;
    }

    public long GetTrackLengthSectors(CdTocTrack track) => Math.Max(0, GetTrackEndLba(track) - track.StartLba);

    /// <summary>MusicBrainz DiscID (SHA-1 over the audio TOC, MusicBrainz base64 alphabet).</summary>
    public string MusicBrainzDiscId
    {
        get
        {
            var audio = AudioTracks;
            var text = new StringBuilder();
            text.Append(audio[0].Number.ToString("X2"));
            text.Append(audio[^1].Number.ToString("X2"));
            var offsets = new long[100];
            offsets[0] = AudioLeadOutLba + PregapSectors;
            foreach (var track in audio)
                offsets[track.Number] = track.StartLba + PregapSectors;
            foreach (long offset in offsets)
                text.Append(offset.ToString("X8"));
            byte[] hash = SHA1.HashData(Encoding.ASCII.GetBytes(text.ToString()));
            return Convert.ToBase64String(hash).Replace('+', '.').Replace('/', '_').Replace('=', '-');
        }
    }

    /// <summary>FreeDB/CDDB disc id, also part of the AccurateRip URL.</summary>
    public uint CddbDiscId
    {
        get
        {
            static int DigitSum(long value) { int sum = 0; for (; value > 0; value /= 10) sum += (int)(value % 10); return sum; }
            int n = Tracks.Sum(t => DigitSum((t.StartLba + PregapSectors) / 75));
            long seconds = (LeadOutLba + PregapSectors) / 75 - (Tracks[0].StartLba + PregapSectors) / 75;
            return (uint)((n % 0xFF) << 24) | (uint)(seconds << 8) | (uint)Tracks.Count;
        }
    }

    public (uint Id1, uint Id2) AccurateRipIds
    {
        get
        {
            // Same as whipper/EAC: only audio tracks are summed, but the lead-out is the real
            // disc lead-out (a trailing data track of an Enhanced CD still moves it).
            uint id1 = 0, id2 = 0;
            var audio = AudioTracks;
            foreach (var track in audio)
            {
                id1 += (uint)track.StartLba;
                id2 += (uint)(Math.Max(track.StartLba, 1) * track.Number);
            }
            id1 += (uint)LeadOutLba;
            id2 += (uint)(LeadOutLba * (audio.Count + 1));
            return (id1, id2);
        }
    }

    public string AccurateRipUrl
    {
        get
        {
            var (id1, id2) = AccurateRipIds;
            return $"http://www.accuraterip.com/accuraterip/{id1 & 0xF:x}/{(id1 >> 4) & 0xF:x}/{(id1 >> 8) & 0xF:x}/" +
                   $"dBAR-{AudioTracks.Count:000}-{id1:x8}-{id2:x8}-{CddbDiscId:x8}.bin";
        }
    }
}
