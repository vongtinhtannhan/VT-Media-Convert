# Báo cáo rà soát lại — VT Media Convert 1.0.21

Ngày: 2026-11-24

## Kết luận

Build sạch (0 cảnh báo), **182/182 test qua** trước khi sửa. Rà soát tập trung vào mã mới sau báo cáo 2026-11-23 (single-instance, dòng lệnh, rip Audio CD, AccurateRip, MusicBrainz) và phát hiện **4 lỗi mới** bằng cách đọc mã. Cả 4 đã được sửa trong 1.0.21; sau khi sửa **187/187 test qua** (không tính test WPF smoke `MainWindow_InitializesAndSwitchesTabsOnStaThread`, test này treo khi bản VT Media Convert đã cài đang chạy trên máy).

Mức độ: **Đọc code** = suy ra từ mã, chưa chạy trên phần cứng thật.

## 1. Timeout mạng bị coi là "người dùng hủy" — Đọc code, mức trung bình–cao

- **Vị trí:** `Services/AudioCd/AudioCdRipService.cs` (tra MusicBrainz trong `ReadMetadataAsync`, tra AccurateRip trong `RipAsync`) và `ViewModels/MainViewModel.AudioCd.cs` (`LookupDiscImageMetadataAsync`).
- **Nguyên nhân:** các `catch` dùng `when (ex is not OperationCanceledException)`. Timeout của `HttpClient` ném `TaskCanceledException`, là lớp con của `OperationCanceledException`, nên không bị bắt.
- **Hậu quả:**
  - Nạp đĩa: MusicBrainz quá 20 giây → app báo "Đã hủy đọc đĩa", không dùng CD-Text dự phòng, đĩa không được nạp. Với ảnh đĩa, cả vòng tra cứu bị dừng.
  - Rip đĩa: AccurateRip timeout **sau khi đã rip xong mọi track** → `RipAsync` thoát trước khi ghi `.cue` và `.log`, app báo "Đã hủy rip CD". FLAC vẫn còn nhưng thiếu CUE/log.
- **Cách sửa:** đổi điều kiện thành `when (!cancellationToken.IsCancellationRequested)`. Chỉ khi token thật sự bị hủy mới coi là hủy.

## 2. Đĩa 2 ghi đè đĩa 1 khi rip bản phát hành nhiều đĩa — Đọc code, mức trung bình (mất dữ liệu)

- **Vị trí:** `AudioCdRipService.RipAsync`.
- **Nguyên nhân:** thư mục album chỉ là `"{AlbumArtist} - {Album}"`, không dùng `DiscNumber` dù MusicBrainz đã cung cấp. Hai đĩa của cùng bản phát hành thường trùng tên album.
- **Hậu quả:** FFmpeg chạy với `-y`, nên FLAC, `.cue`, `.log` của đĩa 1 bị ghi đè không báo.
- **Cách sửa:** thêm `BuildAlbumFolderName`, thêm hậu tố ` (Disc N)` khi `DiscCount > 1`. Đĩa đơn giữ nguyên tên.

## 3. FLAC dở dang không bị xóa khi hủy hoặc lỗi — Đọc code, mức thấp–trung bình

- **Vị trí:** `AudioCdRipService.RipAsync`, khối `finally` chỉ xóa `.pcm` tạm.
- **Hậu quả:** hủy giữa lúc mã hóa để lại file `NN - Tên.flac` bị cắt cụt, trông như track đã xong.
- **Cách sửa:** `catch` xóa `flacPath` rồi ném lại lỗi. Các track đã hoàn tất không bị ảnh hưởng.

## 4. `--help` vẫn mở cả ứng dụng — Đọc code, mức thấp

- **Vị trí:** `App.xaml.cs` `OnStartup`.
- **Hậu quả:** chạy `VTMediaConvert.exe --help` lần đầu hiện hộp thoại hướng dẫn rồi vẫn mở cửa sổ chính.
- **Cách sửa:** gọi `Shutdown()` và thoát ngay sau hộp thoại. Không có unit test vì nằm trong `App.OnStartup`; kiểm tra bằng cách chạy `VTMediaConvert.exe --help`.

## Test hồi quy mới (`Tests/AudioCdTests.cs`)

- `ReadMetadata_MusicBrainzTimeout_FallsBackInsteadOfBeingTreatedAsCancel`
- `ReadMetadata_UserCancel_StillPropagates`
- `Rip_AccurateRipTimeout_StillWritesCueAndLog`
- `AlbumFolder_MultiDisc_IncludesDiscNumberSoDiscsDoNotOverwrite`
- `Rip_FailedEncode_LeavesNoTruncatedFlac` (có thể qua cả khi chưa sửa, vì FFmpeg có thể không tạo file FLAC khi ảnh bìa hỏng)

## Đã kiểm và thấy đúng

