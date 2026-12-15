using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VTMediaConvert.Tests;

internal static class ImageTestFiles
{
    /// <summary>A single-colour PNG made with FFmpeg.</summary>
    public static async Task<string> CreateAsync(string directory, string name, int width, int height, string colour = "blue")
    {
        string path = Path.Combine(directory, name);
        await TestHost.RunFfmpegAsync(["-f", "lavfi", "-i", $"color={colour}:s={width}x{height}:d=1", "-frames:v", "1", "-update", "1", "-y", path]);
        return path;
    }

    public static (int Width, int Height) Size(string path)
    {
        using var stream = File.OpenRead(path);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    public static (byte R, byte G, byte B) Pixel(string path, int x, int y)
    {
        using var stream = File.OpenRead(path);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var data = new byte[4];
        bgra.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), data, 4, 0);
        return (data[2], data[1], data[0]);
    }
}
