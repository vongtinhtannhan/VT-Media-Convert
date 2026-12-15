# Báo cáo rà soát toàn diện — VT Media Convert

**Ngày rà soát:** 04/10/2026  
**Phiên bản ứng dụng:** 1.0.18 (theo cấu hình phát hành trong dự án)  
**Phạm vi:** mã nguồn WPF/.NET, xử lý audio/video/DVD/Blu-ray/ảnh/MIDI, hàng đợi, thư mục theo dõi, cập nhật, bố cục giao diện, build và test.  
**Trạng thái:** các phát hiện có thể xử lý trong phạm vi mã nguồn đã được sửa; phần cần khóa/chứng thư nhà phát hành vẫn được giữ tắt theo quyết định an toàn đã thống nhất.

## Kết luận điều hành

Ứng dụng hiện có nền tảng xử lý khá đầy đủ: hàng đợi có lưu/khôi phục, preset, nhận diện luồng media, rip DVD/Blu-ray theo title/chapter, phụ đề văn bản, xử lý ảnh theo lô, theo dõi thư mục, kiểm tra đầu ra và chẩn đoán. Các lỗi đã được xử lý ở những lượt trước như lưu lỗi queue ra giao diện, phục hồi quét thư mục, kiểm tra ảnh 0 byte, nạp ảnh nền và nối lựa chọn phụ đề DVD/Blu-ray **không còn được coi là lỗi đang tồn tại**.

Rà soát ban đầu có các rủi ro dưới đây. Sau triển khai và kiểm thử, các mục P1/P2 trong phần “Phát hiện ban đầu” đã được xử lý trong mã; mục cập nhật chính thức vẫn chưa thể bật khi chưa có public key nhà phát hành.

1. **P1 — Kéo-thả có thể đưa exception chưa xử lý lên WPF Dispatcher**, có nguy cơ làm đóng ứng dụng.
2. **P2 — Cắt/ghép audio có thể báo thành công mà chưa xác minh file đầu ra; đồng thời giữ rò rỉ các đường dẫn được đặt chỗ trong bộ nhớ suốt vòng đời app.**
3. **P2 — Kiểm tra giải mã toàn bộ file sau chuyển đổi bảo vệ độ tin cậy nhưng làm tăng đáng kể tổng thời gian**, nhất là video dài/4K và preset GPU.
4. **P2 tiềm ẩn — Tải manifest/chữ ký cập nhật chưa giới hạn kích thước.** Đường này hiện bị khóa an toàn vì chưa cấu hình public key phát hành; chỉ trở nên khả dụng khi chủ ứng dụng cấp khóa và bật kênh cập nhật.
5. **P3 — Một số hộp thoại/media preview có kích thước cố định; thanh điều khiển và cấu hình dày đặc**, không tối ưu cho màn hình nhỏ, DPI cao hoặc người dùng cần chữ lớn.

## Phạm vi chức năng đã thấy trong mã

- Chuyển đổi audio/video, chọn codec, bitrate/chất lượng, độ phân giải, âm thanh/phụ đề và tăng tốc GPU khi khả dụng.
- Rip DVD/Blu-ray theo title/chapter, xem metadata stream, chọn audio/subtitle; DVD ISO có đường xử lý trực tiếp, Blu-ray dựa trên playlist/stream.
- Hàng đợi, khôi phục trạng thái, retry/điều phối giới hạn, preset nhập/xuất, lịch sử và tác vụ sau chuyển đổi.
- Cắt/ghép audio với waveform, preview, fade/gap và chuẩn hóa âm lượng.
- Chuyển đổi ảnh theo lô, đổi kích thước, chất lượng và EXIF.
- Theo dõi thư mục, phụ đề SRT/ASS và MIDI transcription.
- Preview media, phân tích phổ, kiểm tra đầu ra và xuất chẩn đoán.
- Có cấu trúc dịch vụ cập nhật, nhưng phát hành tự cập nhật chưa được cấu hình/xác minh do thiếu public key chính thức; tải FFmpeg tự động cũng đang tắt theo quyết định an toàn trước đây.

## Cập nhật sau triển khai

