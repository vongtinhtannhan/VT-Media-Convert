# VT Media Convert — checklist phát hành

## Build reproducible

```powershell
dotnet restore .\VTMediaConvert.csproj
dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore
dotnet publish .\VTMediaConvert.csproj -p:PublishProfile=win-x64 --no-restore
```

## Kiểm tra gói

- Xác nhận `tools\ffmpeg.exe` xuất hiện trong thư mục publish và `tools\ffprobe.exe` không có trong đó (ứng dụng tự tải khi cần).
- Trên máy không có ffprobe: thêm một video, đồng ý tải, kiểm tra tệp `%LOCALAPPDATA%\VTMediaConvert\tools\ffprobe.exe`.
- Xác nhận `libvlc\win-x64\plugins\plugins.dat` có trong gói (do `installer\build_installer.ps1` tạo, không có khi chỉ chạy `dotnet publish`). Sau khi cài đặt hoặc giải nén, kiểm tra bằng `powershell -File installer\vlc_plugin_cache.ps1 -LibVlcDir "<thư mục cài>\libvlc\win-x64" -CheckOnly`.
- Chạy ứng dụng trên máy không có .NET SDK; probe FFmpeg phải hoàn tất nền và không treo UI.
- Kiểm tra icon taskbar, shortcut và Add/Remove Programs hiển thị `VT Media Convert`.
- Test watch-folder với file đang sao chép, file thay thế cùng tên và burst nhiều file.
- Test máy RAM thấp, máy không có NVENC và máy có NVENC; encoder GPU chỉ được dùng sau khi capability probe thành công.
- Giữ lại log test và kích thước gói trước khi phát hành installer.

## Cập nhật trong ứng dụng

- Phát hành `release-manifest.json` cùng tệp detached `release-manifest.json.sig` ở cùng HTTPS endpoint.
- Tạo chữ ký RSA-PSS/SHA-256 bằng private key ngoại tuyến: đặt đường dẫn qua `VTMC_UPDATE_SIGNING_KEY` hoặc tham số `-SigningPrivateKeyPath` cho `installer\build_installer.ps1`. Không đưa private key vào repo, gói cài đặt hoặc log.
- Tích hợp public key tương ứng vào `AppUpdateService.TrustedPublisherPublicKeyPem`, sau đó build lại ứng dụng. Kiểm tra test manifest đúng chữ ký và manifest sai chữ ký trước khi phát hành.
- Chỉ cấu hình URL manifest do nhà phát hành kiểm soát. Hiện endpoint và public key chính thức chưa được cung cấp; không phát hành tính năng tự cập nhật cho đến khi hai thông tin này được cấu hình. Manifest không ký sẽ bị ứng dụng từ chối.

## Tiêu chí rollback

Nếu publish thiếu FFmpeg, conversion lỗi hàng loạt hoặc UI không phản hồi trong 5 giây đầu, dừng phát hành và quay về gói ổn định trước đó.