- Ghi file nguyên tử của `ConversionQueueStore`, `UserSettingsStore`.
- Cách truyền tham số tiến trình FFmpeg (không có nguy cơ treo stderr), `QuoteCommandArgument`, mount ISO bằng PowerShell `-EncodedCommand`.
- Pipe single-instance giới hạn `CurrentUserOnly`.
- Phân tích dBAR của AccurateRip, giới hạn 1 request/giây của MusicBrainz.
- Dọn `.wav`/`.pcm` tạm khi khởi động.

## Chưa rà soát

`SecureTrackReader` và `CdDriveReader` (cần ổ đĩa thật để kiểm chứng), `TrayIconService`, `WatchFolderService`, `AppUpdateService`. NVENC vẫn chưa kiểm chứng trên GPU NVIDIA (xem báo cáo 2026-11-23, mục 5).

## Kiểm tra tính năng GPU (AMD RX 5300M, AMF, FFmpeg 9.0.1)

Kiểm chứng trên phần cứng thật bằng mã hóa clip 1080p và đo PSNR. **Lưu ý phương pháp:** phép so PSNR phải chuẩn hóa timestamp (`setpts=N/FPS/TB`) cho cả hai đầu vào; không chuẩn hóa thì filter ghép sai khung hình và cho số sai (lần đo đầu của tôi đã bị nhiễu vì lý do này).

Chạy ổn: phát hiện encoder (H.264/HEVC AMF qua, AV1 AMF bị loại đúng vì card không có, NVENC/QSV lỗi gọn), mã hóa CQP/bitrate/scale, 4 tiến trình AMF song song.

### G1. AMF làm lệch hình khi nguồn không gắn thẻ màu — Đã xác nhận, mức trung bình–cao
- **Hiện tượng:** không có thẻ màu tường minh ở đầu ra, AMF tự chuyển đổi ma trận màu: PSNR so với nguồn chỉ ~23,7 dB (x264 đạt 41–45 dB), bất kể QP 10 hay 23. Màu bão hòa lệch rõ (xanh lá sẫm hơn). Nguồn đã gắn thẻ BT.709 thì không bị.
- **Sửa:** `BuildAmfColorArguments` luôn đặt `-colorspace/-color_primaries/-color_trc/-color_range` tường minh: sao chép thẻ của nguồn, điền phần thiếu theo độ phân giải (HD = BT.709, SD = BT.601), dải `tv`/`pc` theo nguồn. Áp dụng cả cho rip đĩa (DVD = BT.601, Blu-ray = BT.709). `MediaProbeResult` có thêm `ColorSpace`/`ColorRange`.
- **Kiểm chứng:** với thẻ tường minh AMF giữ nguyên dữ liệu (HD 42 dB, SD 48,8 dB).

### G2. Số CRF bị dùng làm QP của AMF — Đã xác nhận, mức thấp–trung bình
- **Hiện tượng:** `-qp_p/-qp_i = CRF` cho file lớn hơn x264/x265 cùng mức "23".
- **Sửa:** `MapCrfToAmfQp`: H.264 = CRF + 7, HEVC = CRF + 5, AV1 giữ nguyên (không có phần cứng để đo). Hệ số đo trên một clip 1080p tổng hợp, nên chỉ là xấp xỉ.

### G3. Không dự phòng khi GPU lỗi; kết quả "không có GPU" bị cache sai — Đọc code + test
- **Sửa:** khi mã hóa phần cứng thất bại (và lỗi không phải lỗi tệp/đĩa), tệp được mã hóa lại bằng CPU; nếu CPU thành công thì GPU bị tắt cho phần còn lại của phiên (log `GPU`, sự kiện `HardwareEncodingDisabled` cập nhật huy hiệu). Lịch sử ghi đúng `GpuUsed` theo lần chạy. Thời gian thử encoder tăng 2,5 s → 8 s và kết quả quá thời gian không còn bị cache cho cả phiên.

### Kết quả đầu-cuối (qua chính mã của app, 1080p, CRF 23)

| | Trước sửa | Sau sửa | CPU |
|---|---|---|---|
| H.264 AMF | 14,8 MB / 23,7 dB | 9,1 MB / 44,1 dB / 7,0 s | 8,7 MB / 44,9 dB / 10,6 s |
| HEVC AMF | 15,7 MB / 23,8 dB | 11,8 MB / 45,6 dB / 5,9 s | 11,3 MB / 46,4 dB / 86 s |

Test hồi quy mới: `Tests/GpuHardwareTests.cs` (30 case, gồm 3 test chạy chuyển đổi thật cho đường dự phòng CPU). Tổng 217/217 test qua.

Chưa kiểm chứng: NVENC, QSV, AV1 AMF (không có phần cứng). H.264 AMF vẫn ghi thẻ `bt709/unknown/unknown` dù đã đặt đủ ba thẻ (HEVC ghi đủ); không ảnh hưởng dữ liệu hình.

## Phát hành

Phiên bản 1.0.21 gồm 4 sửa lỗi rip CD/`--help`. Phiên bản **1.0.22** thêm các sửa GPU (G1–G3) ở trên. Cả hai đổi ở `VTMediaConvert.csproj` và `VTMediaConvert.iss`; bản cài đặt được tạo bằng `installer\build_installer.ps1`.