- Kéo-thả hiện bắt exception tại event boundary, ghi log và hiện cảnh báo; trạng thái kéo-thả luôn được reset trong `finally`.
- Cắt/ghép audio xác minh file khác 0 byte, ffprobe phải nhận audio stream và thời lượng; reservation được giải phóng và file dở dang được dọn khi thất bại.
- Batch ảnh bắt lỗi theo từng item, đánh dấu lỗi riêng và tiếp tục các ảnh còn lại; hủy vẫn được phân biệt với lỗi.
- Manifest/chữ ký cập nhật được đọc có giới hạn lần lượt 1 MiB và 16 KiB, kiểm tra cả `Content-Length` và số byte stream thực tế. Installer vẫn có giới hạn 2 GiB.
- Chuyển đổi audio/video có tùy chọn “Xác minh sâu”: tắt mặc định sẽ giải mã mẫu 10 giây để giảm thời gian; bật sẽ giải mã toàn bộ. Thiết lập được lưu.
- Timer preview chỉ chạy khi preview mở; dải tab trên cùng có thể cuộn ngang một dòng; modal audio/video thấp hơn để phù hợp vùng hiển thị tối thiểu của app.
- **Chưa cấu hình nguồn update hoặc public key**; app tiếp tục từ chối tải bản cập nhật cho đến khi có khóa phát hành tin cậy ngoài máy chủ tải.
- Kiểm tra cuối: 80/80 test đạt; Release app build 0 warning/0 error. Bộ test phát ra 5 MSTest analyzer warnings cũ ở `Tests/ConverterTests.cs`, không phải warning của app và không làm test thất bại.

## Phát hiện ban đầu và cách xử lý

### P1 — Ngoại lệ từ kéo-thả có thể thoát khỏi event handler

`MainWindow.xaml.cs:128-149` khai báo `Window_Drop` là `async void`, sau đó gọi các luồng nạp ảnh/audio hoặc `ProcessImportedPathsAsync` mà không có `try/catch` tại event handler. `async void` là cần thiết cho WPF event, nhưng exception sau `await` không thể được caller await/catch. Bộ xử lý Dispatcher toàn cục hiện ghi log rồi đặt `Handled = false` (`App.xaml.cs:43-47`), tức vẫn cho WPF kết thúc ứng dụng.

**Tác động:** file hỏng, quyền truy cập thư mục, lỗi metadata/waveform hoặc lỗi bất ngờ ở bất kỳ nhánh nhập nào có thể biến thao tác kéo-thả thành lỗi fatal thay vì thông báo theo từng file.

**Đã xử lý:** bọc thân handler, ghi log/thông báo không fatal, bỏ qua cancellation như thao tác bình thường và reset `IsDraggingOver` trong `finally`.

### P2 — Audio editor báo hoàn tất mà chưa kiểm chứng đầu ra và không giải phóng reservation

- `Services/AudioEditService.cs:45-79`: `TrimAsync` đặt chỗ tên file bằng `Reserve`, chạy FFmpeg rồi trả đường dẫn; chưa xác nhận file tồn tại, có kích thước > 0 hoặc probe phát được; không gọi `PathExtensions.ReleaseReservedFilePath`.
- `Services/AudioEditService.cs:189-213`: `RenderAsync` cũng đặt chỗ tên output tại dòng 195, nhưng `finally` chỉ xóa thư mục tạm; không giải phóng reservation và không xác minh file cuối.
- `ViewModels/MainViewModel.AudioEditor.cs:304-317` và `506-519`: UI xem mọi lần service trả về là thành công và hiển thị dialog “thành công”.
- Tập reservation tĩnh nằm tại `Services/FfmpegAudioConverterService.cs:945-972`. Vì reservation không được giải phóng, mỗi tác vụ cắt/ghép tích lũy một entry cho đến khi đóng app. Chuyển đổi lặp cùng tên có thể tiếp tục chọn hậu tố cao dù file cũ đã bị xóa.

**Tác động:** trạng thái “thành công” không có bằng chứng xác thực; lỗi hiếm ở output hoặc đường chạy thay đổi có thể để lại file rỗng/thiếu. Ngoài ra có tăng bộ nhớ nhỏ theo số tác vụ và tên file bị bỏ qua ngoài ý muốn.

**Đã xử lý:** `TrimAsync`/`RenderAsync` luôn giải phóng reservation, dọn output dở dang khi fail/cancel và chỉ trả thành công sau kiểm tra kích thước, audio stream và duration.

### P2 — Xác minh media đầy đủ có thể làm chậm mạnh sau encode

`Services/FfmpegAudioConverterService.cs:233-238` yêu cầu output khác 0 byte, qua kiểm tra container, sau đó gọi `VerifyOutputDecodesAsync`. Các đối số ở `:838-850` đọc và giải mã toàn bộ audio hoặc video tới `NUL`; timeout được đặt bằng tối đa 10 lần thời lượng nguồn, trần 12 giờ (`:853-856`).

