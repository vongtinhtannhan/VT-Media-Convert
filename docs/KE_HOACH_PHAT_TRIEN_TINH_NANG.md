# Kế hoạch phát triển tính năng — VT Media Convert

Lập ngày 10/12/2026, dựa trên mã nguồn 1.0.28.

> **Dành cho người thực thi (kể cả agent):** làm lần lượt từng hạng mục bằng skill `superpowers:executing-plans` hoặc `superpowers:subagent-driven-development`. Mỗi hạng mục: viết test trước, thấy test thất bại, viết code, thấy test đạt. Đánh dấu `[x]` khi xong. Đợt 3 và 4 là việc lớn: trước khi bắt đầu mỗi hạng mục ở hai đợt này, tách thành kế hoạch chi tiết riêng trong `docs/superpowers/plans/`.

**Mục tiêu:** bổ sung 18 tính năng còn thiếu, chia 4 đợt, đợt nào cũng phát hành được.

**Kiến trúc:** logic mới nằm trong `Services/`; phần nối giao diện là partial mới của `MainViewModel`; giao diện mới là UserControl trong `Controls/` (theo mẫu `AiUpscalePanel`), không nhồi thêm vào `MainWindow.xaml` đã hơn 4.000 dòng.

**Công nghệ:** .NET 10, WPF + WPF-UI, CommunityToolkit.Mvvm, FFmpeg 9.0.1 đi kèm, LibVLCSharp, MSTest 4.

## Tổng quan

Công sức là ước lượng cho một người, chưa tính thử tay và đóng gói.

| Đợt | Hạng mục | Công sức | Phụ thuộc |
|---|---|---|---|
| **1 — Tiện ích** (bản 1.1) | 1. Không cho máy ngủ | 0,5 ngày | — |
| | 2. Tiến độ trên taskbar | 0,5 ngày | 1 |
| | 3. Preset riêng cho từng tệp | 1 ngày | — |
| | 4. Ước tính dung lượng đầu ra | 1 ngày | 3 |
| | 5. Phím tắt cho hàng đợi | 0,5 ngày | — |
| | 6. ReplayGain theo album | 1,5 ngày | — |
| **2 — Ảnh** (bản 1.2) | 7. Đọc/ghi AVIF, đọc HEIC | 2–4 ngày | thử nghiệm HEIC |
| | 8. Xoay, cắt, watermark hàng loạt | 3 ngày | — |
| | 9. Gộp ảnh thành PDF | 1,5 ngày | 8 |
| **3 — Video** (bản 1.3) | 10. Xoay, lật video | 1 ngày | — |
| | 11. Cắt video có xem khung hình | 3 ngày | — |
| | 12. Ghép video | 4 ngày | — |
| | 13. Chèn cứng phụ đề | 2 ngày | 10 |
| | 14. Xuất GIF | 1,5 ngày | 11 |
| | 15. Tốc độ, âm lượng, logo | 4 ngày | 8, 10 |
| **4 — Việc lớn** (bản 2.0) | 16. Phụ đề tự động từ giọng nói | 5 ngày | — |
| | 17. Tự động cập nhật | 1 ngày | bạn cung cấp URL và khoá |
| | 18. Nâng cấp video bằng AI | 8–12 ngày | thử nghiệm tốc độ |

Tổng khoảng 41–47 ngày công.

## Đã kiểm tra trên FFmpeg đi kèm

| Khả năng | Kết quả |
|---|---|
| Mã hoá và giải mã AVIF | Chạy được |
| Xuất GIF bằng `palettegen`/`paletteuse` | Chạy được |
| Chèn cứng SRT bằng bộ lọc `subtitles` | Chạy được |
| Bộ lọc `whisper` (xuất `srt`, chọn ngôn ngữ, GPU) | Có sẵn, chưa chạy thử với mô hình |
| `transpose`, `hflip`, `vflip`, `atempo`, `setpts`, `overlay`, `drawtext`, `concat` | Có sẵn |
| Đọc HEIC của iPhone | **Chưa kiểm tra**, cần tệp mẫu thật |

## Quy tắc chung

