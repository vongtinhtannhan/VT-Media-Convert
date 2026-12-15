using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;

namespace VTMediaConvert.Services.AudioCd;

public sealed record AccurateRipEntry(int Confidence, uint Crc, uint Crc450);

public enum AccurateRipStatus { NotChecked, NotInDatabase, Accurate, Mismatch }

public sealed record AccurateRipVerdict(AccurateRipStatus Status, int Confidence, string Version)
{
    public string Describe() => Status switch
    {
        AccurateRipStatus.Accurate => $"Chính xác (AR{Version}, độ tin cậy {Confidence})",
        AccurateRipStatus.Mismatch => "KHÔNG khớp AccurateRip (có thể khác bản ép hoặc lỗi đọc)",
        AccurateRipStatus.NotInDatabase => "Đĩa chưa có trong cơ sở dữ liệu AccurateRip",
        _ => "Chưa kiểm tra"
    };
}

/// <summary>Downloads and parses AccurateRip dBAR files; compares ripped track checksums.</summary>
public sealed class AccurateRipService
{
    private readonly HttpClient _http;

    public AccurateRipService(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
    }

    /// <summary>Per track (index 0 = first track): every pressing's entry. Empty when the disc is unknown.</summary>
    public async Task<IReadOnlyList<List<AccurateRipEntry>>> LookupAsync(CdToc toc, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, toc.AccurateRipUrl);
        request.Headers.UserAgent.ParseAdd($"VTMediaConvert/{typeof(AccurateRipService).Assembly.GetName().Version}");
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return Array.Empty<List<AccurateRipEntry>>();
        response.EnsureSuccessStatusCode();
        byte[] data = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        return Parse(data, toc.AudioTracks.Count);
    }

    /// <summary>
    /// dBAR layout (little-endian), repeated per pressing: track count (1), disc id1 (4), id2 (4),
    /// cddb id (4), then per track: confidence (1), CRC (4), CRC of frame 450 (4).
    /// </summary>
    internal static IReadOnlyList<List<AccurateRipEntry>> Parse(ReadOnlySpan<byte> data, int expectedTracks)
    {
        var perTrack = Enumerable.Range(0, expectedTracks).Select(_ => new List<AccurateRipEntry>()).ToList();
        int pos = 0;
        while (pos + 13 <= data.Length)
        {
            int count = data[pos];
            pos += 13;
            if (count == 0 || pos + count * 9 > data.Length)
                throw new InvalidDataException("Dữ liệu AccurateRip không hợp lệ.");
            for (int i = 0; i < count; i++, pos += 9)
            {
                if (i >= expectedTracks) continue;
                perTrack[i].Add(new AccurateRipEntry(data[pos],
                    BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 1, 4)),
                    BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(pos + 5, 4))));
            }
        }
        return perTrack;
    }

    public static AccurateRipVerdict Verify(IReadOnlyList<List<AccurateRipEntry>> database, int trackIndex, uint v1, uint v2)
    {
        if (database.Count == 0 || trackIndex >= database.Count || database[trackIndex].Count == 0)
            return new AccurateRipVerdict(AccurateRipStatus.NotInDatabase, 0, "");
        var entries = database[trackIndex];
        int v2Confidence = entries.Where(e => e.Crc == v2 && v2 != 0).Sum(e => e.Confidence);
        if (v2Confidence > 0) return new AccurateRipVerdict(AccurateRipStatus.Accurate, v2Confidence, "v2");
        int v1Confidence = entries.Where(e => e.Crc == v1 && v1 != 0).Sum(e => e.Confidence);
        if (v1Confidence > 0) return new AccurateRipVerdict(AccurateRipStatus.Accurate, v1Confidence, "v1");
        return new AccurateRipVerdict(AccurateRipStatus.Mismatch, 0, "");
    }
}
