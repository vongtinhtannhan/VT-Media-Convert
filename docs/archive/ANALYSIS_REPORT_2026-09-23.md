# Báo cáo rà soát VT Media Convert

Ngày rà soát: 2026-09-23  
Phạm vi: source hiện tại trong `ViewModels/`, `Services/`, `Models/`, `MainWindow.xaml`, cấu hình project/installer, tài liệu và test hiện có.  
Phương pháp: rà soát tĩnh mã nguồn và đối chiếu luồng xử lý. Sau rà soát, đã chạy Release build, portable publish và Inno Setup; chưa chạy automated tests hoặc kiểm thử giao diện.

## Tóm tắt

Ứng dụng đã có nền tảng chức năng rộng: chuyển đổi audio/video, rip DVD/Blu-ray, watch-folder, ảnh, cắt/ghép audio, phân tích audio và FFmpeg tích hợp. So với các báo cáo cũ, source hiện đã có `FfprobeService`, `FfmpegLocator`, cache watch-folder có TTL/giới hạn, điều phối import watch-folder và fallback GPU theo capability. Vì vậy một số finding cũ đã được xử lý.

Rà soát hiện tại tìm thấy ba vấn đề nên ưu tiên sửa trước đợt phát hành tiếp theo:

1. Script build installer trong `installer/` vẫn tạo bản 1.0.0 từ `publish/win-x64`, trong khi script ở thư mục gốc hiện là 1.0.3 và lấy `publish/portable`. Đây là đường dẫn dễ tạo nhầm gói cài đặt cũ.
2. Ghép audio chuyển mọi đoạn nguồn thành WAV PCM 16-bit, 44.1 kHz, stereo trước khi encode. Nguồn Hi-Res/24-bit/multichannel bị hạ chất lượng ngay cả khi đầu ra là FLAC hoặc WAV.
3. Chọn VP9 vẫn có thể sử dụng encoder GPU sau khi người dùng tắt tăng tốc GPU.

Ngoài ra, quét thư mục lớn có thể làm chậm UI và dùng nhiều RAM; lỗi của watch-folder có thể khiến file bị bỏ qua đến hết TTL cache; hệ thống hiện chưa có smoke test tự động khởi tạo WPF và kiểm tra binding. Các điểm này cần xử lý hoặc kiểm chứng trước khi coi bản phát hành là ổn định trên nhiều cấu hình máy.

## Mức độ

- **P1 — cần xử lý trước phát hành:** có thể phát hành nhầm gói hoặc làm sai chất lượng/thiết lập người dùng.
- **P2 — nên xử lý sớm:** có thể làm giảm độ ổn định, phản hồi hoặc gây mất tác vụ trong điều kiện cụ thể.
- **P3 — cải tiến:** giới hạn bảo trì, quan sát lỗi hoặc trải nghiệm.

## Findings còn tồn tại

### P1 — Hai quy trình đóng gói có cấu hình khác nhau

`VTMediaConvert.iss` ở root đang dùng version 1.0.3 và lấy `publish\portable\*`. Trong khi đó `installer\VTMediaConvert.iss` vẫn đặt version 1.0.0, lấy thư mục publish khác; `installer\build_installer.ps1` publish vào `publish\win-x64` rồi gọi script thứ hai. Chạy script build chuẩn có thể tạo installer cũ dù thư mục portable mới hơn.

**Tác động:** khó biết gói nào là gói phát hành chính thức; nguy cơ lặp lại việc phát hành bản cũ đã gặp ở lần build trước.

**Đề xuất:** chọn một script `.iss` làm nguồn duy nhất; để script build publish vào đúng thư mục đó, dừng ngay khi publish/compile lỗi, kiểm tra version và timestamp executable trong gói, rồi đặt artifact vào một thư mục phát hành duy nhất. Thêm bước kiểm tra SHA-256 và manifest version cho gói.

### P1 — Ghép audio hạ mọi nguồn về 44.1 kHz / PCM 16-bit / stereo

