using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace VTMediaConvert.Services;

/// <summary>
/// ffprobe is too large for the installer, so it is downloaded the first time a video needs it.
/// The package address and its SHA-256 are fixed in the application: nothing else is ever run.
/// </summary>
internal sealed class FfprobeInstaller(HttpClient? http = null, string? sha256 = null, string? directory = null)
{
    private const string PackageUrl = "https://github.com/GyanD/codexffmpeg/releases/download/9.0.1/ffmpeg-9.0.1-essentials_build.zip";
    private const string PackageSha256 = "FEC81AE03971D9DD4BE3EBE02E263BD2EC1D789483F931BDBA5F5715E65DA2E9";
    public const long PackageBytes = 111_253_802;

    private static readonly HttpClient SharedHttp = new();

    public string InstalledPath => directory is null
        ? FfmpegLocator.DownloadedFfprobePath
        : Path.Combine(directory, "ffprobe.exe");

    /// <param name="progress">Percent of the download.</param>
    public async Task InstallAsync(IProgress<double>? progress, CancellationToken token)
    {
        string target = InstalledPath;
        string folder = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(folder);
        string archive = Path.Combine(folder, $"download-{Guid.NewGuid():N}.tmp");
        string extracted = archive + ".exe";
        try
        {
            using var response = await (http ?? SharedHttp).GetAsync(PackageUrl, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using (var download = await response.Content.ReadAsStreamAsync(token))
            await using (var output = File.Create(archive))
            {
                var buffer = new byte[128 * 1024];
                long received = 0, total = response.Content.Headers.ContentLength ?? PackageBytes;
                int read, percent = -1;
                while ((read = await download.ReadAsync(buffer, token)) != 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    received += read;
                    int now = (int)Math.Min(100, received * 100 / total);
                    if (now != percent) progress?.Report(percent = now);
                }
            }

            await using (var file = File.OpenRead(archive))
            {
                string actual = Convert.ToHexString(await SHA256.HashDataAsync(file, token));
                if (!string.Equals(actual, sha256 ?? PackageSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Gói FFmpeg tải về không khớp mã SHA-256. Hãy tải lại.");
            }

            await Task.Run(() =>
            {
                using var zip = ZipFile.OpenRead(archive);
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith("/bin/ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("Gói FFmpeg tải về không có ffprobe.exe.");
                entry.ExtractToFile(extracted);
            }, token);
            token.ThrowIfCancellationRequested();
            File.Move(extracted, target, overwrite: true);
        }
        finally
        {
            foreach (string temporary in new[] { archive, extracted })
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLogService.Write("FFmpeg", "Không xoá được tệp tải tạm của ffprobe.", ex);
                }
            }
        }
    }
}
