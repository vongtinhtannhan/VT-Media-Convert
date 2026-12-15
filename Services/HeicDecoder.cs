using System.IO;
using System.Windows.Media.Imaging;

namespace VTMediaConvert.Services;

/// <summary>
/// Turns an iPhone HEIC/HEIF picture into a temporary PNG using Windows' own codec. FFmpeg is not
/// used for these: phone pictures are stored as tiles, and reading them naively yields one tile only.
/// </summary>
internal static class HeicDecoder
{
    private const string MissingCodecMessage =
        "Không đọc được ảnh HEIC. Hãy cài “HEIF Image Extensions” và “HEVC Video Extensions” từ Microsoft Store rồi thử lại.";

    public static bool IsHeif(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".heic" or ".heif";

    /// <returns>Path of a temporary PNG; the caller deletes it.</returns>
    public static Task<string> DecodeToTemporaryPngAsync(string path, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        string output = Path.Combine(Path.GetTempPath(), $"vtmc-heic-{Guid.NewGuid():N}.png");
        try
        {
            using var input = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(decoder.Frames[0]));
            using var target = File.Create(output);
            encoder.Save(target);
            return output;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException
                                       or System.Runtime.InteropServices.COMException or OverflowException)
        {
            try { File.Delete(output); } catch { }
            throw new InvalidOperationException(MissingCodecMessage, ex);
        }
    }, cancellationToken);
}