Trong `Services/AudioEditService.cs`, mỗi đoạn ghép được render tạm bằng `-c:a pcm_s16le -ar 44100 -ac 2`. Bước này xảy ra trước bước encode cuối, vì vậy FLAC/WAV đầu ra không thể giữ lại thông tin đã bị loại bỏ.

**Tác động:** file 96/192 kHz, 24-bit, mono hoặc surround bị resample, giảm bit depth hoặc đổi kênh khi ghép. Điều này trái với kỳ vọng của người dùng chọn FLAC/WAV và có thể làm giảm chất lượng rõ rệt với nguồn Hi-Res.

**Đề xuất:** probe sample rate, channel layout và bit depth của từng đoạn; chọn cấu hình trung gian lossless có chất lượng đủ cao hoặc dùng filter graph để resample có chủ đích theo lựa chọn đầu ra. Nếu đầu vào khác thông số, hiển thị rõ cấu hình chuẩn hóa trước khi xuất. Thêm test audio mẫu để so sánh thông số đầu ra.

### P1 — VP9 không tôn trọng tùy chọn tắt GPU

Trong `Services/FfmpegAudioConverterService.cs`, nhánh chọn codec cho `OutputVideoCodec.VP9` lấy `gpuCaps?.Vp9Encoder` trực tiếp, không kiểm tra `preset.UseGpuAcceleration`. Những codec GPU khác có kiểm tra tùy chọn này.

**Tác động:** khi người dùng chọn VP9 và tắt GPU, app vẫn có thể chọn encoder phần cứng nếu capability probe tìm thấy encoder. Kết quả không tuân theo cài đặt người dùng; chất lượng/tốc độ cũng có thể khác với VP9 software.

**Đề xuất:** chỉ lấy `Vp9Encoder` khi `UseGpuAcceleration == true` và encoder đã được kiểm chứng; nếu không, dùng `libvpx-vp9`. Bổ sung test cho cả bật/tắt GPU.

### P2 — Quét thư mục lớn vẫn materialize toàn bộ danh sách trên luồng gọi UI

`ProcessImportedPathsAsync` trong `ViewModels/MainViewModel.cs` gọi `Directory.EnumerateFiles(...).ToList()` trước khi đến đoạn xử lý bất đồng bộ metadata. Khi command được gọi từ UI, đoạn quét/đọc danh sách này chạy đồng bộ trên UI thread.

**Tác động:** thư mục lớn, ổ chậm hoặc mạng có thể làm cửa sổ đứng trong lúc quét; danh sách hàng trăm nghìn file chiếm RAM trước khi người dùng có thể hủy.

**Đề xuất:** chuyển scan sang `Task.Run`/async iterator, nạp theo batch, hỗ trợ hủy, giới hạn số file và cập nhật tiến độ scan riêng. Bỏ qua thư mục không truy cập được theo từng nhánh thay vì để một lỗi dừng toàn lượt quét.

### P2 — Watch-folder không có đường phục hồi rõ ràng khi file chưa sẵn sàng hoặc import lỗi

`WatchFolderService` chỉ xử lý `Created` và `Renamed`, đợi file mở độc quyền tối đa 20 giây rồi ghi fingerprint vào cache TTL 30 phút, capacity 4096. Cache được đánh dấu trước khi subscriber hoàn tất import. Lỗi từ coordinator hiện chỉ được ghi `Debug.WriteLine` trong `MainViewModel`.

**Tác động:** file copy lâu hơn 20 giây hoặc lỗi tạm thời khi đọc/convert có thể không được thử lại; fingerprint còn trong cache tới khi hết TTL. Watcher cũng chưa lắng nghe sự kiện lỗi/buffer overflow để báo rằng có file có thể bị bỏ lỡ.

**Đề xuất:** thêm hàng đợi retry có backoff và trạng thái cho từng file; chỉ đánh dấu thành công sau khi import được nhận; lắng nghe `FileSystemWatcher.Error` và thực hiện rescan thư mục khi buffer overflow. Cho phép người dùng xem log, retry hoặc mở thư mục đầu vào.