**Tác động:** đây là kiểm tra mạnh và đã giúp bắt lỗi file không phát được, nhưng thực tế thêm một lượt decode toàn bộ sau khi encoder đã làm xong. Với video dài, 4K, AV1 hoặc máy yếu, tổng thời gian có thể tăng đáng kể và làm GPU chờ CPU decode. Đây là trade-off hiệu năng, không phải xác minh sai.

**Đã xử lý:** có chế độ mặc định giải mã mẫu 10 giây (đầu hoặc gần giữa tùy thời lượng) và checkbox “Xác minh sâu” để giữ kiểm tra toàn bộ. Checkbox được lưu trong user settings. Mức quick vẫn không bảo đảm phát hiện lỗi nằm ngoài đoạn mẫu; với file quan trọng, bật xác minh sâu.

### P2 tiềm ẩn — Nội dung manifest/chữ ký cập nhật đọc toàn bộ vào RAM không có giới hạn

`Services/AppUpdateService.cs:32-40` gọi `ReadAsByteArrayAsync` cho manifest và `ReadAsStringAsync` cho chữ ký mà không giới hạn content length hay số byte đọc. Installer đã có giới hạn 2 GiB và tải theo stream (`:67-89`), nên hai response nhỏ đáng lẽ cũng nên được giới hạn.

**Điều kiện/tác động:** hiện ứng dụng chủ động từ chối update khi chưa có public key tích hợp (`:13-14`, `:29-30`), vì vậy không nên bật kênh update cho đến khi có nguồn chính thức và khóa tin cậy. Khi cấu hình trong tương lai, endpoint lỗi hoặc bị chiếm quyền có thể trả manifest/chữ ký cực lớn, gây tiêu thụ RAM.

**Đã xử lý phần mã:** giới hạn manifest 1 MiB và chữ ký 16 KiB với kiểm tra header lẫn stream. **Còn phụ thuộc nhà phát hành:** URL chính thức và public key chưa có; cơ chế tải vẫn khóa, không nới lỏng xác minh.

### P2/P3 — Lỗi bất ngờ trong xử lý ảnh có thể kết thúc cả batch mà không đánh dấu file lỗi

`ViewModels/MainViewModel.Images.cs:168-196` chạy nhiều `ConvertOneAsync` qua `Task.WhenAll`. Mỗi worker chỉ tăng bộ đếm sau khi service trả về; lỗi bất ngờ thoát khỏi worker sẽ khiến `WhenAll` fault trước trạng thái tổng kết bình thường. Catch hiện chỉ xử lý hủy (`:188-191`), còn `finally` chỉ hạ `IsImageConverting`.

`ImageConversionService` có cơ chế bắt lỗi ở mức service, nên đây không phải đường lỗi thông thường; tuy vậy lỗi I/O/permission hoặc lỗi phát sinh trước `try` bên trong service vẫn có thể làm cả lượt dừng đột ngột.

**Đã xử lý:** lỗi bất ngờ được ghi trạng thái/error message trên ảnh tương ứng, log riêng và tiếp tục các worker khác; cancellation không bị đổi thành lỗi.

## Tốc độ và độ ổn định

### Điểm đang làm tốt

- Nạp ảnh thư mục đã chuyển enumeration sang `Task.Run`, có nạp theo batch 256 và `Task.Yield` để nhường UI (`MainViewModel.Images.cs:61-83`).
- Xử lý ảnh và queue giới hạn số worker thay vì bung không giới hạn.
- Watch-folder recovery bắt lỗi theo nhánh/thư mục con, giảm nguy cơ một thư mục không đủ quyền chặn cả lượt.
- Ffprobe/FFmpeg có timeout và hủy tiến trình ở các đường chính; file ảnh/video thông thường được kiểm tra khác 0 byte.
- Không tạo `HttpClient` mới theo mỗi request trong mã nguồn; service update giữ một client.

### Cơ hội tối ưu có tác động

1. **Cho phép cấu hình mức xác minh sau encode** — cơ hội lớn nhất để giảm thời gian chờ (xem phát hiện P2 phía trên); đo bằng bộ video đại diện trước khi chọn mặc định.
2. **Ngủ timer preview khi preview đóng hoặc dừng** — `MainWindow.xaml.cs:38-40` tạo timer 250 ms chạy suốt vòng đời, mỗi tick cập nhật seek/time dù không phát. Tác động nhỏ trên máy khỏe nhưng không cần thiết; start khi mở preview, stop khi đóng.
3. **Ảnh lớn** — cách nạp theo lô hiện ổn, nhưng giữ toàn bộ danh sách ứng viên trong RAM (`:69-73`). Với thư mục cực lớn, cân nhắc producer/consumer có giới hạn, virtualize danh sách và hỗ trợ cancellation. Worker conversion đã có giới hạn 1–4.
4. **Cold start regex** — 14 regex khai báo `RegexOptions.Compiled`, không có `GeneratedRegex`. Chỉ đáng ưu tiên nếu profiler cho thấy thời gian khởi động/regex là vấn đề; source scan không chứng minh đây là bottleneck.
5. **Không tối ưu LINQ theo số đếm đơn thuần:** có 66 lời gọi `.Select/.Where/.Cast/.Take/.Aggregate` trên 47 file app; phần lớn nằm ở thao tác theo lô/cold path. Cần đo profiler trước khi thay bằng vòng lặp.

