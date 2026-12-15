# Báo cáo rà soát chức năng — VT Media Convert 1.0.20

Ngày: 2026-11-23 · FFmpeg dùng để kiểm chứng: 9.0.1 (tools\ffmpeg.exe)

## Kết luận

Các luồng chính (nhập file, hàng đợi song song, tạm dừng/hủy, chuyển đổi audio/video cơ bản, rip DVD/Blu-ray, ảnh, sửa audio, watch folder) **chạy đúng logic**. Bộ test có **133/133 test qua**. Tuy nhiên có **3 lỗi đã tái hiện được** và một số lỗi khác phát hiện qua đọc code.

Mức độ: **Đã xác nhận** = đã chạy lại bằng FFmpeg hoặc test và thấy lỗi · **Đọc code** = suy ra từ mã, chưa chạy · **Chưa kiểm chứng** = cần phần cứng hoặc dữ liệu thật.

## 1. Chuẩn hóa âm lượng (loudnorm) làm đổi tần số lấy mẫu — Đã xác nhận, mức cao

- **Vị trí:** `Services/FfmpegAudioConverterService.cs` `BuildAudioFilters` (filter `aresample` đặt **trước** `loudnorm`). Tương tự ở `Services/AudioEditService.cs:211` (ghép file với chuẩn hóa).
- **Hiện tượng:** FFmpeg loudnorm luôn xuất 192 kHz, kể cả ở chế độ 2-pass `linear=true`. Vì bộ resample đứng trước, tần số người dùng chọn bị ghi đè.
- **Tái hiện:** WAV 44.1 kHz/16-bit → FLAC, chọn 44.1 kHz + chuẩn hóa → đầu ra **192000 Hz, s32 (24 bit)**. Dual-pass sang WAV cũng ra 192000 Hz.
- **Hậu quả:** FLAC/WAV/ALAC to gấp ~4–6 lần và sai thông số. MP3/AAC/Opus bị FFmpeg tự hạ về tần số encoder hỗ trợ (thường 48 kHz), không phải tần số đã chọn.
- **Cách sửa:** đặt `aresample` **sau** `loudnorm`. Khi người dùng để "Gốc" thì resample về tần số nguồn (`item.SampleRate`).

## 2. MP4 có phụ đề → MKV với "tất cả phụ đề tương thích" bị lỗi — Đã xác nhận, mức trung bình

- **Vị trí:** `BuildFfmpegArguments`. Với MKV, `-map 0:s?` + `-c:s copy` được dùng mà không probe codec phụ đề.
- **Tái hiện:** MP4 có phụ đề `mov_text` → MKV: `Subtitle codec mov_text is not supported`, thoát lỗi, không ghi được file.
- **Cách sửa:** khi xuất MKV, chuyển `mov_text` sang `srt` (hoặc `ass`) thay vì `copy`.

## 3. Tải bản cập nhật hợp lệ vẫn thất bại — Đã xác nhận (lỗi tiềm ẩn)

- **Vị trí:** `Services/AppUpdateService.cs:87-92`. `File.OpenRead(temporaryPath)` vẫn đang mở khi gọi `File.Move`.
- **Tái hiện:** test tạm với manifest đã ký đúng và hash đúng → `IOException: The process cannot access the file because it is being used by another process`.
- **Hiện chưa ảnh hưởng người dùng** vì cập nhật trong app đang tắt (chưa có public key). Khi bật lên thì chức năng này sẽ luôn hỏng.
- **Cách sửa:** đóng stream trước khi `File.Move`. Thêm test cho luồng thành công (hiện chỉ có test các trường hợp bị từ chối).

## 4. File WAV tạm từ ảnh đĩa (ISO/BIN/NRG) không được dọn — Đọc code, mức trung bình

- Khi nhập ảnh đĩa, **toàn bộ track được trích ngay** ra `%TEMP%\VTMediaConvert\disc-tracks` (~700 MB mỗi CD).
- File tạm chỉ bị xóa khi người dùng xóa mục khỏi hàng đợi (`RemoveSelected`/`ClearAll`/`RemoveItem`). `Dispose()` khi thoát app không xóa, và cũng không có bước dọn lúc khởi động. Hàng đợi khôi phục cũng không lưu các mục này, nên file tạm bị bỏ lại vĩnh viễn.
- **Cách sửa:** xóa `TemporarySourcePath` trong `Dispose`, và dọn thư mục `disc-tracks` cũ khi khởi động.

## 5. NVENC dùng `-cq` mà không có `-b:v 0` — Chưa kiểm chứng (cần GPU NVIDIA)

- `-cq` + `-preset p4` nhưng không đặt `-b:v 0`. NVENC mặc định giới hạn bitrate trung bình ~2 Mbps, nên chế độ CRF có thể bị bó chất lượng ở 1080p/4K.
- **Cách sửa:** thêm `-b:v 0` (và `-rc vbr`) khi dùng `-cq`. Áp dụng cho cả `DiscRipService`.

## 6. Watch folder có thể tự nhập lại file đầu ra — Đọc code, mức thấp–trung bình