### P2 — Chưa có kiểm thử khởi tạo WPF và binding XAML

Hiện có 30 bài test MSTest, tập trung vào service, argument FFmpeg, model và cache. Chưa thấy test khởi tạo `MainWindow`/nạp XAML hoặc smoke test portable. Lỗi gần đây với `ProgressBar.Value` và thuộc tính chỉ đọc `ActiveTabProgress` chỉ bộc lộ khi chạy app, không được build/test hiện tại phát hiện.

**Tác động:** binding TwoWay sai mode, command không tồn tại, resource XAML hoặc đường dẫn icon sai có thể lọt qua build/test rồi làm app lỗi lúc khởi động hoặc khi chuyển tab.

**Đề xuất:** thêm test STA tạo `MainWindow` và kiểm tra XAML load không ném exception; bật trace/log cho binding error trong cấu hình test; tạo smoke test chạy portable trong môi trường sạch và xác nhận cửa sổ hoạt động trên sáu tab.

### P2 — Kiểm tra dung lượng chỉ là ước tính thô và chưa áp dụng cho mọi tab

`TryPrepareOutputDirectory` ước tính dung lượng cần bằng tổng dung lượng file nguồn cộng 100 MB. Kích thước đầu ra thực tế có thể nhỏ hơn nhiều hoặc lớn hơn nguồn, tùy codec, bitrate, độ phân giải và PCM. Luồng ảnh/cắt/ghép có cách kiểm tra khác hoặc không dùng cùng preflight.

**Tác động:** có thể từ chối chuyển đổi khi vẫn đủ chỗ hoặc cho chạy khi sắp hết dung lượng; lỗi chỉ xuất hiện giữa batch sau khi đã tạo một phần output.

**Đề xuất:** ước tính theo loại tác vụ và bitrate/độ dài; hiển thị estimate là gần đúng; kiểm tra dung lượng định kỳ trong batch và giữ lại file hoàn chỉnh, dọn file tạm khi thiếu chỗ.

### P3 — Reservation đường dẫn ảnh giữ entry suốt vòng đời tiến trình

`ImageConversionService` dùng static `ReservedImagePaths` để tránh đụng tên, nhưng không thấy giải phóng reservation sau khi tác vụ kết thúc. Khác với converter audio có `ReleaseReservedFilePath`.

**Tác động:** app chạy lâu và xử lý nhiều ảnh/thư mục có thể tích lũy các đường dẫn đã dùng trong bộ nhớ; cùng một path đã bị reserve vẫn bị xem là bận dù tác vụ trước đã xong.

**Đề xuất:** giải phóng reservation trong `finally`; thêm test lặp nhiều lượt với cùng thư mục và xác nhận không tăng số entry sau tác vụ.

### P3 — Dispatcher exception handler ghi log rồi tiếp tục chạy app

`App.xaml.cs` đặt `args.Handled = true` cho mọi `DispatcherUnhandledException`, sau khi ghi `dispatcher-error.log`.

**Tác động:** tránh hộp thoại lặp, nhưng một lỗi không được xử lý có thể để UI tiếp tục trong trạng thái một phần hoặc sai dữ liệu. Log hiện được ghi đè mỗi lần vì dùng `WriteAllText`.

**Đề xuất:** phân biệt lỗi có thể phục hồi với lỗi trạng thái nghiêm trọng; với lỗi nghiêm trọng, hiển thị thông báo có mã lỗi và đóng app an toàn; ghi log append/rotating, kèm phiên bản app và dấu thời gian. Không đặt `Handled=true` mặc định cho mọi lỗi nếu chưa phục hồi trạng thái.

### P3 — Tải FFmpeg tự động (đã vô hiệu hóa an toàn)

Tải và cài FFmpeg tự động hiện bị tắt fail-closed vì checksum được lấy cùng máy chủ với gói tải xuống, chưa có khóa công khai hoặc manifest chữ ký độc lập để xác thực nhà phát hành. Dịch vụ không gọi mạng hay ghi file; giao diện hướng dẫn cài đặt thủ công từ nguồn chính thức, trong thư mục `tools` hoặc qua `PATH`.