- Chữ hiển thị cho người dùng viết bằng tiếng Việt.
- Chỉ tìm FFmpeg qua `FfmpegLocator`; đường dẫn dữ liệu người dùng chỉ lấy qua `AppPaths`.
- Giá trị enum đã được lưu xuống đĩa dạng số: giá trị mới **chỉ thêm vào cuối**.
- Thuộc tính mới của `ConversionPreset` phải thêm vào `Clone()`, mặc định giữ hành vi cũ.
- Thuộc tính mới của `AudioFileItem` cần lưu phải thêm vào `PersistedQueueItem` (cả hai chiều).
- Không ghi đè tệp có sẵn: dùng `PathExtensions.GetUniqueFilePath`.
- Gói tải về (mô hình, công cụ) phải kiểm tra SHA-256 cố định trong code, như `AiImageService`.
- Không nới lỏng kiểm tra chữ ký của `AppUpdateService`.
- Mỗi hạng mục kết thúc khi: `dotnet build` 0 cảnh báo, `dotnet test` đạt hết, đã thử tay trên giao diện, đã cập nhật `docs\HUONG_DAN_GIOI_THIEU_VT_MEDIA_CONVERT.html`.
- Thư mục dự án chưa phải kho git. **Nên `git init` và commit bản hiện tại trước khi làm**, sau đó commit sau mỗi hạng mục.

## Tình huống dễ gây lỗi, phải có test

1. Đường dẫn có tiếng Việt, dấu nháy, ngoặc vuông, dấu phẩy khi đưa vào bộ lọc FFmpeg (phụ đề, watermark, mô hình Whisper) → chạy đúng.
2. Bật "xoá file gốc" cùng tính năng làm mất dữ liệu (cắt, đổi tốc độ, chọn một ảnh trong tệp HEIC nhiều ảnh) → không xoá gốc khi đầu ra không chứa đủ nội dung.
3. Người dùng huỷ giữa chừng → tiến trình con bị dừng, tệp tạm và tệp đầu ra dở được dọn, máy được phép ngủ lại.
4. Ghép video khác độ phân giải, tốc độ khung hình, hoặc có tệp không có tiếng → ra một video phát được, tiếng khớp hình.
5. Đổi tốc độ video → bước xác minh thời lượng trong `VerifyConvertedOutputAsync` không báo lỗi nhầm.

---

# Đợt 1 — Tiện ích hằng ngày

## 1. Không cho máy ngủ khi đang xử lý

**Tệp:** tạo `Services/KeepAwakeService.cs`, `ViewModels/MainViewModel.BusyState.cs`; test `Tests/KeepAwakeTests.cs`.

**Giao diện code:**
- `internal sealed class KeepAwakeService(Func<uint, uint>? setState = null)` với `void Set(bool busy)`; gọi `SetThreadExecutionState` với `ES_CONTINUOUS | ES_SYSTEM_REQUIRED` khi bận, `ES_CONTINUOUS` khi rảnh. Gọi trên luồng giao diện.
- `MainViewModel.IsAnyTaskRunning` (bool): đúng khi một trong `IsConverting`, `IsImageConverting`, `IsAiBusy`, `IsAudioEditing`, `IsAudioCdBusy` đúng. Hạng mục 2 dùng lại.

- [x] Test: `Set(true)` hai lần liên tiếp chỉ gọi hệ thống một lần; `Set(false)` trả về đúng cờ `ES_CONTINUOUS`.
- [x] Test: `IsAnyTaskRunning` đổi theo từng cờ trong năm cờ trên.
- [x] Viết service và nối vào thay đổi của `IsAnyTaskRunning`; tạm dừng hàng đợi (`IsQueuePaused`) thì cho máy ngủ.
- [ ] Thử tay: chạy hàng đợi rồi xem `powercfg /requests` (cần quyền quản trị).

**Xong khi:** máy không tự ngủ lúc đang xử lý, và ngủ bình thường sau khi xong, huỷ hoặc lỗi.

## 2. Tiến độ trên thanh taskbar