- Chỉ bỏ qua file trùng `OutputFilePath` của các mục **đang có trong hàng đợi**. Nếu thư mục đầu ra nằm trong thư mục theo dõi (hoặc "lưu cạnh file nguồn" đang bật), sau khi xóa hàng đợi hoặc khởi động lại, file đầu ra có thể bị nhập và chuyển đổi tiếp ("song (1).mp3"…).
- **Cách sửa:** loại trừ thư mục đầu ra khỏi watcher, hoặc cảnh báo khi cấu hình chồng nhau.

## 7. Lỗi nhỏ / hiển thị

| Vị trí | Vấn đề |
|---|---|
| `MainViewModel.cs` `ConvertBatchAsync` | Dòng trạng thái video hiện "sang MP3 (.mp4)" vì dùng `activePreset.Format` cho cả chế độ video. |
| `MainViewModel.cs` `ConvertBatchAsync` | Luôn hiện "Xuất sắc! Đã chuyển đổi thành công 0/5…" kể cả khi tất cả đều lỗi. |
| `DiscRipService.BuildRipFfmpegArguments` (remux) | `-analyzeduration/-probesize` đặt **sau** `-i` nên không có tác dụng (FFmpeg bỏ qua, không lỗi). |
| `ImageConversionService` resize | Ảnh JPEG thu nhỏ có SAR lẻ (vd. 1216:1215). Nên thêm `setsar=1`. Các preset "Max1080"… là giới hạn **cạnh dài**, tên enum hiển thị thô trên UI. |
| `ImageConversionService` | FFmpeg không chép EXIF sang ảnh đầu ra, nên tùy chọn "giữ EXIF" thực tế vẫn mất EXIF. Xoay ảnh theo EXIF orientation chưa kiểm chứng. |

## Đã kiểm và thấy đúng

- Ghép lệnh FFmpeg cho MP3/FLAC/AAC/Opus/OGG/WAV/ALAC, bit depth, ảnh bìa, metadata, chapter, chọn track audio/phụ đề, kiểm tra WebM.
- Hàng đợi: giới hạn song song, tạm dừng/tiếp tục, hủy, tự thử lại (bỏ qua lỗi không nên thử lại), giữ chỗ tên file đầu ra không trùng, kiểm tra quyền ghi và dung lượng trước khi chạy.
- Khôi phục hàng đợi sau khi khởi động lại.
- Rip DVD theo title/PGC (dvdvideo), Blu-ray theo MPLS (concat với inpoint/outpoint).
- Cài Real-ESRGAN có kiểm tra SHA-256. Cập nhật app từ chối manifest không có chữ ký hợp lệ.
- Nhập NRG (đã sửa ở 1.0.20): NER5/NERO, DAOX/DAOI/ETN2/ETNF, sector 2448.

## Trạng thái sau khi sửa (2026-11-23)

Tất cả mục 1–7 đã được sửa. Test hồi quy nằm trong `Tests/AuditFixRegressionTests.cs`.

| Mục | Cách sửa | Kiểm chứng |
|---|---|---|
| 1 | `aresample` đặt sau `loudnorm`. Để "Gốc" thì resample về tần số nguồn (DSD = 1/8 tần số DSD). Nguồn 16-bit giữ 16-bit cho FLAC/ALAC. Trình sửa audio: thêm `aresample` sau loudnorm khi ghép. | FFmpeg: 44.1 kHz/16-bit vào → 44100 Hz s16, −16.0 LUFS |
| 2 | Probe phụ đề cả khi xuất MKV; `mov_text`/`tx3g` → `-c:s:N srt`; MKV giữ cả phụ đề ảnh. | FFmpeg: MP4 mov_text → MKV subrip |
| 3 | Đóng stream hash trước `File.Move`. | Test tải bản cập nhật hợp lệ thành công |
| 4 | Xóa WAV tạm khi thoát (`Dispose`) và dọn `disc-tracks` khi khởi động. | Đọc code |
| 5 | NVENC: `-rc vbr -cq N -b:v 0` (converter + rip đĩa). | Test tham số; chưa chạy trên GPU NVIDIA |
| 6 | Nhớ các file đầu ra đã tạo trong phiên; bỏ qua thư mục đầu ra con của thư mục theo dõi; cảnh báo khi cấu hình chồng nhau. | Đọc code |
| 7 | Trạng thái video ghi container/codec; thông báo hoàn tất theo kết quả thật; `-analyzeduration/-probesize` đặt trước `-i`; `setsar=1` khi resize ảnh; tooltip EXIF nói rõ giới hạn. | Test tham số |

Kết quả: 142/142 test qua (không tính test WPF smoke). Test `MainWindow_InitializesAndSwitchesTabsOnStaThread` bị treo khi VT Media Convert đã cài đang chạy trên máy: mutex single-instance hiện hộp thoại "đang chạy" và hộp thoại đó chặn test. Cần đóng app rồi chạy lại test này.

## Đề xuất thứ tự sửa (ban đầu)

1. Loudnorm/tần số lấy mẫu (mục 1).
2. Phụ đề MKV (mục 2).
3. Dọn file tạm ảnh đĩa (mục 4).
4. File.Move trong cập nhật (mục 3), kèm test.
5. NVENC `-b:v 0` (mục 5), sau đó kiểm tra trên máy có GPU NVIDIA.
6. Watch folder và các lỗi hiển thị.