**Điều kiện mở lại:** chỉ bật sau khi cấu hình được cơ chế xác thực chữ ký nhà phát hành từ khóa/kênh đáng tin cậy.

**Đề xuất:** pin phiên bản hoặc manifest phát hành, xác minh SHA-256 qua kênh tin cậy, lưu version build vào UI/log. Với gói portable đã kèm FFmpeg, giữ downloader như lựa chọn phục hồi có thông báo nguồn và phiên bản.

## Đánh giá theo nhóm chức năng

| Nhóm | Đánh giá hiện tại | Điểm cần bổ sung |
|---|---|---|
| Audio convert | Có preset, metadata, SoXR/dither, loudness, CUE/DSD và hủy FFmpeg. | Test round-trip metadata trên mọi container; xác minh output bit depth/sample rate và hành vi khi source không có duration. |
| Video convert | Có codec/container/resolution, CRF/bitrate, audio bitrate và capability GPU. | Sửa VP9 toggle; test encoder theo GPU thật, HDR/color metadata, nhiều audio/subtitle stream. |
| DVD/Blu-ray | Scan cấu trúc/title, remux/transcode/audio extraction, chọn track. | Kiểm thử ISO mount trên user tiêu chuẩn và Windows policy; kiểm chứng subtitle/container tương thích; cho phép hủy scan. |
| Watch-folder | Có TTL, capacity và coordinator để serialize burst. | Retry, watcher overflow/rescan, trạng thái/lịch sử theo file và hỗ trợ ghi vào mạng/ổ ngoài. |
| Ảnh | Có format, chất lượng, resize và bỏ EXIF. | Giải phóng reservation; phân biệt GIF tĩnh/động; giữ orientation từ EXIF khi metadata chưa bị strip; progress theo file. |
| Cắt/Ghép audio | Có waveform, chọn đoạn, fade, đổi thứ tự, gap và normalize. | Giữ chất lượng nguồn trong intermediate; progress thực theo FFmpeg; preview chính xác theo selection; test file đa sample rate/channel. |
| Giao diện | Có progress tổng theo tab, sidebar ẩn/hiện và dialog lỗi. | UI smoke test; accessibility/keyboard; kiểm tra DPI scaling và cửa sổ nhỏ; đảm bảo thông tin lỗi không mất. |
| Đóng gói | Có self-contained portable và Inno Setup. | Hợp nhất hai pipeline, tự kiểm tra version/manifest, smoke test package sau khi compile. |

## Cơ hội tối ưu hiệu năng và độ ổn định

1. **Quét/nạp theo batch:** không giữ toàn bộ đường dẫn và metadata trong một lượt; cho phép cancel scan, giới hạn concurrency theo RAM.
2. **Giới hạn worker theo loại codec:** audio lossless, software video và hardware encode có mức sử dụng CPU/RAM khác nhau; dùng profile riêng thay vì chỉ dựa trên số core và ngưỡng RAM chung.
3. **Báo tiến độ thống nhất:** quy đổi tiến độ FFmpeg, ảnh và audio editor vào một progress model có phase, file hiện tại, số đã xong, tốc độ và ETA. Cắt/Ghép hiện chủ yếu báo mốc phần trăm, không phản ánh liên tục tiến trình encode.
4. **Giảm chi phí metadata/UI:** thumbnail có kích thước giới hạn, virtualize queue, batch `PropertyChanged` và giới hạn số item được hiển thị/giữ trong lịch sử.
5. **Gom logging:** dùng một dịch vụ log có rotation, correlation ID theo job, lỗi FFmpeg được rút gọn cho UI nhưng giữ đầy đủ trong file log; thay các `catch {}` ở luồng quan trọng bằng log có ngữ cảnh.
6. **Tách MainViewModel:** hiện MainViewModel vẫn điều phối import, queue, convert, player, tag, spectral, disc rip và settings. Tách theo feature giúp kiểm thử độc lập và giảm nguy cơ binding/logic một tab làm ảnh hưởng tab khác.
7. **Lưu cài đặt an toàn:** ghi file tạm rồi replace/rename nguyên tử; báo trạng thái khi không lưu được thay vì im lặng quay về mặc định ở lần chạy kế tiếp.