**Tệp:** tạo `Helpers/TaskbarProgress.cs`; sửa `MainWindow.xaml` (thêm `Window.TaskbarItemInfo`), `MainWindow.xaml.cs`; test `Tests/TaskbarProgressTests.cs`.

**Giao diện code:** `static (TaskbarItemProgressState State, double Value) TaskbarProgress.From(bool running, bool paused, bool hasError, double percent)`; `Value` trong khoảng 0–1.

- [x] Test bảng giá trị: rảnh → `None`; đang chạy 50% → `Normal`, 0,5; tạm dừng → `Paused`; xong có lỗi → `Error`.
- [x] Cập nhật khi `ActiveTabProgress`, `IsAnyTaskRunning`, `IsQueuePaused` đổi.

**Xong khi:** thu nhỏ cửa sổ vẫn thấy phần trăm trên biểu tượng taskbar.

## 3. Preset riêng cho từng tệp

Hàng đợi đã ưu tiên `item.PresetOverride ?? activePreset` và đã lưu trường này; chỉ thiếu giao diện.

**Tệp:** tạo `ViewModels/MainViewModel.ItemPreset.cs`; sửa menu chuột phải và cột trạng thái trong `MainWindow.xaml`; test `Tests/ItemPresetTests.cs`.

**Giao diện code:** `void ApplyPresetToSelected(ConversionPreset? preset)` — gán `preset.Clone()` cho các mục đang chọn; `null` để quay về preset chung.

- [x] Test: gán cho 2 trong 3 mục, converter giả nhận đúng preset cho từng mục.
- [x] Test: sửa preset gốc sau khi gán không làm đổi preset của mục.
- [x] Test: không áp dụng cho mục đang chuyển đổi.
- [x] Menu con "Preset riêng" gồm danh sách preset cùng loại (audio/video) và "Dùng preset chung"; hiện nhãn tên preset trên dòng của mục.

**Xong khi:** một lượt chạy xuất được nhiều định dạng khác nhau theo từng tệp.

## 4. Ước tính dung lượng đầu ra

**Tệp:** tạo `Services/OutputSizeEstimator.cs`; sửa `ViewModels/MainViewModel.cs` (phần tóm tắt hàng đợi), `MainWindow.xaml`; test `Tests/OutputSizeEstimatorTests.cs`.

**Giao diện code:** `static long? Estimate(AudioFileItem item, ConversionPreset preset)` — `null` nghĩa là không ước tính được.

Quy tắc: audio lossy = bitrate × thời lượng; WAV = tần số × kênh × bit / 8 × thời lượng; FLAC/ALAC = khoảng 60% WAV; video đặt giới hạn dung lượng = đúng giới hạn; video bitrate cố định = (video + audio) × thời lượng; video CRF = `null`.

- [x] Test: MP3 320k dài 60 giây → 2.400.000 byte.
- [x] Test: WAV 16-bit 44,1 kHz stereo 10 giây → 1.764.000 byte.
- [x] Test: video CRF → `null`; đoạn cắt dùng thời lượng đoạn.
- [x] Hiện "≈ 45 MB" trên từng dòng và tổng ở đầu hàng đợi; CRF hiện "—" kèm chú giải.

**Xong khi:** đổi preset thì số ước tính đổi ngay.

## 5. Phím tắt cho hàng đợi

**Tệp:** sửa `MainWindow.xaml.cs` (cạnh bộ xử lý phím của trình cắt); test `Tests/QueueShortcutTests.cs`.

**Giao diện code:** `static QueueShortcut? QueueShortcuts.Match(Key key, ModifierKeys modifiers)` trong `Helpers/QueueShortcuts.cs`.

| Phím | Hành động |
|---|---|
| Ctrl+O | Thêm tệp |
| Ctrl+Shift+O | Thêm thư mục |
| Ctrl+A | Chọn tất cả |
| Delete | Xoá mục đã chọn khỏi hàng đợi |
| Ctrl+Enter | Bắt đầu chuyển đổi |
| Ctrl+↑ / Ctrl+↓ | Đổi thứ tự |

