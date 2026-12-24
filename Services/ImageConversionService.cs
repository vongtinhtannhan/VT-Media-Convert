using System.Diagnostics;
using System.IO;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public sealed class ImageConversionService
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".tif", ".tiff", ".gif", ".avif", ".heic", ".heif" };

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path));

    public async Task<bool> ConvertAsync(
        ImageFileItem item,
        ImageOutputFormat format,
        ImageQuality quality,
        ImageResizePreset resize,
        string outputDirectory,
        CancellationToken cancellationToken,
        bool stripExif = false,
        bool isLossless = false,
        IProgress<double>? progress = null,
        ImageEditOptions? edits = null)
    {
        item.Status = ImageConversionStatus.Converting;
        item.Progress = 0;
        item.ErrorMessage = null;
        item.OutputDiscardedContent = edits?.DiscardsContent == true;
        Directory.CreateDirectory(outputDirectory);

        string extension = format switch
        {
            ImageOutputFormat.JPEG => ".jpg",
            ImageOutputFormat.PNG => ".png",
            ImageOutputFormat.WebP => ".webp",
            ImageOutputFormat.BMP => ".bmp",
            ImageOutputFormat.AVIF => ".avif",
            _ => ".tiff"
        };
        string outputPath = Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(item.FileName) + extension);
        outputPath = ReserveOutputPath(outputPath);
        Process? process = null;
        string? decodedHeic = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(edits?.WatermarkPath) && !File.Exists(edits.WatermarkPath))
                throw new FileNotFoundException($"Không tìm thấy ảnh watermark: {edits.WatermarkPath}");
            if (HeicDecoder.IsHeif(item.FilePath))
                decodedHeic = await HeicDecoder.DecodeToTemporaryPngAsync(item.FilePath, cancellationToken);
            string input = decodedHeic ?? item.FilePath;
            bool transparent = format is ImageOutputFormat.JPEG or ImageOutputFormat.BMP or ImageOutputFormat.AVIF &&
                await HasTransparencyAsync(input, cancellationToken);
            // AVIF keeps the transparency; JPEG and BMP get a white background instead.
            item.OutputDiscardedContent |= transparent && format != ImageOutputFormat.AVIF;
            var args = BuildArguments(input, outputPath, format, quality, resize, stripExif, isLossless, edits, transparent);
            var psi = new ProcessStartInfo(ResolveFfmpeg()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var arg in args) psi.ArgumentList.Add(arg);

            process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.Start();
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            string stderr = await stderrTask;
            if (process.ExitCode != 0 || !File.Exists(outputPath))
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? "FFmpeg không thể chuyển đổi ảnh." : stderr.Trim());
            long outputLength = GetVerifiedOutputLength(outputPath);
            item.OutputFilePath = outputPath;
            item.OutputFileSizeBytes = outputLength;
            item.Progress = 100;
            item.Status = ImageConversionStatus.Completed;
            progress?.Report(100);
            return true;
        }
        catch (OperationCanceledException)
        {
            if (process != null) TryKill(process);
            item.Status = ImageConversionStatus.Cancelled;
            TryDelete(outputPath);
            throw;
        }
        catch (Exception ex)
        {
            if (process != null) TryKill(process);
            item.Status = ImageConversionStatus.Failed;
            item.ErrorMessage = ex.Message;
            TryDelete(outputPath);
            return false;
        }
        finally
        {
            process?.Dispose();
            if (decodedHeic is not null) TryDelete(decodedHeic);
            ReleaseOutputPath(outputPath);
        }
    }

    /// <summary>FFmpeg's AV_FRAME_DATA_EXIF; the sidedata filter has no name for it.</summary>
    private const int ExifSideDataType = 31;

    internal static List<string> BuildArguments(
        string input,
        string output,
        ImageOutputFormat format,
        ImageQuality quality,
        ImageResizePreset resize,
        bool stripExif = false,
        bool isLossless = false,
        ImageEditOptions? edits = null,
        bool transparent = false)
    {
        // Keep warnings (not just errors) so failures are diagnosable; converter parses stderr on failure.
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "warning", "-i", input };
        // The watermark is a second input, so its path never has to be escaped inside a filter.
        bool watermark = !string.IsNullOrWhiteSpace(edits?.WatermarkPath);
        if (watermark) args.AddRange(new[] { "-i", edits!.WatermarkPath! });
        args.AddRange(new[] { "-frames:v", "1" });
        if (stripExif)
        {
            args.AddRange(new[] { "-map_metadata", "-1" });
        }
        int? max = resize switch { ImageResizePreset.Max2160 => 2160, ImageResizePreset.Max1440 => 1440, ImageResizePreset.Max1080 => 1080, ImageResizePreset.Max720 => 720, _ => null };
        var filters = BuildEditFilters(edits);
        // FFmpeg hands EXIF (camera, GPS) to the PNG encoder with the picture itself, out of reach of
        // -map_metadata. Only that type is removed: deleting all side data would lose the colour profile.
        if (stripExif) filters.Insert(0, $"sidedata=mode=delete:type={ExifSideDataType}");
        // Without this the colour hidden under transparent pixels, usually black, would show.
        if (transparent && format != ImageOutputFormat.AVIF) filters.Insert(0, WhiteBackgroundFilter);
        if (max.HasValue)
            filters.Add($"scale='min({max.Value},iw)':'min({max.Value},ih)':force_original_aspect_ratio=decrease,setsar=1");
        if (transparent && format == ImageOutputFormat.AVIF)
        {
            // AVIF holds transparency as a second, grey picture.
            filters.Insert(0, "format=rgba");
            args.AddRange(new[] { "-filter_complex",
                (watermark ? BuildWatermarkGraph(filters, edits!) : $"[0:v]{string.Join(",", filters)}") +
                ",split[picture][mask];[picture]format=yuv420p[color];" +
                "[mask]alphaextract,format=gray,setparams=colorspace=bt709:range=pc[alpha]",
                "-map", "[color]", "-map", "[alpha]" });
        }
        else if (watermark)
            args.AddRange(new[] { "-filter_complex", BuildWatermarkGraph(filters, edits!) });
        else if (filters.Count > 0)
            args.AddRange(new[] { "-vf", string.Join(",", filters) });
        switch (format)
        {
            case ImageOutputFormat.JPEG:
                int jpegQ = quality switch
                {
                    ImageQuality.Maximum => 2,
                    ImageQuality.High => 4,
                    ImageQuality.Balanced => 8,
                    _ => 15
                };
                args.AddRange(new[] { "-c:v", "mjpeg", "-q:v", jpegQ.ToString() });
                break;
            case ImageOutputFormat.PNG:
                int pngComp = quality switch
                {
                    ImageQuality.Small => 3,
                    ImageQuality.Balanced => 6,
                    _ => 9
                };
                args.AddRange(new[] { "-c:v", "png", "-compression_level", pngComp.ToString() });
                break;
            case ImageOutputFormat.WebP:
                if (isLossless)
                {
                    args.AddRange(new[] { "-c:v", "libwebp", "-lossless", "1" });
                }
                else
                {
                    int webpQ = quality switch
                    {
                        ImageQuality.Maximum => 95,
                        ImageQuality.High => 85,
                        ImageQuality.Balanced => 75,
                        _ => 55
                    };
                    args.AddRange(new[] { "-c:v", "libwebp", "-q:v", webpQ.ToString() });
                }
                break;
            case ImageOutputFormat.BMP:
                args.AddRange(new[] { "-c:v", "bmp" });
                break;
            case ImageOutputFormat.AVIF:
                int crf = quality switch
                {
                    ImageQuality.Maximum => 18,
                    ImageQuality.High => 26,
                    ImageQuality.Balanced => 32,
                    _ => 40
                };
                args.AddRange(new[] { "-c:v", "libaom-av1", "-still-picture", "1", "-crf", crf.ToString(), "-b:v", "0",
                    "-cpu-used", "6" });
                if (!transparent) args.AddRange(new[] { "-pix_fmt", "yuv420p" });
                break;
            default:
                args.AddRange(new[] { "-c:v", "tiff", "-compression_algo", "deflate" });
                break;
        }
        args.Add(output);
        return args;
    }

    private const string WhiteBackgroundFilter =
        "format=rgba,split[front][back];[back]drawbox=color=white:replace=1:thickness=fill[white];[white][front]overlay=format=auto,format=rgb24";

    /// <summary>
    /// True when at least one pixel is not fully opaque. Many pictures (screenshots) have an alpha channel that is
    /// opaque everywhere, so the channel alone means nothing.
    /// </summary>
    internal static async Task<bool> HasTransparencyAsync(string path, CancellationToken cancellationToken)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg") return false;
        var psi = new ProcessStartInfo(ResolveFfmpeg()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-hide_banner", "-loglevel", "error", "-i", path, "-frames:v", "1",
                     "-vf", "format=rgba,alphaextract,signalstats,metadata=print:key=lavfi.signalstats.YMIN:file=-", "-f", "null", "NUL" })
            psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi);
        if (process is null) return false;
        using var kill = cancellationToken.Register(() => TryKill(process));
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        string output = await process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        await errors;
        await process.WaitForExitAsync(CancellationToken.None);
        cancellationToken.ThrowIfCancellationRequested();
        // A picture that cannot be read fails in the conversion itself, with a proper message.
        var minimum = System.Text.RegularExpressions.Regex.Match(output, @"YMIN=(\d+)");
        return minimum.Success && int.Parse(minimum.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) < 255;
    }

    private static List<string> BuildEditFilters(ImageEditOptions? edits)
    {
        var filters = new List<string>();
        if (edits is null) return filters;
        switch (edits.Rotation)
        {
            case ImageRotation.Clockwise90: filters.Add("transpose=clock"); break;
            case ImageRotation.CounterClockwise90: filters.Add("transpose=cclock"); break;
            case ImageRotation.Rotate180: filters.Add("hflip,vflip"); break;
        }
        if (edits.FlipHorizontal) filters.Add("hflip");
        (int W, int H)? ratio = edits.Crop switch
        {
            CropAspect.Square => (1, 1),
            CropAspect.Ratio4x3 => (4, 3),
            CropAspect.Ratio16x9 => (16, 9),
            CropAspect.Ratio9x16 => (9, 16),
            _ => null
        };
        // crop centres the area by default; exact=1 keeps odd sizes on subsampled pictures.
        if (ratio is { } r)
            filters.Add($"crop='min(iw,ih*{r.W}/{r.H})':'min(ih,iw*{r.H}/{r.W})':exact=1");
        return filters;
    }

    /// <summary>Scales the mark to at most a quarter of the picture width, then lays it on top.</summary>
    private static string BuildWatermarkGraph(List<string> filters, ImageEditOptions edits)
    {
        string chain = filters.Count > 0 ? string.Join(",", filters) : "null";
        string opacity = Math.Clamp(edits.WatermarkOpacity, 0, 1).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        var (x, y) = GetOverlayCoordinates(edits.WatermarkPosition);
        return $"[0:v]{chain},split[base][ref];" +
               "[1:v][ref]scale=w='max(2,min(iw,rw/4))':h=-1[scaled];" +
               $"[scaled]format=rgba,colorchannelmixer=aa={opacity}[mark];" +
               $"[base][mark]overlay=x={x}:y={y}:format=auto";
    }

    /// <summary>FFmpeg overlay x/y for a corner (with a 2% margin) or the centre.</summary>
    internal static (string X, string Y) GetOverlayCoordinates(OverlayPosition position)
    {
        const string left = "main_w/50", top = "main_h/50";
        const string right = "main_w-overlay_w-main_w/50", bottom = "main_h-overlay_h-main_h/50";
        return position switch
        {
            OverlayPosition.TopLeft => (left, top),
            OverlayPosition.TopRight => (right, top),
            OverlayPosition.BottomLeft => (left, bottom),
            OverlayPosition.Center => ("(main_w-overlay_w)/2", "(main_h-overlay_h)/2"),
            _ => (right, bottom)
        };
    }

    internal static long GetVerifiedOutputLength(string outputPath)
    {
        if (!File.Exists(outputPath))
            throw new FileNotFoundException("Không tìm thấy file ảnh đầu ra.", outputPath);
        long length = new FileInfo(outputPath).Length;
        if (length <= 0)
            throw new InvalidDataException("FFmpeg kết thúc nhưng file ảnh đầu ra rỗng (0 byte); tác vụ không được đánh dấu hoàn tất.");
        return length;
    }
    private static readonly object ReserveGate = new();
    private static readonly HashSet<string> ReservedImagePaths = new(StringComparer.OrdinalIgnoreCase);
    private static string ReserveOutputPath(string path)
    {
        lock (ReserveGate)
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full) && !Directory.Exists(full) && !ReservedImagePaths.Contains(full))
            {
                ReservedImagePaths.Add(full);
                return path;
            }
            string dir = Path.GetDirectoryName(path)!; string stem = Path.GetFileNameWithoutExtension(path); string ext = Path.GetExtension(path);
            for (int i = 2; ; i++)
            {
                string candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
                string candidateFull = Path.GetFullPath(candidate);
                if (!File.Exists(candidateFull) && !Directory.Exists(candidateFull) && !ReservedImagePaths.Contains(candidateFull))
                {
                    ReservedImagePaths.Add(candidateFull);
                    return candidate;
                }
            }
        }
    }
    private static void ReleaseOutputPath(string path)
    {
        lock (ReserveGate) ReservedImagePaths.Remove(Path.GetFullPath(path));
    }
    private static string ResolveFfmpeg() => FfmpegLocator.ResolveFfmpegPath();
    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    private static void TryKill(Process process) { try { if (!process.HasExited) process.Kill(true); } catch { } }
}