## Giao diện và khả năng sử dụng

- Cửa sổ đặt kích thước tối thiểu 980×650, khởi chạy maximized (`MainWindow.xaml:13-19`). Cột cấu hình trái có giới hạn rộng tối đa 450 và cuộn dọc (`:257-263`), bố cục chính hợp lý với desktop nhưng không co giãn tốt khi độ phân giải thấp hoặc scale Windows lớn.
- Một số modal có kích thước cố định, ví dụ audio editor rộng 880 (`MainWindow.xaml:3453`) và video preview 980×640 (`:3616`). Ở cửa sổ nhỏ chúng có thể chiếm hết vùng nhìn hoặc cắt điều khiển.
- Toolbar phía trên có nhiều tab, điều khiển GPU/CPU và nhóm nút thao tác; khi cửa sổ hẹp, các nút dễ dồn/ẩn. Nên ưu tiên hành động chính, gom hành động phụ vào menu “Thêm”, và cho tab cuộn/thu gọn có tooltip thay vì thu nhỏ chữ.
- Sidebar có thể ẩn/hiện toàn app; tiếp tục lưu trạng thái đó và giữ nút/tooltip rõ ràng khi icon-only.
- Danh sách hàng đợi có thể chứa nhiều cột thông tin. Nên bật virtualization thống nhất, cho ẩn/đổi thứ tự cột và giữ trạng thái chọn/scroll khi cập nhật tiến độ.
- Tăng khả năng tiếp cận: kiểm tra tương phản chữ màu xám trên nền tối, focus ring bàn phím, tab order, tooltip cho icon-only và DPI 125–200%. ComboBox/dropdown cần foreground/background đồng bộ theo theme (lịch sử đã từng có chữ quá nhạt).
- Cân nhắc giao diện “cơ bản / nâng cao”: mặc định chỉ hiện preset, output và hành động; codec, bitrate, sample rate, subtitle mapping và filter nằm trong panel nâng cao.

## Các giới hạn sản phẩm cần ghi rõ, không xem là lỗi đã xác nhận

- Cập nhật ứng dụng: chưa có URL nguồn phát hành chính thức/public key tin cậy; tính năng bị khóa an toàn theo lựa chọn trước đây. Không được dùng checksum cùng máy chủ làm bằng chứng xác thực nhà phát hành.
- Tải FFmpeg tự động: đang tắt vì chưa có chữ ký nhà phát hành độc lập; hướng dẫn cài thủ công là hành vi có chủ đích.
- Preview dựa vào LibVLC/codec cài kèm và có thể không tương đương khả năng phát mọi định dạng trên mọi máy.
- Nhận dạng MIDI từ audio là suy luận tín hiệu, không thể bảo đảm tái tạo chính xác bản phối/đa nhạc cụ như MIDI gốc.
- Không có bộ test media tích hợp kiểm tra thực tế trên nhiều đĩa/ISO, GPU và bộ codec của Windows; test đơn vị đạt không thay cho kiểm thử thiết bị.

## Việc cũ đã được đối chiếu là đã xử lý

- Lựa chọn phụ đề DVD/BD đã có danh sách và map vào lệnh rip: `Services/DiscRipService.cs:432-449`, `:964-967`, `:1033-1037`.
- Kiểm tra file output video/audio khác 0 byte và khả năng giải mã đã có: `Services/FfmpegAudioConverterService.cs:233-238`.
- Xác minh metadata đầu ra có kiểm tra stream bắt buộc, subtitle được yêu cầu, duration và chapter MKV: `ViewModels/MainViewModel.cs:2683-2729`.
- Các vấn đề queue save, phục hồi watch-folder, ảnh zero-byte và nạp ảnh nền từng nêu trước đó đã có đường xử lý hiện hành; không thấy bằng chứng để liệt kê lại như lỗi mở.

## Phân tích tĩnh hiệu năng — số đếm định hướng, không phải lỗi tự động

