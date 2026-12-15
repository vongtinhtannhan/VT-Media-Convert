# Rà soát VT Media Convert — 2026-09-24

## Tóm tắt

Đã rà soát mã nguồn hiện tại ở `Services/`, `ViewModels/`, `Models/`, giao diện WPF, kiểm thử và pipeline đóng gói. Release build thành công, không có cảnh báo/lỗi; MSTest đạt **57/57**. Bộ test hiện có cả smoke test khởi tạo `MainWindow` trên STA, nhưng không kiểm thử media DVD/Blu-ray thật hoặc thao tác giao diện trên nhiều cấu hình Windows.

Các ưu tiên chính hiện tại là nhận diện/chọn track DVD-Blu-ray chưa đầy đủ, artifact phát hành chưa chứa thay đổi giao diện mới nhất, và đường đọc Blu-ray ISO khi Windows không mount được. Ngoài ra còn các rủi ro về lưu hàng đợi, phục hồi watch-folder và xử lý GIF động.

## Phát hiện cần ưu tiên

### P1 — Giao diện chọn audio/subtitle DVD-Blu-ray chưa phản ánh track thực

`FfprobeService` chỉ lưu trạng thái có/không và metadata của **luồng audio đầu tiên**; nó không tạo danh sách stream có index, ngôn ngữ, tên và codec. `DiscRipService` vì thế chỉ thêm một audio track mẫu kiểu “luồng đầu tiên”. Trong toàn service hiện không có chỗ thêm `SubtitleTracks`, dù giao diện có combobox chọn subtitle. Với chế độ remux, FFmpeg map `0:s?` nên giữ tất cả phụ đề thay vì track người dùng chọn.

**Tác động:** người dùng không thể xác nhận/chọn đúng audio hoặc ngôn ngữ phụ đề; lựa chọn hiển thị có thể không tương ứng dữ liệu được xuất. Đây là lỗi chức năng, không chỉ thiếu nhãn.

**Đề xuất:** lưu đầy đủ stream index toàn cục, loại stream, language/title/codec từ ffprobe; xây model track cho từng title/playlist; dùng cùng selection khi tạo lệnh FFmpeg. Bổ sung fixture ffprobe cho nhiều audio/subtitle stream và test mapping tương ứng.

Vị trí: `Services/FfprobeService.cs` (khoảng dòng 101–123, 184–221), `Services/DiscRipService.cs` (208, 308, 389, 922, 933, 990), `MainWindow.xaml` (combobox khoảng dòng 629–642).

### P1 — Bộ cài và portable 1.0.17 đang cũ hơn source giao diện

Installer được tạo lúc khoảng 14:00, portable ZIP lúc 14:01, và executable trong `publish/portable` lúc 13:58. `MainWindow.xaml` được sửa sau đó khoảng 14:10 để thêm logo và giảm chiều cao thanh tiêu đề. Release build mới chỉ cập nhật `bin/Release`; publish/package chưa chạy lại sau thay đổi này.

**Tác động:** cài từ artifact 1.0.17 hiện có sẽ không nhận thay đổi logo/thanh tiêu đề mới nhất. Source hiện build được, nhưng gói phát hành không đồng bộ với source.

**Đề xuất:** chạy `installer/build_installer.ps1` sau các thay đổi giao diện, kiểm tra file version/hash trong manifest và xác nhận timestamp executable của gói mới hơn source trước khi gửi.

Vị trí: `MainWindow.xaml` dòng 114–122; `dist/installer/VTMediaConvert-Setup-1.0.17-win-x64.exe`; `dist/portable/VTMediaConvert-Portable-1.0.17-win-x64.zip`; `installer/build_installer.ps1`.

### P2 — Blu-ray ISO không có fallback đọc trực tiếp khi Windows mount thất bại

Khi mount ISO không thành công, `ScanDiscSourceAsync` chỉ gọi `ScanDvdIsoDirectAsync`, hàm này dùng FFmpeg `dvdvideo`. Không có fallback tương đương cho Blu-ray ISO; Blu-ray chỉ được đọc sau khi Windows mount ra cấu trúc `BDMV`.

**Tác động:** ISO Blu-ray bị từ chối trên máy/policy không cho mount, dù DVD ISO có đường fallback trực tiếp. Điều này khớp với trường hợp mount ISO Windows thất bại đã gặp trước đây.