- [x] Test bảng trên; phím khác trả `null`.
- [x] Không bắt phím khi đang gõ trong ô nhập, hoặc đang ở tab Cắt/Ghép.
- [x] Ghi phím vào tooltip của nút tương ứng.

## 6. ReplayGain theo album

**Tệp:** sửa `Services/ReplayGainService.cs`, lệnh `ScanReplayGain` trong `ViewModels/MainViewModel.cs`; test `Tests/ReplayGainAlbumTests.cs`.

**Giao diện code:**
- `Task<AlbumReplayGainResult?> ScanAlbumAsync(IReadOnlyList<string> files, IProgress<double>? progress, CancellationToken token)`
- `record AlbumReplayGainResult(double AlbumGainDb, double AlbumPeakRatio, IReadOnlyDictionary<string, ReplayGainResult> Tracks)`

Cách tính: đo từng bài như hiện tại; đo album bằng cách nối luồng tiếng (đưa về cùng tần số và số kênh bằng `aformat` trước `concat`) rồi chạy `ebur128`; gain = −18 − LUFS; peak album = peak lớn nhất.

- [x] Test: hai sóng sin chênh 12 dB → gain từng bài chênh khoảng 12 dB, gain album nằm giữa.
- [x] Test: ghi đủ 4 thẻ `REPLAYGAIN_TRACK_*`, `REPLAYGAIN_ALBUM_*` cho FLAC và MP3.
- [x] Nhóm các mục đang chọn theo thẻ Album; có thanh tiến độ và nút huỷ.
- [x] Hỏi xác nhận trước khi ghi thẻ vào tệp gốc.

---

# Đợt 2 — Ảnh

## 7. AVIF và HEIC

**Bước 0, thử nghiệm HEIC (làm trước, nửa ngày).** Cần 2–3 ảnh HEIC thật từ iPhone, gồm một ảnh dọc và một Live Photo.

- [ ] Chạy FFmpeg đi kèm trên từng ảnh; so kích thước và chiều xoay với ảnh gốc.
- [ ] Nếu FFmpeg ra đủ ảnh và đúng chiều → dùng FFmpeg.
- [x] Nếu không → giải mã bằng WIC (`BitmapDecoder`, cần "HEIF Image Extensions" của Windows) ra PNG tạm rồi đưa vào FFmpeg; thiếu extension thì báo cách cài.

**Tệp:** sửa `Services/ImageConversionService.cs`, `Models/ImageConversionModels.cs`, `Services/ImageFrameInspector.cs`, bộ lọc hộp thoại trong `ViewModels/MainViewModel.Images.cs`; tạo `Services/HeicDecoder.cs` nếu cần; test `Tests/ModernImageFormatTests.cs`.

**Giao diện code:** thêm `ImageOutputFormat.AVIF` vào **cuối** enum; thêm `.avif`, `.heic`, `.heif` vào `ImageConversionService.IsSupported`.

- [x] Test: PNG → AVIF → PNG giữ đúng kích thước.
- [x] Test: ảnh AVIF động và tệp HEIF chứa nhiều ảnh không bị chọn để xoá gốc.
- [x] Mức chất lượng ánh xạ sang `-crf`: Tối đa 18, Cao 26, Cân bằng 32, Nhỏ 40, kèm `-still-picture 1`.

**Xong khi:** kéo ảnh iPhone vào là chuyển được sang JPG đúng chiều.

## 8. Xoay, cắt, watermark hàng loạt

**Tệp:** tạo `Models/ImageEditOptions.cs`, `Controls/ImageEditPanel.xaml`; sửa `ImageConversionService.BuildArguments`; test `Tests/ImageEditTests.cs`.

**Giao diện code:**
```csharp
public enum ImageRotation { None, Clockwise90, Rotate180, CounterClockwise90 }
public enum CropAspect { Original, Square, Ratio4x3, Ratio16x9, Ratio9x16 }
public enum OverlayPosition { TopLeft, TopRight, BottomLeft, BottomRight, Center }
public sealed record ImageEditOptions(ImageRotation Rotation, bool FlipHorizontal, CropAspect Crop,
    string? WatermarkPath, OverlayPosition WatermarkPosition, double WatermarkOpacity);
```
`BuildArguments(..., ImageEditOptions? edits = null)`. Thứ tự bộ lọc: xoay → lật → cắt → đổi cỡ → watermark.