## Tính năng mới nên cân nhắc

### Ưu tiên cao — Hàng đợi có thể lưu và tiếp tục

Lưu job queue, preset snapshot, đường dẫn nguồn/đầu ra và trạng thái; khôi phục sau khi app đóng hoặc Windows restart; bỏ qua file đã hoàn tất và cho retry lỗi. Đây là tính năng hữu ích nhất cho batch lớn và tăng khả năng phục hồi.

### Ưu tiên cao — Preset theo thiết bị và hồ sơ chất lượng

Tạo preset sẵn cho điện thoại, TV, YouTube, lưu trữ Hi-Res, archive lossless; hiển thị kích thước ước tính, chất lượng và tương thích trước khi chạy. Có thể bổ sung chế độ “nhanh/cân bằng/chất lượng cao” để người dùng không phải tự cân chỉnh CRF/bitrate.

### Ưu tiên trung bình — Batch tag editor và mẫu tên file xem trước

Sửa metadata cho nhiều file, thay thế chuỗi, đánh số track, chuẩn hóa artist/album, preview tên file cuối cùng trước khi convert. Tận dụng metadata đã có để giảm thao tác lặp.

### Ưu tiên trung bình — Video preview và chọn stream đầy đủ

Preview clip, chọn nhiều audio/subtitle stream, giữ ngôn ngữ mặc định, chọn audio track và subtitle cho từng job; hỗ trợ subtitle burn-in khi cần. Hiển thị HDR, frame rate và color space để tránh đổi màu ngoài ý muốn.

### Ưu tiên trung bình — Preset watch-folder riêng theo thư mục

Cho phép nhiều folder, mỗi folder có preset, output, quy tắc tên, loại file được phép và hành động sau xử lý. Có lịch sử, retry và thông báo lỗi theo file.

### Ưu tiên thấp hơn — Kiểm tra chất lượng đầu ra và báo cáo so sánh

Sau khi convert, đối chiếu metadata, duration, channel count, sample rate, bitrate, subtitle/cover art; cảnh báo nếu output có duration lệch hoặc stream bị mất. Với audio, báo nguồn/đầu ra và thông số chuyển đổi.

## Lộ trình đề xuất

### Giai đoạn 1 — Sửa lỗi phát hành và bảo toàn chất lượng

- Hợp nhất pipeline installer.
- Sửa VP9 tôn trọng GPU toggle.
- Thiết kế lại intermediate của Audio Merge để không hạ Hi-Res âm thầm.
- Thêm test cho ba lỗi trên và smoke test mở WPF.

### Giai đoạn 2 — Nâng độ ổn định

- Nạp thư mục theo batch/có hủy.
- Watch-folder retry và rescan sau buffer overflow.
- Log có rotation và trạng thái lỗi rõ ràng.
- Kiểm tra dung lượng và cleanup theo từng job.

### Giai đoạn 3 — Mở rộng sản phẩm

- Hàng đợi lưu/tiếp tục.
- Preset thiết bị/chất lượng và estimate đầu ra.
- Batch tag editor, preset watch-folder nhiều thư mục.
- Video preview và chọn stream/subtitle.

## Kiểm chứng cần thực hiện trước phát hành

Đây là danh sách kiểm tra đề xuất, chưa được thực hiện trong lượt rà soát này:

- Chạy build Release và toàn bộ test trên source hiện tại.
- Khởi chạy executable portable sau publish, nạp sáu tab và kiểm tra cửa sổ không sinh lỗi binding.
- Ghép hai file 24-bit/96 kHz và xác minh WAV/FLAC output giữ thông số dự kiến.
- Chạy VP9 một lần với GPU bật và một lần tắt; xác nhận encoder trong log/arguments.
- Build installer bằng pipeline đã chọn; giải nén/kiểm tra version, icon, FFmpeg và khởi chạy trên máy không có SDK.
- Test watch-folder với copy >20 giây, file đổi nội dung cùng đường dẫn, burst file và lỗi quyền truy cập.