**Đề xuất:** báo rõ fallback trực tiếp hiện chỉ hỗ trợ DVD; với Blu-ray, hướng dẫn giải nén/mount bằng quyền phù hợp hoặc triển khai reader hỗ trợ cấu trúc ISO/UDF Blu-ray trực tiếp. Thêm test/fixture cho cả hai loại ISO và tình huống mount bị từ chối.

Vị trí: `Services/DiscRipService.cs` dòng 46–55 và 152–249.

### P2 — Lỗi lưu hàng đợi bị che khỏi giao diện

`ConversionQueueStore.Save` gọi `AtomicWrite`, rồi vẫn trả số lượng item. `AtomicWrite` bắt lỗi, chỉ ghi log và không trả trạng thái thất bại.

**Tác động:** nếu thư mục profile không ghi được, hết dung lượng hoặc file bị khóa, giao diện vẫn có thể hoạt động như thể snapshot đã lưu. Sau khi thoát ứng dụng, hàng đợi có thể không khôi phục được.

**Đề xuất:** trả kết quả thành công/thất bại từ `AtomicWrite`/`Save`, ghi nhận trạng thái “chưa lưu”, và thông báo hoặc cho retry; thêm test đường dẫn không ghi được.

Vị trí: `Services/ConversionQueueStore.cs` dòng 48–49, 88–110.

### P2 — Quét phục hồi watch-folder có thể dừng cả lượt tại thư mục con lỗi quyền

Khi `FileSystemWatcher` báo overflow/lỗi, `OnWatcherError` quét đệ quy bằng `Directory.EnumerateFiles`. Nếu gặp một nhánh không truy cập được, exception thoát khỏi vòng lặp và phần còn lại không được quét.

**Tác động:** các file ở những nhánh tiếp theo có thể bị bỏ lỡ sau overflow; người dùng chỉ thấy thông báo quét phục hồi lỗi.

**Đề xuất:** enumerate theo từng thư mục, bỏ qua/log nhánh inaccessible và tiếp tục; dùng `EnumerationOptions.IgnoreInaccessible` cùng cách skip reparse point nhất quán với import folder; thêm test mô phỏng lỗi một subtree.

Vị trí: `Services/WatchFolderService.cs` dòng 184–207.

## Các giới hạn/rủi ro chức năng khác

### P2 — Chuyển GIF động thành ảnh tĩnh chỉ giữ một frame

`ImageConversionService` nhận `.gif` nhưng lệnh FFmpeg luôn có `-frames:v 1`.

**Tác động:** GIF động thành PNG/JPEG/WebP/BMP/TIFF sẽ mất animation mà không có cảnh báo. Nếu mục tiêu chỉ là trích frame đầu thì hành vi hợp lý, nhưng UI hiện không nói rõ.

**Đề xuất:** ghi rõ “chỉ lấy frame đầu” hoặc hỗ trợ riêng chuyển animation GIF ↔ animated WebP/GIF với giữ thời lượng từng frame.

Vị trí: `Services/ImageConversionService.cs` dòng 9–10, 96.

### P2 — Chuyển Media → MIDI có phạm vi nhận diện đơn âm hẹp

Bộ nhận diện dùng luồng audio đầu tiên, giới hạn 65–1000 Hz và xuất một nốt tại mỗi thời điểm; chưa phân tách hợp âm/nhiều nhạc cụ. Test tích hợp hiện dùng một tone A4 tổng hợp, chưa đánh giá giai điệu thực, tiếng nói, polyphony, video có nhiều audio stream hoặc video không có audio.

**Tác động:** chất lượng nốt có thể thấp với nguồn phức tạp hoặc track đầu không phải track người dùng mong muốn. Hạn chế đơn âm đã được ghi ở UI, nhưng lựa chọn audio stream và chất lượng nhận diện chưa có kiểm thử đại diện.

**Đề xuất:** cho chọn audio stream trước khi chạy; thêm bộ test audio thực/fixture có silence, note onset/offset, vibrato, giọng hát và nhiều stream; xác định tiêu chí chất lượng trước khi quảng bá nhận diện đa âm.

Vị trí: `Services/MidiTranscriptionService.cs` dòng 88, 136–188; `Tests/ConverterTests.cs` các test `MidiTranscription_*` đầu file.

### P3 — Ghép nhiều nguồn tự chuẩn hóa lên cấu hình kênh lớn nhất

