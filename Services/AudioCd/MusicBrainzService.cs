using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace VTMediaConvert.Services.AudioCd;

public sealed class DiscMetadataTrack
{
    public int Number { get; init; }
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
}

public sealed class DiscMetadata
{
    public string Source { get; init; } = string.Empty;
    public string ReleaseId { get; init; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public string AlbumArtist { get; set; } = string.Empty;
    public int Year { get; set; }
    public int DiscNumber { get; set; } = 1;
    public int DiscCount { get; set; } = 1;
    public List<DiscMetadataTrack> Tracks { get; } = new();
    public byte[]? CoverArt { get; set; }

    public DiscMetadataTrack? Track(int number) => Tracks.FirstOrDefault(t => t.Number == number);

    public static DiscMetadata FromCdText(CdTextInfo text)
    {
        var metadata = new DiscMetadata { Source = "CD-Text", Album = text.AlbumTitle, AlbumArtist = text.AlbumPerformer };
        foreach (int number in text.TrackTitles.Keys.Union(text.TrackPerformers.Keys).Order())
            metadata.Tracks.Add(new DiscMetadataTrack
            {
                Number = number,
                Title = text.TrackTitles.GetValueOrDefault(number, string.Empty),
                Artist = text.TrackPerformers.GetValueOrDefault(number, text.AlbumPerformer)
            });
        return metadata;
    }
}

/// <summary>
/// Looks up a CD by MusicBrainz DiscID and downloads the front cover from the Cover Art Archive.
/// MusicBrainz asks clients to identify themselves and to send at most one request per second.
/// </summary>
public sealed class MusicBrainzService
{
    private static readonly SemaphoreSlim RateGate = new(1, 1);
    private static DateTime _lastRequestUtc = DateTime.MinValue;
    private readonly HttpClient _http;

    public MusicBrainzService(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    }

    /// <summary>Identifies the application (not the user), as required by the MusicBrainz API rules.</summary>
    internal static string UserAgent =>
        $"VTMediaConvert/{typeof(MusicBrainzService).Assembly.GetName().Version?.ToString(3)} ( http://vppdangngoan.shop/ )";

    public async Task<DiscMetadata?> LookupAsync(CdToc toc, bool downloadCover, CancellationToken cancellationToken)
    {
        string discId = toc.MusicBrainzDiscId;
        string url = $"https://musicbrainz.org/ws/2/discid/{Uri.EscapeDataString(discId)}?inc=recordings+artist-credits&fmt=json";
        string? json = await GetStringAsync(url, cancellationToken);
        if (json is null) return null;
        var metadata = Parse(json, discId);
        if (metadata is not null && downloadCover && metadata.ReleaseId.Length > 0)
            metadata.CoverArt = await DownloadCoverAsync(metadata.ReleaseId, cancellationToken);
        return metadata;
    }

    internal static DiscMetadata? Parse(string json, string discId)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("releases", out var releases) || releases.GetArrayLength() == 0)
            return null;

        // Prefer an official release; fall back to the first one.
        var release = releases.EnumerateArray()
            .OrderByDescending(r => r.TryGetProperty("status", out var s) && s.GetString() == "Official")
            .First();
        var media = release.TryGetProperty("media", out var mediaArray) ? mediaArray.EnumerateArray().ToList() : [];
        int mediumIndex = media.FindIndex(m => m.TryGetProperty("discs", out var discs) &&
            discs.EnumerateArray().Any(d => d.TryGetProperty("id", out var id) && id.GetString() == discId));
        if (mediumIndex < 0) mediumIndex = 0;

        string albumArtist = ArtistCredit(release);
        var metadata = new DiscMetadata
        {
            Source = "MusicBrainz",
            ReleaseId = release.TryGetProperty("id", out var releaseId) ? releaseId.GetString() ?? "" : "",
            Album = release.TryGetProperty("title", out var title) ? title.GetString() ?? "" : "",
            AlbumArtist = albumArtist,
            DiscNumber = mediumIndex + 1,
            DiscCount = Math.Max(1, media.Count)
        };
        if (release.TryGetProperty("date", out var date) && date.GetString() is { Length: >= 4 } dateText &&
            int.TryParse(dateText[..4], out int year))
            metadata.Year = year;

        if (media.Count > 0 && media[mediumIndex].TryGetProperty("tracks", out var tracks))
        {
            foreach (var track in tracks.EnumerateArray())
            {
                int number = track.TryGetProperty("position", out var position) ? position.GetInt32() : metadata.Tracks.Count + 1;
                string trackTitle = track.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                string artist = ArtistCredit(track);
                metadata.Tracks.Add(new DiscMetadataTrack
                {
                    Number = number,
                    Title = trackTitle,
                    Artist = string.IsNullOrWhiteSpace(artist) ? albumArtist : artist
                });
            }
        }
        return metadata;
    }

    private static string ArtistCredit(JsonElement element)
    {
        if (!element.TryGetProperty("artist-credit", out var credits)) return string.Empty;
        return string.Concat(credits.EnumerateArray().Select(c =>
            (c.TryGetProperty("name", out var n) ? n.GetString() : "") +
            (c.TryGetProperty("joinphrase", out var j) ? j.GetString() : "")));
    }

    private async Task<byte[]?> DownloadCoverAsync(string releaseId, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://coverartarchive.org/release/{releaseId}/front-500");
            request.Headers.UserAgent.ParseAdd(UserAgent);
            using var response = await _http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            byte[] data = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            return data.Length is > 0 and < 10 * 1024 * 1024 ? data : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            AppLogService.Write("MusicBrainz", "Không tải được ảnh bìa.", ex);
            return null;
        }
    }

    private async Task<string?> GetStringAsync(string url, CancellationToken cancellationToken)
    {
        await RateGate.WaitAsync(cancellationToken);
        try
        {
            var wait = _lastRequestUtc.AddSeconds(1.1) - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await _http.SendAsync(request, cancellationToken);
            _lastRequestUtc = DateTime.UtcNow;
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }
        finally
        {
            RateGate.Release();
        }
    }
}