Phạm vi scan: 47 file `.cs` của app, loại trừ test, `bin`, `obj`, `publish`, `dist`.

| Mẫu kiểm tra | Số lượng | Nhận định |
|---|---:|---|
| Tổng dòng C# app | 11.935 | Dự án đủ lớn để cần profiling/kiểm thử luồng chính |
| `async void` | 1 | WPF event handler kéo-thả; cần catch tại event boundary |
| `new HttpClient(...)` | 0 | Tốt: không thấy tạo client theo request |
| `RegexOptions.Compiled` | 14 | Xem xét source-generated nếu cold start là vấn đề đo được |
| `GeneratedRegex` | 0 | Không phải lỗi; chỉ là phương án giảm overhead khởi tạo |
| LINQ `.Select/.Where/.Cast/.Take/.Aggregate` | 66 | Không kết luận chậm nếu chưa profile |
| `new JsonSerializerOptions` | 3 | Có thể tái sử dụng nếu nằm trong đường gọi nóng; cần xem call frequency |
| `.ToLower()` / `.ToUpper()` | 4 | Kiểm tra từng nơi; dùng `OrdinalIgnoreCase`/`ToLowerInvariant` nếu xử lý identifier |
| `StartsWith/EndsWith` literal không nêu comparison (scan regex đơn giản) | 1 | Xem xét ordinal cho extension/token; kiểm tra ngữ cảnh thủ công |
| `.Contains("literal")` | 30 | Bộ đếm gồm cả collection/string; không đủ để kết luận cần sửa |

### Checklist tái tạo scan

PowerShell từ thư mục gốc dự án (lọc test/build outputs như ở trên):

```powershell
$src = Get-ChildItem -Recurse -File -Filter *.cs |
  Where-Object { $_.FullName -notmatch '\\(bin|obj|publish|dist)\\' -and $_.FullName -notmatch '\\Tests\\' }
$text = ($src | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n"
[regex]::Matches($text, 'async\s+void\s+\w+').Count
[regex]::Matches($text, 'new\s+HttpClient\s*\(').Count
[regex]::Matches($text, 'RegexOptions\.Compiled').Count
[regex]::Matches($text, 'GeneratedRegex').Count
[regex]::Matches($text, '\.(Select|Where|Cast|Take|Aggregate)\s*\(').Count
```

Đây là scan định hướng; quy tắc regex không hiểu đầy đủ kiểu dữ liệu/ngữ cảnh. Các kết quả LINQ, `Contains`, regex hoặc serializer phải được profile hoặc kiểm tra call site trước khi sửa.

## Trạng thái kế hoạch sau triển khai

1. **Đã xong:** exception kéo-thả có cảnh báo không fatal.
2. **Đã xong:** xác minh output audio và cleanup reservation/partial file.
3. **Đã xong:** quick/deep verification, lưu lựa chọn, timer preview theo trạng thái.
4. **Đã xong phần hardening:** giới hạn manifest/chữ ký; **chưa bật update** cho tới khi có nguồn chính thức và public key.
5. **Đã xong:** lỗi ảnh được cách ly theo item để các worker khác tiếp tục.
6. **Đã làm cơ bản:** thanh tab cuộn một dòng, modal gọn hơn. Còn kiểm thử DPI/font lớn, focus bàn phím và ảo hóa danh sách trên màn hình/queue lớn.
7. **Còn cần thiết bị thật:** kiểm thử ISO/DVD/BD, subtitle bitmap/text, file dài/lớn, ổ đĩa hết quyền/dung lượng, GPU và benchmark quick vs deep trên máy cấu hình khác nhau.

## Xác minh lượt rà soát

```text
dotnet test Tests\VTMediaConvert.Tests.csproj -c Release --no-restore
Passed: 80, Failed: 0, Skipped: 0

dotnet build VTMediaConvert.csproj -c Release --no-restore [intermediate output cô lập trong %TEMP%]
Build succeeded: 0 Warning(s), 0 Error(s)
```

Test đạt 80/80; xuất hiện 5 MSTest analyzer warnings có sẵn trong `Tests/ConverterTests.cs`. App Release build độc lập không warning/error. Do output `obj` mặc định bị khóa bởi tiến trình khác trên máy, test/build dùng intermediate cô lập tạm thời trong `%TEMP%`; cấu hình tạm đã được gỡ sau khi chạy. Chưa chạy chuyển đổi media end-to-end trên đĩa thật trong lượt này. `git status` không khả dụng vì thư mục hiện tại không được Git nhận diện là repository; các file mã nguồn và test được sửa trong lượt xử lý này.
