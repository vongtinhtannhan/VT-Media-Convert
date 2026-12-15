using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace VTMediaConvert.Services;

public sealed record VerifiedAppUpdate(string Version, string InstallerPath, string Sha256);

/// <summary>Checks a publisher-hosted release manifest and downloads an installer only after SHA-256 verification.</summary>
public sealed class AppUpdateService
{
    // Release builds must pin the publisher's public key here. Keep empty until the owner supplies the official key.
    internal const string TrustedPublisherPublicKeyPem = "";
    private readonly HttpClient _httpClient;
    private readonly string _trustedPublisherPublicKeyPem;
    private const long MaxInstallerBytes = 2L * 1024 * 1024 * 1024;
    internal const int MaxManifestBytes = 1024 * 1024;
    internal const int MaxSignatureBytes = 16 * 1024;

    public AppUpdateService(HttpClient? httpClient = null, string? trustedPublisherPublicKeyPem = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _trustedPublisherPublicKeyPem = trustedPublisherPublicKeyPem ?? TrustedPublisherPublicKeyPem;
    }

    public async Task<VerifiedAppUpdate?> CheckAndDownloadAsync(string manifestUrl, Version currentVersion, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(manifestUrl, UriKind.Absolute, out var manifestUri) || manifestUri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("URL manifest cập nhật phải là HTTPS hợp lệ.", nameof(manifestUrl));
        if (string.IsNullOrWhiteSpace(_trustedPublisherPublicKeyPem))
            throw new InvalidOperationException("Cập nhật chưa được cấu hình: chưa có URL phát hành và public key chính thức. Ứng dụng không tải bản cập nhật chưa xác minh.");

        using var manifestResponse = await _httpClient.GetAsync(manifestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        manifestResponse.EnsureSuccessStatusCode();
        byte[] manifestBytes = await ReadBoundedContentAsync(manifestResponse.Content, MaxManifestBytes, cancellationToken);
        using var signatureResponse = await _httpClient.GetAsync(CreateSignatureUri(manifestUri), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        signatureResponse.EnsureSuccessStatusCode();
        string signatureText = System.Text.Encoding.ASCII.GetString(
            await ReadBoundedContentAsync(signatureResponse.Content, MaxSignatureBytes, cancellationToken)).Trim();
        byte[] signature;
        try { signature = Convert.FromBase64String(signatureText); }
        catch (FormatException ex) { throw new InvalidDataException("Chữ ký manifest không đúng định dạng Base64.", ex); }
        using (RSA rsa = RSA.Create())
        {
            try { rsa.ImportFromPem(_trustedPublisherPublicKeyPem); }
            catch (CryptographicException ex) { throw new InvalidOperationException("Public key phát hành được tích hợp trong ứng dụng không hợp lệ.", ex); }
            if (!rsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new InvalidDataException("Không xác minh được chữ ký nhà phát hành cho manifest; bản cập nhật bị từ chối.");
        }
        using var document = JsonDocument.Parse(manifestBytes);
        var root = document.RootElement;
        string versionText = root.GetProperty("version").GetString() ?? throw new InvalidDataException("Manifest thiếu version.");
        if (!Version.TryParse(versionText, out Version? releaseVersion)) throw new InvalidDataException("Version trong manifest không hợp lệ.");
        if (releaseVersion <= currentVersion) return null;

        if (!root.TryGetProperty("artifacts", out var artifacts) || artifacts.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Manifest không có danh sách artifact.");
        var installer = artifacts.EnumerateArray().FirstOrDefault(artifact =>
            artifact.TryGetProperty("type", out var type) && string.Equals(type.GetString(), "installer", StringComparison.OrdinalIgnoreCase));
        if (installer.ValueKind == JsonValueKind.Undefined) throw new InvalidDataException("Manifest không có installer Windows.");

        string fileName = Path.GetFileName(installer.GetProperty("file").GetString() ?? string.Empty);
        string expectedHash = installer.GetProperty("sha256").GetString()?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(fileName) || !IsValidSha256(expectedHash)) throw new InvalidDataException("Tên file hoặc SHA-256 trong manifest không hợp lệ.");
        string? directUrl = installer.TryGetProperty("url", out var urlProperty) ? urlProperty.GetString() : null;
        var artifactUri = directUrl is not null ? new Uri(directUrl, UriKind.Absolute) : new Uri(manifestUri, fileName);
        if (artifactUri.Scheme != Uri.UriSchemeHttps) throw new InvalidDataException("URL installer phải dùng HTTPS.");

        using var artifactResponse = await _httpClient.GetAsync(artifactUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        artifactResponse.EnsureSuccessStatusCode();
        if (artifactResponse.Content.Headers.ContentLength is long length && (length <= 0 || length > MaxInstallerBytes))
            throw new InvalidDataException("Kích thước installer vượt giới hạn an toàn.");

        string destinationDirectory = Path.Combine(Path.GetTempPath(), "VTMediaConvert", "updates");
        Directory.CreateDirectory(destinationDirectory);
        string destinationPath = Path.Combine(destinationDirectory, fileName);
        string temporaryPath = destinationPath + ".download";
        try
        {
            await using (var source = await artifactResponse.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await CopyBoundedAsync(source, target, MaxInstallerBytes, cancellationToken);

            var info = new FileInfo(temporaryPath);
            if (info.Length <= 0 || info.Length > MaxInstallerBytes) throw new InvalidDataException("Installer tải về rỗng hoặc vượt giới hạn kích thước.");
            // Close the hash stream before File.Move: an open handle blocks the rename.
            byte[] actualHashBytes;
            await using (var file = File.OpenRead(temporaryPath))
                actualHashBytes = await SHA256.HashDataAsync(file, cancellationToken);
            byte[] expectedHashBytes = Convert.FromHexString(expectedHash);
            if (!CryptographicOperations.FixedTimeEquals(actualHashBytes, expectedHashBytes))
                throw new InvalidDataException("SHA-256 installer không khớp manifest; file đã bị từ chối.");
            File.Move(temporaryPath, destinationPath, overwrite: true);
            return new VerifiedAppUpdate(versionText, destinationPath, Convert.ToHexString(actualHashBytes));
        }
        finally
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            catch (IOException ex) { AppLogService.Write("Update", "Không dọn được file tải cập nhật tạm.", ex); }
        }
    }

    internal static bool IsValidSha256(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);

    internal static async Task<byte[]> ReadBoundedContentAsync(HttpContent content, int maximumBytes, CancellationToken cancellationToken)
    {
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (content.Headers.ContentLength is long contentLength && (contentLength <= 0 || contentLength > maximumBytes))
            throw new InvalidDataException($"Phản hồi cập nhật rỗng hoặc vượt giới hạn {maximumBytes:N0} byte.");

        await using var source = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream(Math.Min(maximumBytes, 16 * 1024));
        byte[] chunk = new byte[Math.Min(maximumBytes, 16 * 1024)];
        while (true)
        {
            int read = await source.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken);
            if (read == 0) break;
            if (buffer.Length + read > maximumBytes)
                throw new InvalidDataException($"Phản hồi cập nhật vượt giới hạn {maximumBytes:N0} byte.");
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }
        if (buffer.Length == 0) throw new InvalidDataException("Phản hồi cập nhật rỗng.");
        return buffer.ToArray();
    }

    internal static Uri CreateSignatureUri(Uri manifestUri)
    {
        var builder = new UriBuilder(manifestUri) { Path = manifestUri.AbsolutePath + ".sig" };
        return builder.Uri;
    }

    private static async Task CopyBoundedAsync(Stream source, Stream destination, long maximumBytes, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[128 * 1024];
        long totalBytes = 0;
        while (true)
        {
            int read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            totalBytes += read;
            if (totalBytes > maximumBytes) throw new InvalidDataException("Installer tải về vượt giới hạn kích thước an toàn.");
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }
}