## Kết luận rà soát ban đầu

App đã có phạm vi tính năng mạnh và một số vấn đề kiến trúc/độ ổn định từ báo cáo trước đã được xử lý. Các finding ở trên mô tả trạng thái tại thời điểm rà soát ban đầu.

## Trạng thái xử lý trong phiên 2026-09-23

| Finding | Trạng thái |
|---|---|
| Pipeline installer lệch version/thư mục | Đã hợp nhất về `VTMediaConvert.iss` ở root; entry `installer/VTMediaConvert.iss` chỉ include file chuẩn. Script publish đúng `publish/portable`, không tự tắt app đang chạy, tạo manifest/hash và dừng nếu version sai. Inno Setup compile thành công. |
| Audio Merge giảm bit depth/sample rate/kênh | Đã probe thông số nguồn, chọn profile trung gian chung có sample rate/kênh/bit depth phù hợp, tạo silence theo định dạng đó và giữ WAV 16/24/32-bit; FLAC đầu ra theo giới hạn codec FLAC. |
| VP9 bỏ qua GPU toggle | Đã sửa: encoder phần cứng VP9 chỉ chọn khi bật GPU và capability tồn tại; nếu không dùng `libvpx-vp9`. |
| Quét thư mục chặn UI/khó hủy | Đã chuyển enumerate sang worker, giới hạn 25.000 đường dẫn mỗi lượt, hỗ trợ hủy, bỏ qua inaccessible/reparse points và báo tiến độ metadata. Danh sách vẫn được giữ trong RAM theo lượt quét (có giới hạn), chưa phải streaming batch không giới hạn. |
| Watch-folder mất file/lỗi khó thấy | Đã thêm async coordinator callback, retry file đang được ghi, chỉ cache sau khi import thành công, bắt watcher overflow/error và rescan top-level; log lỗi vào app log có rotation. |
| Thiếu WPF/portable smoke test | Chưa xử lý: không thêm/chạy test theo giới hạn tác vụ hiện tại. Đây vẫn là việc cần làm riêng trước phát hành đại trà. |
| Kiểm tra dung lượng chưa theo loại tác vụ | Đã thêm estimate trước cho audio trim/merge, ảnh và video; kiểm tra volume nguồn khi lưu cạnh file, volume output khi lưu thư mục riêng. Đây là ước lượng bảo thủ, không thể bảo đảm dung lượng không thay đổi trong lúc batch chạy. |
| Reservation ảnh bị giữ lâu dài | Đã giải phóng đường dẫn trong `finally`, gồm cả cancellation/lỗi khởi tạo process. |
| Dispatcher lỗi bị nuốt; log bị ghi đè | Đã đổi thành log rotating dùng chung; exception dispatcher không còn bị đánh dấu handled rồi tiếp tục chạy trạng thái không xác định. Settings ghi file tạm rồi replace, lỗi được ghi log. |
| FFmpeg downloader thiếu checksum | Đã kiểm SHA-256 từ sidecar Gyan hoặc manifest checksums BtbN trước khi giải nén; vẫn kiểm MZ và chạy `-version` sau đó. |

### Kiểm chứng thực hiện

- `dotnet build VTMediaConvert.csproj -c Release --no-restore`: thành công, 0 warning, 0 error (trước khi đồng bộ version metadata; bản publish cuối cũng build thành công trong pipeline).
- `installer/build_installer.ps1 -Configuration Release`: publish self-contained win-x64, kiểm version/manifest/hash và compile Inno Setup 6.7.1 thành công.
- Portable manifest ghi version 1.0.4; SHA-256 executable được xác nhận khớp manifest.
- Installer tạo tại `dist/installer/VTMediaConvert-Setup-1.0.4-win-x64.exe`, kích thước khoảng 103.1 MB.
- Chưa khởi chạy UI/installer để kiểm tra binding, các tab và hành vi trên desktop. Chưa chạy MSTest hay ca chuyển đổi media thực tế; đây là giới hạn còn lại, không nên coi những ca đó đã được xác minh.

