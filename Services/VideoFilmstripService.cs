using System.Globalization;
using System.IO;

namespace VTMediaConvert.Services;

/// <summary>One picture of evenly spaced frames, shown behind the cut bar so the timeline can be read by eye.</summary>
public static class VideoFilmstripService
{
    public const int MaxTiles = 40;

    /// <summary>Arguments without the output path (FfmpegRunner adds it).</summary>
    public static List<string> BuildArguments(string inputPath, TimeSpan duration, int tiles, int tileHeight)
    {
        if (duration <= TimeSpan.Zero)
            throw new InvalidOperationException("Không biết thời lượng video nên không dựng được dải khung hình.");
        tiles = Math.Clamp(tiles, 1, MaxTiles);
        tileHeight = Math.Clamp(tileHeight, 16, 240);
        string rate = tiles.ToString(CultureInfo.InvariantCulture) + "/" +
                      duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        return
        [
            "-i", inputPath,
            "-vf", $"fps={rate},scale=-2:{tileHeight},tile={tiles}x1",
            "-frames:v", "1", "-an", "-q:v", "4"
        ];
    }

    /// <summary>Writes the strip to a new temp file and returns its path; the caller deletes it.</summary>
    public static async Task<string> GenerateAsync(string inputPath, TimeSpan duration, int tiles, int tileHeight, CancellationToken token)
    {
        string directory = Path.Combine(Path.GetTempPath(), "vtmc-filmstrip");
        return await FfmpegRunner.WriteAsync(BuildArguments(inputPath, duration, tiles, tileHeight),
            directory, $"strip-{Guid.NewGuid():N}.jpg", TimeSpan.Zero, null, token);
    }
}
