using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace VTMediaConvert.Services;

public sealed record StoreRelease(string Version, string PageUrl);

/// <summary>
/// Hỏi kho ứng dụng của nhà phát hành xem có phiên bản mới hơn không. Chỉ phát hiện và trỏ người dùng tới trang tải:
/// phản hồi này không có chữ ký, nên ứng dụng không tải hay chạy file nào từ nó (việc đó thuộc <see cref="AppUpdateService"/>).
/// </summary>
public sealed class StoreUpdateChecker
{
    private const string SiteUrl = "https://file.vppdangngoan.shop";
    // Mã định danh của VT Media Convert trên kho; kho giữ nguyên mã này qua các phiên bản.
    private const string PackageName = "VTMediaConvert-Setup-1018-win-x64.Win";
    private const int MaxResponseBytes = 256 * 1024;
    private readonly HttpClient _httpClient;

    public StoreUpdateChecker(HttpClient? httpClient = null) =>
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Trả null nếu đang dùng bản mới nhất; ném lỗi nếu không đọc được thông tin phát hành.</summary>
    public async Task<StoreRelease?> CheckAsync(Version currentVersion, CancellationToken cancellationToken = default)
    {
        var uri = new Uri($"{SiteUrl}/api_app.php?action=check_updates&package_name={Uri.EscapeDataString(PackageName)}");
        using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        byte[] body = await AppUpdateService.ReadBoundedContentAsync(response.Content, MaxResponseBytes, cancellationToken);

        const string invalid = "Trang phát hành không trả về thông tin phiên bản hợp lệ.";
        try
        {
            using var document = JsonDocument.Parse(body);
            var app = document.RootElement.GetProperty("all_checked")[0];
            string versionText = (app.GetProperty("latest_version_name").GetString() ?? string.Empty).Trim().TrimStart('v', 'V');
            if (!Version.TryParse(versionText, out Version? latest)) throw new InvalidDataException(invalid);
            if (latest <= currentVersion) return null;
            return new StoreRelease(versionText, $"{SiteUrl}/ung-dung?id={app.GetProperty("id").GetInt32()}");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException(invalid, ex);
        }
    }
}