### Cơ hội tối ưu chưa triển khai (trạng thái ban đầu; cập nhật bên dưới)

Các ý tưởng roadmap như queue resume, preset thiết bị, batch tag editor, nhiều watch-folder và video preview là tính năng mới, không phải lỗi hiện hữu; chưa triển khai trong lượt sửa này. Việc tách nhỏ `MainViewModel`, worker profile theo codec/máy và streaming theo batch cũng cần một thay đổi kiến trúc riêng để tránh làm thay đổi hành vi các tab trong đợt vá lỗi.

## Cập nhật sau yêu cầu nâng cấp — 2026-09-23

### Đã triển khai trong phiên

- Hàng đợi chuyển đổi được lưu JSON nguyên tử dưới hồ sơ người dùng, debounce khi thay đổi; khôi phục preset/cấu hình đầu ra và metadata cơ bản; công việc đang chạy được đưa về trạng thái sẵn sàng. Track trích xuất tạm từ đĩa được loại khỏi snapshot để tránh khôi phục đường dẫn tạm đã mất.
- Smoke test WPF chạy STA, khởi tạo `MainWindow` và đổi qua tab Video/Ảnh; test dùng queue store tạm riêng, không ghi snapshot vào dữ liệu app thật.
- Thanh tiến độ/ETA tổng được tính theo tiến độ file thay vì chỉ đếm số tệp đã xong.
- Ước lượng dung lượng trước convert sử dụng duration và bitrate audio/video nếu có; CRF/stream-copy dùng fallback bảo thủ theo kích thước nguồn.
- Khi convert xong, ffprobe kiểm tra sự hiện diện luồng audio/video và thời lượng. Kết quả/cảnh báo hiển thị trong dòng tệp; lỗi probe không tự đổi trạng thái thành thất bại nếu FFmpeg đã xuất tệp thành công.
- Thêm preset video H.264 1080p Web/TV, 720p mobile, 480p tiết kiệm và hiển thị ví dụ tên đầu ra từ mẫu hiện tại.

### Kiểm chứng sau nâng cấp

- `dotnet test Tests\VTMediaConvert.Tests.csproj -c Release --no-restore`: 35/35 test thành công, gồm serialization queue, xử lý job bị ngắt, smoke test WPF STA, preset video và công thức ước lượng bitrate.
- `dotnet build VTMediaConvert.csproj -c Release --no-restore`: thành công, 0 warning, 0 error.
- Chưa chạy chuyển đổi media end-to-end với bộ file mẫu, chưa chạy portable/installer sau thay đổi, và chưa thử UI trên máy DPI/thiết bị khác.

### Còn lại trong đề xuất “nâng cấp tất cả”

- Hồ sơ watch-folder độc lập cho nhiều thư mục (preset/output/đặt tên/hành động riêng). Hiện app vẫn có một cấu hình watcher; không nên giả lập nhiều profile bằng cách luân phiên sửa cấu hình toàn cục trong lúc queue đang chạy.
- Video preview và chọn audio/subtitle stream theo từng job, giữ ngôn ngữ mặc định, burn-in subtitle; ffprobe hiện chỉ lưu stream đại diện đầu tiên và converter map luồng đầu tiên.
- Batch tag editor nâng cao (thay chuỗi/chuẩn hóa/đánh số track) chưa được mở rộng ở phiên này; phần xem trước mẫu tên file đã có.
- Tách `MainViewModel` theo domain, import streaming theo batch, profile worker riêng theo codec/GPU, kiểm thử portable/installer và kiểm tra chất lượng bằng media fixtures vẫn cần các checkpoint riêng.

Các cải tiến ổn định/tốc độ an toàn ở trên đã được áp dụng; các mục phụ thuộc thay đổi sâu luồng media và watcher nhiều cấu hình vẫn là công việc tiếp theo, chưa được xem là hoàn tất.
