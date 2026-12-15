# Kết quả sửa lỗi VT Media Convert — 26/10/2026

Đã sửa cả **7 lỗi F01–F07** trong báo cáo phân tích. Đã thêm **16 trường hợp kiểm thử hồi quy**, chạy toàn bộ bộ test hiện có và mới: **Passed: 97, Failed: 0, Skipped: 0**.

## Các thay đổi

| Lỗi | Cách sửa | Kiểm chứng |
| --- | --- | --- |
| F01 — Remux mã hóa lại | Nhánh video đọc `IsStreamCopy`, dùng `copy` cho cả hình/tiếng, bỏ tùy chọn bitrate/filter mã hóa; giữ mapping track/chapter/phụ đề. Chỉ dò GPU khi thực sự cần mã hóa video. | Kiểm tra lệnh hàng đợi và chuyển đổi MKV thực: nguồn MPEG-4 + PCM 24-bit vẫn giữ codec sau remux. |
| F02 — WAV Original giảm bit depth | Chọn codec WAV tường minh từ thông tin track nguồn; phân biệt PCM integer và float. Nâng parser fallback FFmpeg để lấy đúng bit depth khi không có ffprobe. | Xuất thật WAV 16/24/32-bit integer và 32-bit float; xác minh codec và bit depth đầu ra. |
| F03 — Cắt WAV giảm bit depth | Luồng cắt đọc thông tin nguồn rồi truyền precision/codec vào bộ chọn encoder dùng chung. | Cắt thật cả bốn loại WAV nói trên, xác minh codec và bit depth. |
| F04 — Bỏ qua track audio | Dùng chung ưu tiên track: item → preset → track đầu; map tường minh cho cả encode và stream copy. Track được chọn tường minh không còn bị bỏ qua bằng optional map trong nhánh video. | Xuất nguồn hai track khác tần số, so sánh hash dữ liệu PCM đầu ra với track thứ hai, cho cả encode/copy. |
| F05 — Không dùng kết quả loudness hai lượt | Đọc JSON bằng `System.Text.Json` và invariant culture; dùng chung input/track/segment/filter giữa hai lượt. Cắt mẫu trước lookahead để chỉ đo đoạn được chọn; truyền metric vào lượt hai. | Kiểm tra parser với culture Việt Nam, dữ liệu thiếu/không hữu hạn; đo track thực và chạy lệnh lượt hai. |
| F06 — Không bỏ metadata | Khi bỏ chọn, thêm `-map_metadata -1` và `-map_metadata:s -1` trước các nhánh xuất, bao gồm stream copy/video. | Chuyển đổi FLAC thật với bật/tắt tùy chọn, đọc lại title. |
| F07 — Không tạo thư mục con | Tạo thư mục cha của đường dẫn xuất đầy đủ; giữ thư mục con khi đổi tên chống trùng; từ chối đường dẫn thoát khỏi thư mục xuất. | Chuyển đổi thật vào Artist/Album mới; kiểm tra reservation trùng tên và đường dẫn `../`. |

Kiểm thử media thật còn phát hiện trường hợp FFmpeg 9 đưa một khung lớn từ loudnorm vào FLAC khi đoạn rất ngắn. Đã thêm `asetnsamples=n=4096:p=0` sau chuẩn hóa để chia khung mà không chèn đệm hay thay đổi mẫu âm thanh. Trường hợp này được kiểm chứng trong test loudness thực.

## Các file mã nguồn

- `Services/FfmpegAudioConverterService.cs`: remux, track, WAV, loudness, metadata và đường dẫn đầu ra.
- `Services/AudioEditService.cs`: giữ precision khi cắt WAV.
- `Services/PcmAudioEncoding.cs`: chọn codec WAV dùng chung.
- `Services/FfprobeService.cs`: nhận diện bit depth từng track và precision/channel của parser FFmpeg dự phòng.
- `Tests/ConversionBugFixTests.cs`: 16 trường hợp hồi quy.
- `Tests/ConverterTests.cs`: cập nhật hai kỳ vọng mapping video khi người dùng chọn track tường minh.

## Lệnh kiểm thử và kết quả

```powershell
dotnet test Tests/VTMediaConvert.Tests.csproj --no-restore --verbosity minimal --logger 'trx;LogFileName=fixes.trx' --results-directory Tests/TestResults/VerifiedFixes
```

```text
Passed: 97, Failed: 0, Skipped: 0
Total: 97
```

Log máy đọc được: `Tests/TestResults/VerifiedFixes/fixes.trx`.

Build Release đã hoàn tất bằng `dotnet build VTMediaConvert.csproj -c Release --no-restore --verbosity minimal`: **0 lỗi**, 2 cảnh báo `NU1900`. File chạy mới nằm ở `bin/Release/net10.0-windows/VTMediaConvert.exe`; `Run-App.bat` hiện trỏ vào file này.

Lần chạy trong sandbox ban đầu không thể kết nối socket localhost của testhost, log xác định `SocketException (10013)`. Lượt chạy thành công sử dụng cùng runner và bộ test ngoài sandbox; không sửa cấu hình test hay nâng package để né lỗi môi trường.

NuGet vẫn cảnh báo `NU1900` do không truy cập được nguồn dữ liệu lỗ hổng, và các cảnh báo analyzer MSTest về assertion ở những test cũ có thể xuất hiện khi biên dịch lại. Đây không phải kết quả test thất bại.

## Giới hạn kiểm chứng

Các bài kiểm tra dùng media tổng hợp mới với FFmpeg đi kèm. Chưa kiểm tra đĩa DVD/Blu-ray vật lý hay mọi tổ hợp GPU/container. Stream copy vẫn yêu cầu codec nguồn tương thích container; các trường hợp không tương thích sẽ báo lỗi FFmpeg thay vì âm thầm chuyển sang nén lại.

## Gói cài đặt và Portable

Đã publish bản self-contained `win-x64` mới và tạo:

- Installer: `dist/installer/VTMediaConvert-Setup-1.0.18-win-x64.exe` (136,638,099 byte).
- Portable ZIP: `dist/portable/VTMediaConvert-Portable-1.0.18-win-x64.zip` (205,504,958 byte).
- Manifest SHA-256: `dist/release-manifest.json`.

Installer có trang chọn cài đặt đầy đủ hoặc Portable. Trang hoàn tất cho phép chọn mở hướng dẫn và khởi chạy ứng dụng. Có thể chạy `installer/build_installer.ps1` để đóng gói lại; script đã bổ sung đường dẫn tìm `ISCC.exe` dưới hồ sơ người dùng khi `LOCALAPPDATA` không được thiết lập.