- [x] Test: ảnh 40×32 xoay 90° ra 32×40.
- [x] Test: cắt vuông ảnh 40×32 ra 32×32.
- [x] Test: watermark đỏ góc dưới phải làm đổi màu điểm ảnh ở góc đó.
- [x] Test: watermark nằm ở đường dẫn có tiếng Việt và dấu nháy.
- [x] Chụp tuỳ chọn lúc bấm bắt đầu, như các tuỳ chọn ảnh hiện có.

## 9. Gộp ảnh thành PDF

**Tệp:** tạo `Services/ImagePdfService.cs`; thêm nút ở tab Ảnh; test `Tests/ImagePdfTests.cs`.

**Giao diện code:** `Task<string> CreateAsync(IReadOnlyList<string> images, string outputPath, PdfPageSize pageSize, CancellationToken token)` với `enum PdfPageSize { FitImage, A4 }`.

Cách làm: dùng FFmpeg đưa từng ảnh về JPEG, tự ghi PDF với luồng `DCTDecode` (mỗi ảnh một trang), không thêm thư viện.

- [x] Test: 3 ảnh → PDF bắt đầu bằng `%PDF-`, có 3 đối tượng `/Type /Page`, bảng `xref` trỏ đúng vị trí.
- [x] Test: huỷ giữa chừng không để lại tệp dở.
- [ ] Thử tay mở bằng Edge.

---

# Đợt 3 — Video

Tạo tab "Công cụ video" (`Controls/VideoToolsPanel.xaml`, `ViewModels/MainViewModel.VideoTools.cs`) cho hạng mục 11, 12, 14. Hạng mục 10, 13, 15 là tuỳ chọn trong preset video.

> Đã làm: thay vì thêm tab, hạng mục 11, 12, 14 nằm trong cửa sổ riêng `Controls/VideoToolsWindow.xaml` (nút "Cắt / ghép / GIF" ở thẻ Video). Chưa thử tay xem trước bằng LibVLC và kéo thả, nên hai mục đó còn để trống. Phụ đề ảnh (PGS/VobSub) chèn cứng chưa có tệp mẫu để thử.

## 10. Xoay, lật video

**Tệp:** `Models/ConversionPreset.cs`, `FfmpegAudioConverterService.BuildVideoFilters`; test `Tests/VideoRotateTests.cs`.

**Giao diện code:** `ConversionPreset.Rotation` (`VideoRotation { None, Clockwise90, Rotate180, CounterClockwise90 }`), `ConversionPreset.FlipHorizontal`. Chèn sau khử xen kẽ và cắt viền, trước đổi cỡ.

- [x] Test: video 160×96 xoay 90° ra 96×160.
- [x] Test: `Clone()` giữ hai trường mới.
- [x] Khi bật Stream Copy mà chọn xoay: báo rõ là cần mã hoá lại.

## 11. Cắt video có xem khung hình

Chuyển đổi đã hỗ trợ `SegmentStart`/`SegmentEnd`; việc còn lại là giao diện xem hình và chế độ cắt nhanh.

**Tệp:** `Controls/VideoTrimView.xaml`, `Services/VideoEditService.cs`; test `Tests/VideoTrimTests.cs`.

**Giao diện code:** `Task<string> VideoEditService.TrimAsync(string input, TimeSpan start, TimeSpan end, VideoTrimMode mode, string outputDirectory, CancellationToken token)` với `enum VideoTrimMode { FastCopy, Precise }`.

- [x] Test: `Precise` cắt 1,0–3,0 giây ra video dài 2 giây (sai số 0,1).
- [x] Test: `FastCopy` giữ nguyên codec.
- [ ] Xem trước bằng LibVLC (đã có sẵn), thanh kéo có hai mốc, phím I/O như trình cắt audio.
- [x] Ghi rõ trên giao diện: cắt nhanh chỉ cắt được ở khung hình khoá nên có thể lệch vài giây.

