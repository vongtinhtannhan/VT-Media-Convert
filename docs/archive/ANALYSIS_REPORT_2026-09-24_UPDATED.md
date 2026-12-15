# Rà soát VT Media Convert — cập nhật 2026-09-24

## Phạm vi và độ tin cậy

Rà soát mã nguồn WPF/.NET, dịch vụ media, model, giao diện, đóng gói và test hiện có. Đã chạy Release build và MSTest: build thành công, 0 cảnh báo/0 lỗi; 58/58 test đạt (test project còn 5 cảnh báo analyzer MSTEST0037). Đây là rà soát tĩnh cộng với kiểm thử tự động; chưa có ISO/DVD/Blu-ray mẫu, nhiều GPU/driver hoặc máy Windows cấu hình thấp để kiểm thử thực tế.

## Tính năng hiện có

- **Audio:** chuyển đổi hàng loạt; MP3/FLAC/AAC/Opus/OGG/WAV/ALAC; bitrate/VBR, sample rate/bit depth; giữ tag và cover; preset; chuẩn hóa EBU R128, SoXR/dither; ReplayGain; phân tích phổ và cảnh báo Hi-Res giả; xem thông tin nguồn, phát thử và chỉnh metadata.
- **Video:** MP4/MKV/MOV/WebM và codec H.264/H.265/AV1/VP9 hoặc copy tùy cấu hình; chọn độ phân giải, bitrate/CRF và audio codec/bitrate; tăng tốc GPU khi encoder/driver khả dụng; gắn phụ đề ngoài, xử lý một số phụ đề văn bản/bitmap theo container; chapter marks MKV; kiểm tra đầu ra và ước tính dung lượng/thời gian.
- **DVD/Blu-ray:** đọc DVD ISO trực tiếp qua FFmpeg khi Windows mount không được; đọc cấu trúc DVD `VIDEO_TS` và Blu-ray `BDMV`/playlist; nhận title/chapter; chọn audio track (đã bổ sung nhận diện nhiều audio stream theo title/playlist); remux, transcode hoặc tách audio.
- **Ảnh:** JPG/JPEG, PNG, WebP, BMP, TIFF, GIF; đổi định dạng, resize, bỏ EXIF/GPS, chế độ lossless cho định dạng hỗ trợ. GIF đầu vào hiện chỉ lấy frame đầu.
- **Cắt/ghép audio:** waveform, mốc cắt, nghe thử, sắp thứ tự các đoạn và xuất file.
- **Hàng đợi:** chạy song song có giới hạn/tự tối ưu theo máy, pause/resume tiến trình FFmpeg, thử lại một số lỗi, retry tác vụ lỗi, lưu/khôi phục queue.
- **Tự động hóa và hỗ trợ:** theo dõi thư mục, loại trừ, mẫu tên/đường dẫn đầu ra; hành động sau chuyển đổi; log, gói chẩn đoán, kiểm tra/tải update có xác minh SHA-256.
- **Giao diện:** menu/tab theo tác vụ, ẩn/hiện panel thiết lập, preview mini player, thông tin file nguồn và progress tổng.

## Vấn đề còn tồn tại — ưu tiên xử lý

### P1 — Chưa nhận diện/chọn phụ đề thực của title DVD/Blu-ray

`DiscRipService` tạo danh sách audio nhưng chưa nạp `SubtitleTracks` từ probe cho DVD/BD. Lệnh rip remux map mọi subtitle (`0:s?`) chứ không theo lựa chọn subtitle của title; vì vậy người dùng không thể kiểm soát ngôn ngữ/track như giao diện gợi ý. Cần dựng model phụ đề cho từng title/playlist, metadata ngôn ngữ/default/forced, rồi map đúng stream cho cả remux/transcode và thêm fixture mapping.

Vị trí: `Services/DiscRipService.cs` quanh 367–405 và 939–943.

### P2 — Lỗi lưu queue bị nuốt, UI vẫn tiếp tục như đã lưu

`ConversionQueueStore.Save` luôn trả số item sau `AtomicWrite`, trong khi `AtomicWrite` bắt exception và chỉ ghi log. Khi profile không ghi được/hết dung lượng, người dùng không biết queue có thể mất sau khi thoát. Trả kết quả thành công/thất bại và hiện trạng thái lưu/retry trong UI.

