# VT Media Convert

Ứng dụng WPF cho Windows (.NET 10) chuyển đổi âm thanh, video và ảnh bằng FFmpeg; rip CD âm thanh, chỉnh sửa audio (cắt, waveform, ReplayGain), cắt/ghép video, nâng cấp ảnh bằng AI.

## Chạy từ mã nguồn

1. Cài [.NET 10 SDK](https://dotnet.microsoft.com/download).
2. Đặt `ffmpeg.exe` vào `tools\` (xem `tools\README.md`).
3. `dotnet run --project .\VTMediaConvert.csproj`

```powershell
dotnet test .\Tests\VTMediaConvert.Tests.csproj
.\installer\build_installer.ps1   # cần Inno Setup 6
```

Giao diện và tài liệu bằng tiếng Việt. Hướng dẫn phát hành: `docs\RELEASE_CHECKLIST.md`. Thành phần bên thứ ba: `docs\THIRD_PARTY_NOTICES.md`.

Dự án chưa có giấy phép mã nguồn mở; mặc định mọi quyền được bảo lưu cho tác giả.