## 12. Ghép video

**Tệp:** `Services/VideoEditService.cs`; test `Tests/VideoMergeTests.cs`.

**Giao diện code:**
- `bool CanConcatWithoutEncoding(IReadOnlyList<MediaProbeResult> probes)` — cùng codec hình và tiếng, kích thước, tốc độ khung, tần số mẫu.
- `Task<string> MergeAsync(IReadOnlyList<string> inputs, ConversionPreset preset, string outputDirectory, IProgress<double>? progress, CancellationToken token)`

Cùng thông số → `-f concat -c copy`. Khác → mã hoá lại bằng bộ lọc `concat`, mỗi nguồn `scale` + `pad` về khung của video đầu, nguồn không có tiếng thì chèn `anullsrc`.

- [x] Test: hai video giống thông số, tổng thời lượng đúng, không mã hoá lại.
- [x] Test: khác độ phân giải → ra đúng kích thước video đầu.
- [x] Test: một video không tiếng → đầu ra vẫn có tiếng liền mạch.
- [ ] Giao diện kéo thả, đổi thứ tự (theo mẫu ghép audio).

## 13. Chèn cứng phụ đề

**Tệp:** `Models/ConversionPreset.cs`, `FfmpegAudioConverterService.cs`; test `Tests/HardSubtitleTests.cs`.

**Giao diện code:** `ConversionPreset.BurnInSubtitle` (bool). Nguồn là phụ đề ngoài đã gắn, hoặc track đã chọn.

Cách làm: chép phụ đề vào thư mục tạm với tên ASCII (`sub.srt`) và tham chiếu tên ngắn, tránh phải escape đường dẫn Windows trong bộ lọc. Phụ đề ảnh (PGS/VobSub) dùng `overlay`.

- [x] Test: khung hình có phụ đề khác khung hình không có phụ đề.
- [x] Test: tệp nguồn tên `Phim [tập 1], bản 'đẹp'.mkv`.
- [x] Test: không còn track phụ đề rời khi đã chèn cứng; xác minh đầu ra không báo thiếu phụ đề.

## 14. Xuất GIF từ video

**Tệp:** `Services/GifExportService.cs`; test `Tests/GifExportTests.cs`.

**Giao diện code:** `Task<string> ExportAsync(string input, TimeSpan start, TimeSpan duration, int width, int fps, string outputDirectory, CancellationToken token)`. Mặc định rộng 480, 12 khung/giây; giới hạn thời lượng 60 giây.

- [x] Test: ra GIF nhiều khung, đúng chiều rộng.
- [x] Test: thời lượng quá 60 giây bị từ chối với thông báo rõ.
- [x] Nút "Xuất GIF" trên màn hình cắt video (dùng lại hai mốc của hạng mục 11).

## 15. Tốc độ, âm lượng, logo

**Tệp:** `Models/ConversionPreset.cs`, `FfmpegAudioConverterService.cs`, `VerifyConvertedOutputAsync`; test `Tests/VideoAdjustTests.cs`.

**Giao diện code:** `ConversionPreset.PlaybackSpeed` (0,25–4,0; mặc định 1), `VolumeGainDb` (−30 đến +30; mặc định 0), `LogoPath`, `LogoPosition` (dùng `OverlayPosition` của hạng mục 8).

Tốc độ: `setpts=PTS/S` cho hình, chuỗi `atempo` (mỗi nấc trong 0,5–2,0) cho tiếng. Logo cần `-filter_complex`.

- [x] Test: tốc độ 2× → thời lượng còn một nửa và qua được bước xác minh.
- [x] Test: 4× sinh đúng `atempo=2,atempo=2`.
- [x] Test: +6 dB làm mức đỉnh tăng khoảng 6 dB.
- [x] Test: thanh tiến độ và ước tính dung lượng (hạng mục 4) tính theo thời lượng sau khi đổi tốc độ.

---

# Đợt 4 — Việc lớn

## 16. Phụ đề tự động từ giọng nói (Whisper)

Bộ lọc `whisper` có sẵn trong FFmpeg đi kèm; chỉ cần tải mô hình.