`AudioEditService` chọn sample rate tối thiểu 44.1 kHz, số kênh bằng mức lớn nhất trong các đoạn (tối đa 8) và bit depth lớn nhất. Ví dụ ghép stereo với 5.1 sẽ chuẩn hóa các đoạn vào sáu kênh; profile này chưa được người dùng chọn/preview.

**Tác động:** có thể tạo file nhiều kênh bất ngờ hoặc upmix nguồn ít kênh; thiết bị phát mục tiêu có thể không tương thích như mong đợi. Đây là quyết định chuẩn hóa cần được thể hiện rõ, không nhất thiết là lỗi encode.

**Đề xuất:** cho chọn channel layout đầu ra, mặc định stereo hoặc giữ profile nguồn phù hợp; hiển thị thông số normalize trước khi render.

Vị trí: `Services/AudioEditService.cs` dòng 119–122, 133–135.

## Kiến trúc, hiệu năng và bảo trì

- `MainWindow.xaml` khoảng 3,343 dòng và `MainViewModel.cs` khoảng 2,919 dòng. Một số tab đã tách partial, nhưng điều phối queue/import/convert và nhiều trạng thái vẫn tập trung ở một ViewModel; sửa một luồng có thể tác động binding/tab khác. Nên tách theo feature sau khi xử lý lỗi P1/P2.
- Import thư mục hiện chạy enumeration trong `Task.Run`, có giới hạn 25,000 file và bỏ qua inaccessible/reparse point; đây là cải tiến so với báo cáo cũ. Tuy nhiên vẫn materialize tối đa 25,000 đường dẫn trước khi thêm queue, vì vậy thư mục rất lớn vẫn tạo đỉnh RAM và không hiển thị tiến độ scan theo batch.
- Hàng đợi có concurrency giới hạn, pause/resume tiến trình FFmpeg, retry tối đa hai lần và lưu snapshot; cần thêm test pause/resume khi nhiều worker cùng chạy, app shutdown trong lúc paused và lỗi ghi snapshot.
- Pipeline build đã thống nhất qua `installer/build_installer.ps1` và script Inno Setup ở root. Tuy nhiên mức nén `lzma2/max` làm bước đóng gói chậm đáng kể; cân nhắc profile nén cân bằng nếu thời gian build lặp lại là vấn đề.
- Chưa phát hiện điểm injection rõ trong các luồng đã spot-check: tiến trình FFmpeg/PowerShell truyền argument tách biệt, script mount ISO encode base64 và escape literal; updater yêu cầu HTTPS, giới hạn kích thước và xác minh SHA-256. Đây không thay thế security audit toàn diện.

## Kiểm chứng đã chạy

- `dotnet build VTMediaConvert.csproj -c Release --no-restore -m:1 -p:UseSharedCompilation=false`: thành công, 0 warning, 0 error sau thay đổi logo/độ cao.
- `dotnet test Tests/VTMediaConvert.Tests.csproj -c Release --no-restore -m:1 -p:UseSharedCompilation=false`: **57 passed, 0 failed**. Có 3 warning analyzer MSTEST0037 trong test assertions; không ảnh hưởng kết quả test.
- Có WPF smoke test tạo `MainWindow` trên STA và đổi tab video/ảnh, nhưng không xác minh bằng mắt logo có render, DPI scaling, kích thước cửa sổ nhỏ, hay mọi tab/binding.
- Không có đĩa DVD/Blu-ray mẫu trong môi trường nên chưa kiểm thử title/chapter/track, ISO mount trực tiếp trên tài khoản Windows không admin, hoặc chất lượng rip thực tế.

## Thứ tự khuyến nghị xử lý

1. Hoàn thiện mô hình và lựa chọn audio/subtitle track DVD/Blu-ray; test mapping lệnh FFmpeg.
2. Publish lại và đóng gói artifact sau thay đổi logo/chiều cao; xác minh version/hash/timestamp.
3. Quyết định hành vi Blu-ray ISO khi Windows không mount được và thể hiện giới hạn rõ ràng.
4. Báo lỗi lưu hàng đợi ra UI; thêm test phục hồi khi profile không ghi được.
5. Làm rescan watch-folder tiếp tục được qua nhánh không truy cập được.
6. Nêu rõ xử lý GIF động; thêm test audio/video đại diện cho Media → MIDI.
7. Sau các lỗi chức năng, tách ViewModel lớn và đo hiệu năng import/build theo fixture có kiểm soát.