Vị trí: `Services/ConversionQueueStore.cs` quanh 23–49, 88–102.

### P2 — Quét phục hồi watcher dừng khi một nhánh thư mục không truy cập được

`OnWatcherError` gọi `Directory.EnumerateFiles(...AllDirectories)` trong một `try` bao trùm. Exception từ một thư mục con kết thúc toàn lượt, khiến các nhánh phía sau không được quét lại. Duyệt theo từng thư mục, bỏ qua/log nhánh lỗi và tiếp tục; thêm test với quyền truy cập không đồng nhất.

Vị trí: `Services/WatchFolderService.cs` quanh 189–205.

### P2 — Blu-ray ISO không có đường đọc trực tiếp nếu Windows mount thất bại

Fallback hiện thử DVD demuxer trực tiếp; không có reader tương đương cho Blu-ray ISO. Người dùng gặp lỗi mount Windows vẫn không thể quét Blu-ray ISO trực tiếp. Cần triển khai parser UDF/reader Blu-ray phù hợp hoặc thông báo rõ yêu cầu mount/extract BDMV; đây là phần mở rộng đáng kể, không chỉ đổi UI.

Vị trí: `Services/DiscRipService.cs` quanh 40–57.

### P2 — Chuyển ảnh có thể báo hoàn tất với file 0 byte

`ImageConversionService` chỉ kiểm tra mã thoát và `File.Exists`, không yêu cầu độ dài lớn hơn 0 trước khi gán `Completed`. Thêm xác minh non-zero, thử probe/đọc được ảnh và dọn file lỗi giống pipeline audio/video.

Vị trí: `Services/ImageConversionService.cs` quanh 47–60.

### P2 — Nạp thư mục ảnh và xử lý ảnh hàng loạt chưa tối ưu

`AddImageFolder` enumerate và tạo item đồng bộ trên UI thread; thư mục rất lớn có thể làm giao diện khựng. Chuyển enumeration sang worker, thêm tiến độ/cancel và batch. Encode ảnh đang tuần tự; nên đo trước rồi thêm concurrency giới hạn theo RAM/CPU (không chạy song song không giới hạn vì ảnh lớn tốn bộ nhớ).

Vị trí: `ViewModels/MainViewModel.Images.cs` quanh 52–64, 127–149.

### P2 — Cập nhật trong app chưa sẵn sàng với cấu hình mặc định

URL manifest mặc định rỗng; lệnh kiểm tra update yêu cầu người dùng tự nhập URL HTTPS. SHA-256 bảo vệ tính toàn vẹn khi manifest đáng tin cậy, nhưng manifest và hash từ cùng máy chủ không thay thế chữ ký nhà phát hành. Cần endpoint phát hành chính thức, ký manifest/installer và luồng rollback/version policy.

Vị trí: `ViewModels/MainViewModel.cs` quanh 1649–1666; `Services/AppUpdateService.cs`.

### P2 — Xác minh đầu ra không luôn chứng minh media giải mã được

Audio/video pipeline kiểm tra file rỗng, stream và thời lượng; nhưng nếu probe không đọc được thì vẫn ghi summary “không thể xác minh” mà không đổi trạng thái thành lỗi, và chưa chạy decode-to-null để phát hiện lỗi giữa file. Nên phân biệt `Valid`, `Invalid`, `Unverified`, cung cấp chế độ kiểm tra sâu tùy chọn vì decode thêm tốn thời gian.

Vị trí: `ViewModels/MainViewModel.cs` quanh 2616–2693; `Services/FfmpegAudioConverterService.cs` quanh 807–819.

### P3 — Mã giao diện/orchestration tập trung quá lớn

`MainWindow.xaml` khoảng 3,343 dòng; `MainViewModel.cs` khoảng 2,919 dòng; `DiscRipService.cs` khoảng 1,022 dòng. Tách view/model orchestration theo feature (queue, import/conversion, media info, disc scan, output verification) để giảm nguy cơ thay đổi một tab làm hỏng tab khác. Làm sau các lỗi chức năng, có test binding/command trước khi tách.

### P3 — Chuyển Media → MIDI chỉ là nhận diện giai điệu đơn âm