**Tệp:** `Services/WhisperModelStore.cs`, `Services/SpeechToSubtitleService.cs`, `ViewModels/MainViewModel.Speech.cs`; test `Tests/SpeechToSubtitleTests.cs`.

**Giao diện code:**
- `Task<string> WhisperModelStore.EnsureAsync(WhisperModel model, IProgress<double> progress, CancellationToken token)`
- `Task<string> TranscribeAsync(string media, string modelPath, string language, string outputSrt, IProgress<double>? progress, CancellationToken token)`

Mô hình lưu trong `%LOCALAPPDATA%\VTMediaConvert\AI\whisper`: "Nhanh" (small, khoảng 0,5 GB) và "Chính xác" (large-v3-turbo, khoảng 1,6 GB). Ngôn ngữ mặc định `vi`.

- [ ] Thử nghiệm: đo chất lượng tiếng Việt và tốc độ trên máy bạn với hai mô hình.
- [ ] Test: dựng đúng tham số bộ lọc; đường dẫn có tiếng Việt chạy được.
- [ ] Test: tải sai SHA-256 bị từ chối, tải dở được dọn.
- [ ] Nút "Tạo phụ đề" trên hàng đợi video; tuỳ chọn gắn luôn vào mục đó.

## 17. Tự động cập nhật

Phần kiểm tra chữ ký và script đóng gói đã ký manifest đã xong.

**Cần bạn cung cấp:** địa chỉ HTTPS để đặt bản phát hành (ví dụ GitHub Releases), và một cặp khoá RSA. Khoá riêng giữ ngoài dự án, trỏ bằng biến `VTMC_UPDATE_SIGNING_KEY`.

- [ ] Điền `AppUpdateService.TrustedPublisherPublicKeyPem` và URL manifest mặc định.
- [ ] Đóng gói bản thử, đưa lên máy chủ, cập nhật từ bản cũ.
- [ ] Thử sửa một byte trong manifest → ứng dụng phải từ chối.
- [ ] Ghi quy trình vào `docs\RELEASE_CHECKLIST.md`.

## 18. Nâng cấp video bằng AI

**Thử nghiệm trước (1 ngày):** chạy Real-ESRGAN trên 300 khung hình 720p, đo thời gian và dung lượng tạm. Một phim 90 phút 24 khung/giây có khoảng 130.000 khung hình; nếu máy mất hơn vài giờ thì chỉ nên hỗ trợ clip ngắn. **Quyết định làm tiếp hay không dựa trên số đo này.**

**Tệp:** `Services/AiVideoUpscaleService.cs`, mở chế độ video trong `ViewModels/MainViewModel.AI.cs`.

Cách làm: chia video thành đoạn 10 giây → tách khung hình → Real-ESRGAN cả thư mục → ghép lại → nối các đoạn và chép tiếng gốc. Đoạn đã xong được giữ để chạy tiếp sau khi dừng.

- [ ] Test: clip 2 giây ra đúng kích thước gấp đôi, đủ số khung, còn tiếng.
- [ ] Kiểm tra dung lượng trống trước khi chạy; hiện thời gian dự kiến sau đoạn đầu.
- [ ] Huỷ và chạy tiếp được.

---

# Phát hành sau mỗi đợt

- [ ] Tăng version ở 4 trường trong `VTMediaConvert.csproj` và trong `VTMediaConvert.iss`.
- [ ] Làm theo `docs\RELEASE_CHECKLIST.md`, đóng gói bằng `.\installer\build_installer.ps1`.
- [ ] Cập nhật hướng dẫn sử dụng và `docs\THIRD_PARTY_NOTICES.md` (đợt 4 thêm mô hình Whisper).

# Việc cần bạn quyết định hoặc chuẩn bị

| Khi nào | Việc |
|---|---|
| Trước đợt 1 | Đồng ý tạo kho git cho dự án |
| Trước đợt 2 | 2–3 ảnh HEIC thật từ iPhone |
| Trước đợt 4 | Địa chỉ phát hành và khoá ký; xem kết quả thử nghiệm hạng mục 16 và 18 |
