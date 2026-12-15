using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

internal sealed class AiImageService(string? storageDirectory = null)
{
    private const string EngineVersion = "0.2.5.0";
    private const string EngineName = "realesrgan-ncnn-vulkan.exe";
    private const string PackageUrl = "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip";
    private const string PackageSha256 = "ABC02804E17982A3BE33675E4D471E91EA374E65B70167ABC09E31ACB412802D";
    private const int NativeScale = 4;
    private static readonly HttpClient Http = new();
    private readonly string _engineRoot = storageDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VTMediaConvert", "AI");
    private string EngineDirectory => Path.Combine(_engineRoot, EngineVersion);

    public static IReadOnlyList<AiImagePreset> Presets { get; } =
        [new("Ảnh thường", "realesrgan-x4plus"), new("Anime / minh họa", "realesrgan-x4plus-anime")];

    public bool IsInstalled => File.Exists(Path.Combine(EngineDirectory, EngineName)) &&
        File.Exists(Path.Combine(EngineDirectory, "vcomp140.dll")) && Presets.All(preset =>
            File.Exists(Path.Combine(EngineDirectory, "models", preset.ModelName + ".bin")) &&
            File.Exists(Path.Combine(EngineDirectory, "models", preset.ModelName + ".param")));

    public static bool IsSupported(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".jpg" or ".jpeg" or ".png" or ".webp";

    public async Task InstallAsync(Action<double, string> report, CancellationToken token)
    {
        Directory.CreateDirectory(_engineRoot);
        string staging = Path.Combine(_engineRoot, $"install-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            string archive = Path.Combine(staging, "engine.zip");
            report(0, "Đang tải Real-ESRGAN…");
            using var response = await Http.GetAsync(PackageUrl, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using (var download = await response.Content.ReadAsStreamAsync(token))
            await using (var output = File.Create(archive))
            {
                var buffer = new byte[128 * 1024];
                long received = 0;
                int read;
                while ((read = await download.ReadAsync(buffer, token)) != 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    received += read;
                    if (response.Content.Headers.ContentLength is > 0 and var length)
                        report(Math.Min(80, 80d * received / length), "Đang tải Real-ESRGAN…");
                }
            }

            report(82, "Đang xác minh gói cài…");
            await using (var file = File.OpenRead(archive))
            {
                string actual = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
                if (!string.Equals(actual, PackageSha256, StringComparison.Ordinal))
                    throw new InvalidDataException("Gói Real-ESRGAN không khớp mã SHA-256. Hãy tải lại.");
            }

            string package = Path.Combine(staging, "package");
            ZipFile.ExtractToDirectory(archive, package);
            token.ThrowIfCancellationRequested();
            report(92, "Đang kiểm tra GPU Vulkan…");
            string sample = Path.Combine(staging, "sample.png");
            await RunFfmpegAsync(["-f", "lavfi", "-i", "color=red@0.25:s=32x24,format=rgba", "-frames:v", "1", "-update", "1", sample], token);
            foreach (var preset in Presets)
            {
                string result = Path.Combine(staging, preset.ModelName + ".png");
                await UpscaleAsync(package, sample, result, preset, token);
                await VerifySizeAsync(result, 128, 96, token);
            }

            token.ThrowIfCancellationRequested();
            if (Directory.Exists(EngineDirectory) && !IsInstalled)
                Directory.Delete(EngineDirectory, recursive: true);
            try { Directory.Move(package, EngineDirectory); }
            catch (IOException) when (IsInstalled) { }
            report(100, "Real-ESRGAN đã sẵn sàng.");
        }
        finally { DeleteWorkDirectory(staging); }
    }

    public static async Task<(int Width, int Height)> ReadSizeAsync(string path, CancellationToken token)
    {
        string info = await RunProcessAsync(FfmpegLocator.ResolveFfmpegPath(),
            ["-nostdin", "-hide_banner", "-i", path, "-map", "0:v:0", "-frames:v", "1", "-vf", "showinfo", "-f", "null", "NUL"],
            "Đọc kích thước ảnh bằng FFmpeg", token);
        var size = Regex.Match(info, @"\[Parsed_showinfo_.*?\].*?\bs:(\d+)x(\d+)\b");
        if (!size.Success || !int.TryParse(size.Groups[1].Value, out int width) ||
            !int.TryParse(size.Groups[2].Value, out int height) || width <= 0 || height <= 0)
            throw new InvalidDataException("Không đọc được kích thước ảnh.");
        return (width, height);
    }

    public async Task<string> ConvertAsync(AiImageJob job, string directory, Action<double, string> report, CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        string work = CreateWorkDirectory(Path.GetTempPath());
        try
        {
            var (result, _) = await ProcessImageAsync(job, work, report, token);
            string stem = $"{Path.GetFileNameWithoutExtension(job.FileName)}_AI_{job.Settings.Scale}x";
            string extension = Path.GetExtension(result);
            // Keep the NCNN work files away from user-selected paths. Publish on the destination volume.
            string staging = CreateWorkDirectory(directory);
            try
            {
                string stagedFile = Path.Combine(staging, Path.GetFileName(result));
                await using (var input = File.OpenRead(result))
                await using (var output = File.Create(stagedFile))
                    await input.CopyToAsync(output, token);

                for (int suffix = 1; ; suffix++)
                {
                    string name = suffix == 1 ? stem + extension : $"{stem} ({suffix}){extension}";
                    string output = Path.Combine(directory, name);
                    token.ThrowIfCancellationRequested();
                    try { File.Move(stagedFile, output); return output; }
                    catch (IOException) when (File.Exists(output) || Directory.Exists(output)) { }
                }
            }
            finally { DeleteWorkDirectory(staging); }
        }
        finally { DeleteWorkDirectory(work); }
    }

    public async Task<(BitmapSource Before, BitmapSource After)> PreviewAsync(AiImageJob job,
        Action<double, string> report, CancellationToken token)
    {
        string work = CreateWorkDirectory(Path.GetTempPath());
        try
        {
            var (result, normalized) = await ProcessImageAsync(job, work, report, token);
            string before = Path.Combine(work, "before.png");
            string after = Path.Combine(work, "after.png");
            await CreatePreviewAsync(normalized, before, token);
            await CreatePreviewAsync(result, after, token);
            return (LoadPreview(before), LoadPreview(after));
        }
        finally { DeleteWorkDirectory(work); }
    }

    private async Task<(string Output, string Source)> ProcessImageAsync(AiImageJob job, string work,
        Action<double, string> report, CancellationToken token)
    {
        report(5, "Đang đọc ảnh…");
        var (width, height) = await ReadSizeAsync(job.FilePath, token);
        string source = Path.Combine(work, "input.png");
        await RunFfmpegAsync(["-i", job.FilePath, "-map", "0:v:0", "-frames:v", "1",
            "-pix_fmt", "rgba", "-update", "1", source], token);

        report(25, "Đang nâng cấp bằng AI…");
        string enhanced = Path.Combine(work, "enhanced.png");
        await UpscaleAsync(EngineDirectory, source, enhanced, job.Settings.Preset, token);
        await VerifySizeAsync(enhanced, checked(width * NativeScale), checked(height * NativeScale), token);

        report(80, "Đang xuất ảnh…");
        string extension = job.Settings.Format switch
        {
            ImageOutputFormat.PNG => ".png",
            ImageOutputFormat.JPEG => ".jpg",
            ImageOutputFormat.WebP => ".webp",
            _ => throw new InvalidOperationException("Định dạng ảnh AI không được hỗ trợ.")
        };
        string output = Path.Combine(work, "output" + extension);
        var args = ImageConversionService.BuildArguments(enhanced, output, job.Settings.Format,
            ImageQuality.High, ImageResizePreset.Original, stripExif: true);
        int outputWidth = checked(width * job.Settings.Scale);
        int outputHeight = checked(height * job.Settings.Scale);
        if (job.Settings.Scale != NativeScale)
            args.InsertRange(args.Count - 1, ["-vf", $"scale={outputWidth}:{outputHeight}:flags=lanczos"]);
        if (job.Settings.Format == ImageOutputFormat.PNG)
            args.InsertRange(args.Count - 1, ["-pix_fmt", "rgba", "-update", "1"]);
        args.Insert(0, "-nostdin");
        await RunProcessAsync(FfmpegLocator.ResolveFfmpegPath(), args, "Xuất ảnh bằng FFmpeg", token);
        await VerifySizeAsync(output, outputWidth, outputHeight, token);
        report(95, "Đã kiểm tra đầu ra.");
        return (output, source);
    }

    private static async Task VerifySizeAsync(string path, int width, int height, CancellationToken token)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
            throw new InvalidDataException("Không tìm thấy ảnh đầu ra hợp lệ. Nếu gặp lỗi GPU, hãy kiểm tra trình điều khiển Vulkan.");
        if (await ReadSizeAsync(path, token) != (width, height))
            throw new InvalidDataException($"Ảnh đầu ra không đúng kích thước {width} × {height}.");
    }

    private static Task UpscaleAsync(string directory, string source, string output, AiImagePreset preset, CancellationToken token) =>
        RunProcessAsync(Path.Combine(directory, EngineName),
            ["-i", Path.GetFileName(source), "-o", Path.GetFileName(output), "-m", Path.Combine(directory, "models"), "-n", preset.ModelName,
                "-s", "4", "-t", "0", "-f", "png"], "Real-ESRGAN / Vulkan", token, Path.GetDirectoryName(source));

    private static Task CreatePreviewAsync(string source, string output, CancellationToken token) =>
        RunFfmpegAsync(["-i", source, "-frames:v", "1", "-vf", "scale='min(800,iw)':'min(800,ih)':force_original_aspect_ratio=decrease",
            "-pix_fmt", "rgba", "-update", "1", output], token);

    private static BitmapSource LoadPreview(string path)
    {
        using var file = File.OpenRead(path);
        var image = BitmapFrame.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    private static Task RunFfmpegAsync(string[] args, CancellationToken token) => RunProcessAsync(
        FfmpegLocator.ResolveFfmpegPath(), ["-nostdin", "-hide_banner", "-loglevel", "error", ..args], "FFmpeg", token);

    private static async Task<string> RunProcessAsync(string executable, IReadOnlyList<string> args, string operation,
        CancellationToken token, string? workingDirectory = null)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        if (workingDirectory is not null) start.WorkingDirectory = workingDirectory;
        foreach (string argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Không thể chạy {operation}.");
        using var registration = token.Register(() =>
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string details = await stderr;
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{operation} thất bại (mã {process.ExitCode}). {details.Trim()}");
        return details;
    }

    private static string CreateWorkDirectory(string parent) =>
        Directory.CreateDirectory(Path.Combine(parent, $".vt-ai-{Guid.NewGuid():N}")).FullName;

    private static void DeleteWorkDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException ex) { AppLogService.Write("AI", $"Không thể dọn thư mục tạm '{path}'.", ex); }
        catch (UnauthorizedAccessException ex) { AppLogService.Write("AI", $"Không thể dọn thư mục tạm '{path}'.", ex); }
    }
}