Thuật toán chỉ lấy audio stream `0:a:0`, ngưỡng cao độ hữu hạn và không tách hợp âm/nhiều nhạc cụ. Đây là giới hạn được ghi trong code, không nên giới thiệu như chuyển mọi bài nhạc sang MIDI chính xác. Bổ sung chọn audio stream, track/instrument, quantization và tùy chọn model đa âm riêng nếu chấp nhận tải model/tốn GPU.

Vị trí: `Services/MidiTranscriptionService.cs` quanh 9–12, 77–90.

### P3 — Tài liệu giới thiệu chưa đồng bộ phiên bản phát hành

`HUONG_DAN_GIOI_THIEU_VT_MEDIA_CONVERT.md` vẫn ghi phiên bản 1.0.11 và tên artefact 1.0.11; bản release hiện đã là 1.0.18. Cập nhật tên file, giới hạn tính năng subtitle/ISO và cách cài bản portable trước khi gửi cho người dùng.

## Hiệu năng và độ ổn định — việc nên làm tiếp

1. Ưu tiên sửa P1 phụ đề đĩa và P2 queue/watcher/ảnh; đây là các lỗi dễ làm mất chức năng hoặc trạng thái đáng tin cậy.
2. Đưa nạp ảnh và các thao tác enumerate thư mục nặng sang async worker, có progress/cancel; giới hạn concurrency dựa trên RAM khả dụng và kích cỡ file.
3. Tách `MainViewModel`/`MainWindow.xaml` theo tab, giữ các service/test độc lập; không làm đại refactor trước khi thêm regression tests.
4. Xây bộ fixture media nhỏ, có quyền phân phối: nhiều audio/subtitle, chapter, VFR, file hỏng/truncated, GIF nhiều frame, ảnh 0 byte; chạy Windows integration tests trên máy CPU-only và GPU phổ biến.
5. Thêm benchmark định lượng cho import 10k/25k tệp, scan playlist, ảnh lớn và encode song song; theo dõi RAM/CPU/UI responsiveness, không chọn concurrency chỉ theo số lõi.
6. Cải thiện release: ký số, manifest ký, smoke test cài/gỡ/nâng cấp trên Windows sạch; cập nhật hướng dẫn và changelog đồng bộ phiên bản.

## Đề xuất tính năng mới

- **Bảng phụ đề đĩa hoàn chỉnh:** ngôn ngữ, codec, forced/default, preview; chọn một/nhiều track, extract, hardcode hoặc nhúng; OCR PGS/VobSub thành SRT là module tùy chọn.
- **Thư viện job/preset theo thiết bị:** preset TV/điện thoại/YouTube, xem trước bitrate/dung lượng và cảnh báo codec/container không tương thích.
- **Preview so sánh nguồn/đầu ra:** seek cùng thời điểm, kiểm tra crop/resize/subtitle/audio trước khi chạy batch.
- **Tác vụ có thể tiếp tục:** checkpoint/progress theo file, giữ queue qua restart và khôi phục task đang chạy an toàn; hiện snapshot queue không có resume giữa chừng trong một file.
- **Kiểm tra thư mục đầu ra:** phát hiện file trùng, tùy chọn skip/overwrite/version, checksum, và báo dung lượng dự kiến so với thực tế.
- **Update an toàn:** kênh stable/beta, changelog trong app, chữ ký phát hành, kiểm tra tương thích và rollback.
- **Chuyển MIDI nâng cao:** chọn stream, tách nhạc cụ (nếu có model), polyphonic transcription và piano-roll chỉnh sửa; đóng gói model opt-in để tránh làm tăng bộ cài mặc định.

## Kết luận

Ứng dụng đã là một bộ công cụ media desktop đa chức năng với pipeline chuyển đổi, queue, hỗ trợ DVD/BD, watcher, ảnh, audio editor, chẩn đoán và update framework. Chất lượng nền tảng khá tốt (build sạch, test xanh, xử lý output có xác minh), nhưng các điểm cần ưu tiên là **phụ đề DVD/BD chưa thực sự nối từ nhận diện đến lựa chọn**, **lưu queue che lỗi**, **watcher phục hồi không chịu lỗi từng nhánh**, **ảnh thiếu kiểm tra file rỗng**, và **update chưa có nguồn chính thức cấu hình sẵn**. Chưa đủ bằng chứng để kết luận ripping DVD/Blu-ray ổn định trên đĩa thật vì chưa chạy integration test với media thực.
