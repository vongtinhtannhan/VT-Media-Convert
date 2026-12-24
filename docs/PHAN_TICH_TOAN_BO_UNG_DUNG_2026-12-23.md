# Phân tích toàn bộ ứng dụng VT Media Convert (23/12/2026)

Phạm vi: phiên bản 1.0.32, commit `4899b94`. Mục tiêu: tìm lỗi, tối ưu hiệu năng, đề xuất nâng cấp dựa trên tính năng đã có.

## 1. Tóm tắt

- Bộ kiểm thử hiện có: **422/422 qua**. Các lỗi dưới đây nằm ngoài phạm vi bộ kiểm thử.
- **4 lỗi nên sửa trước**: B1 (preset tùy chỉnh thành video), B2 (cắt mất hình video dọc, có thể mất luôn tệp gốc), B3 (GPS còn trong PNG), B4 (một tệp 10-bit tắt GPU cả phiên).
- Tối ưu lợi nhất: P1. Hàng đợi âm thanh đang bị giới hạn 2 luồng do một cờ GPU không liên quan; đổi lên 4 luồng nhanh hơn khoảng 1,65 lần trong phép đo.
- **Cập nhật 24/12/2026:** nhóm 1 (B1, B2, B3, B8, P1, P2), nhóm 2 (B4, B5, B6, B7, B10, B11) và nhóm 3 (N1, B9, N2, B12, N5, P3) đã sửa, xem mục 7, 8 và 9. Phần mô tả lỗi bên dưới giữ nguyên hiện trạng lúc phân tích, số dòng theo commit `4899b94`.

**Cách kiểm chứng.** "Đã chạy" nghĩa là tái hiện được bằng mã thật của ứng dụng cùng FFmpeg 9.0.1 đi kèm, trong một dự án thử nghiệm riêng ở thư mục tạm. "Đọc mã" nghĩa là suy ra từ mã nguồn, chưa chạy. Máy thử: 12 luồng CPU, GPU AMD.

**Chưa rà soát:** `DiscRipService`, `Services/AudioCd/*`, `AiImageService`, `MidiTranscriptionService`, `HeicDecoder`, `TrayIconService`, và giao diện khi ứng dụng chạy thật (không mở cửa sổ ứng dụng).

## 2. Lỗi

### Mức cao

| # | Lỗi | Vị trí | Kiểm chứng |
|---|---|---|---|
| B1 | Tùy chỉnh âm thanh bị đổi sang preset khác loại | `ViewModels/MainViewModel.cs:1099` | Đã chạy |
| B2 | Tự cắt viền đen làm mất hình của video quay dọc | `Services/FfmpegAudioConverterService.cs:1378` | Đã chạy |
| B3 | "Xoá EXIF" vẫn để lại tọa độ GPS khi xuất PNG | `Services/ImageConversionService.cs:111` | Đã chạy |
| B4 | Một tệp 10-bit hoặc 4:4:4 làm tắt GPU cho cả phiên | `Services/FfmpegAudioConverterService.cs:115`, `:134` | Đã chạy (AMD) |

**B1.** `SyncCustomSettingsToPreset` so khớp với preset có sẵn nhưng chỉ so các trường âm thanh, không so `TargetMediaType`, `IsAudioExtraction`, `IsStreamCopy`. Các preset video giữ giá trị âm thanh mặc định, nên bị khớp nhầm.
- Cách gặp: chọn "FLAC — Giữ nguyên Hi-Res", mở tùy chỉnh, đổi định dạng sang MP3 320k, bấm Áp dụng.
- MP3 320k, giữ nguyên tần số và độ sâu bit → chọn "MP4 • H.264 Phổ thông". Chạy thật với tệp FLAC: **thất bại**, tên tệp ra là `song.mp4`.
- AAC 320k, giữ nguyên → chọn "Trích xuất Âm thanh Lossless (Stream Copy)". Chạy thật với tệp FLAC: **thất bại**.
- Hướng sửa: chỉ xét preset có `TargetMediaType == Audio`, không phải trích xuất, không stream copy. Thêm test cho cả hai trường hợp.

**B2.** Vùng cắt do `cropdetect` trả về tính theo hình **đã xoay** (720x1280), nhưng giới hạn lấy từ `item.VideoWidth/VideoHeight` là kích thước **chưa xoay** (1280x720).
- Video điện thoại 720x1280 ra **720x720**, mất gần một nửa hình. Tắt tự cắt thì ra đúng 720x1280.
- Tệp ra vẫn được coi là đầy đủ (`OutputDiscardedContent = false`). Bộ lọc xoá tệp gốc **chọn xoá** tệp nguồn này. Nếu người dùng bật xoá file gốc (nhất là xoá vĩnh viễn) thì mất dữ liệu.
- Hướng sửa: dùng `DisplayWidth/DisplayHeight` từ ffprobe, hoặc kích thước do chính cropdetect thấy.

**B3.** `-map_metadata -1` không xoá EXIF mà FFmpeg chuyển qua dạng dữ liệu kèm khung hình. Ảnh thử có tên máy và tọa độ GPS; bản PNG xuất ra **còn nguyên cả hai** dù đã bật xoá. JPEG, WebP, AVIF, BMP, TIFF không còn EXIF.
- Mặt ngược lại: khi **tắt** xoá EXIF, chỉ PNG giữ được EXIF; năm định dạng kia vẫn mất.
- Hướng sửa: loại dữ liệu EXIF kèm khung hình khi xoá, và ghi lại EXIF cho JPEG/WebP khi người dùng muốn giữ. Kiểm tra lại bằng cách đọc tệp ra.

**B4.** Converter không đặt định dạng điểm ảnh cho H.264.
- AMF từ chối nguồn 10-bit → chuyển sang CPU → `DisableHardwareEncoding` tắt GPU **cho mọi tệp sau**, kể cả tệp 8-bit trước đó chạy GPU bình thường.
- Tệp CPU tạo ra là H.264 High 10 hoặc High 4:4:4, nhiều TV và điện thoại không phát được, trong khi preset ghi "Tương thích 100% thiết bị".
- Hướng sửa: thêm `format=yuv420p` cho H.264 (HEVC/AV1 có thể giữ 10-bit); chỉ tắt GPU cả phiên khi lỗi không do định dạng của tệp.

### Mức trung bình

| # | Lỗi | Vị trí | Kiểm chứng |
|---|---|---|---|
| B5 | Bản cài đặt không kèm `ffprobe`; bộ đọc dự phòng trả sai thông tin | `VTMediaConvert.csproj:49`, `Services/FfprobeService.cs:162` | Đã chạy |
| B6 | Ảnh trong suốt ra nền đen | `Services/ImageConversionService.cs` | Đã chạy |
| B7 | HEVC trong MP4 gắn nhãn `hev1`; MP4 để chỉ mục ở cuối tệp | `Services/FfmpegAudioConverterService.cs:784` | Đã chạy (nhãn, vị trí chỉ mục) |
| B8 | Bấm hủy khi đang nhập tệp gây hộp thoại lỗi | `ViewModels/MainViewModel.cs:1378` | Đã chạy |
| B9 | Tự tắt máy phải chờ người dùng bấm xác nhận | `ViewModels/MainViewModel.cs:3331` | Đọc mã |
| B10 | Tệp CUE không phải UTF-8 bị hỏng chữ và không tìm thấy tệp nhạc | `Services/CueSheetParser.cs:48` | Đã chạy |

**B5.** Khi không có ffprobe trên máy:
- Một video có một track tiếng bị đếm thành **hai**, vì biểu thức đọc cả phần đầu ra. "Tách âm thanh" tách đúng track đầu rồi báo lỗi FFmpeg cho track không tồn tại.
- Không đọc được tốc độ khung hình, góc xoay, định dạng điểm ảnh. "Ghép video" vì vậy nối thẳng các video khác nhau: clip quay dọc bị nằm ngang, và clip 25 + 50 fps sinh cảnh báo thời gian khung hình.
- Hướng sửa: đóng gói `ffprobe.exe` cùng bộ (`FfmpegLocator` đã tìm sẵn trong `tools\`), giới hạn bộ đọc dự phòng ở phần Input, và không nối thẳng khi thiếu thông tin. Bản dựng ffprobe trên máy này nặng khoảng 100 MB.

**B6.** PNG nền trong suốt (điểm ảnh ẩn màu đen) sang JPEG, BMP, AVIF ra **nền đen**. AVIF hỗ trợ trong suốt nhưng bị ép `yuv420p`. Nếu bật xoá ảnh gốc thì mất luôn vùng trong suốt. Hướng sửa: lót nền trắng cho JPEG/BMP, giữ alpha cho AVIF, đánh dấu `OutputDiscardedContent` khi bỏ alpha.

**B7.** Thiết bị Apple thường cần nhãn `hvc1` để phát HEVC (chưa thử trên máy Apple). Chỉ mục ở cuối làm video phát chậm khi mở qua web. Hướng sửa: `-tag:v hvc1` cho HEVC trong MP4/MOV và `-movflags +faststart` cho MP4/MOV.

**B8.** Hủy nhập từ nút "Thêm tệp" hoặc "Thêm thư mục" làm `TaskCanceledException` thoát tới bộ xử lý lỗi chung, hiện "Đã xảy ra lỗi không mong muốn… Tiếp tục sử dụng?". Bấm "Không" thì ứng dụng thoát. Kéo thả đã xử lý đúng. Hướng sửa: bắt ngoại lệ hủy trong `ImportPathsAsync`.

**B9.** Hộp thoại xác nhận chỉ hiện **sau khi** chuyển xong, nên không ai ở máy thì máy không tắt. Tác vụ này còn chạy trước bước xoá file gốc, và lặp lại sau mỗi tệp của Watch Folder. Hướng sửa: xác nhận lúc bật hoặc lúc bắt đầu; cuối cùng chỉ hiện đếm ngược có nút Hủy; chạy sau khi dọn file gốc.

**B10.** CUE mã hóa Windows-1252: "Beyoncé" thành "Beyonc�", và tệp "Café.wav" không được tìm thấy. Ngoài ra mốc thời gian từ 100 phút trở lên (`INDEX 01 100:10:00`) bị đọc thành 0. Hướng sửa: thử UTF-8 nghiêm ngặt rồi mới dùng bảng mã của máy; cho phép số phút 2–3 chữ số.

### Mức thấp

| # | Lỗi | Kiểm chứng |
|---|---|---|
| B11 | WAV đầu ra trên 4 GB có phần đầu sai chuẩn ("output file will be broken"); FFmpeg vẫn đọc được, phần mềm khác có thể không. Thêm `-rf64 auto`. | Chạy FFmpeg trực tiếp |
| B12 | Độ phân giải 1080p phóng to video 640x360 thành 1920x1080, và thu video dọc 1080x1920 còn 608x1080. | Đã chạy |
| B13 | Ngưỡng kiểm tra thời lượng là 5%: phim 2 giờ thiếu 6 phút vẫn được coi là đạt, và tệp gốc có thể bị xoá. | Đọc mã |
| B14 | Lỗi cố định (sai tham số, codec không hợp) vẫn bị tự thử lại. | Đọc mã |
| B15 | `InitializeGpuAsync` tự tìm đường dẫn FFmpeg, trái quy tắc chỉ dùng `FfmpegLocator` (`MainViewModel.cs:1213`). | Đọc mã |

### Đã kiểm tra và loại bỏ

- Hủy chuyển đổi để lại tệp dở: 0/24 lần thử.
- Trình sửa thẻ không lưu Tiêu đề/Track: giao diện không có hai ô này.
- Tệp đã cắt đoạn bị xoá bản gốc: `IsCueTrack` đã chặn.

## 3. Hiệu năng

| # | Vấn đề | Số đo | Hướng sửa |
|---|---|---|---|
| P1 | Hàng đợi âm thanh bị giới hạn 2 luồng vì `UseGpuAcceleration` mặc định bật cho cả preset âm thanh (`MainViewModel.cs:2530`) | 8 FLAC 2,5 phút → MP3 320k: 2 luồng 19,0 s; 4 luồng 11,5 s; 8 luồng 7,4 s | Chỉ tính GPU khi đầu ra là video **và** máy có GPU encoder; cân nhắc tăng trần cho âm thanh |
| P2 | Dự báo thời gian đọc lại toàn bộ `history.jsonl` cho **từng tệp**, trên luồng giao diện; tệp lịch sử không có giới hạn | 1.000 tệp: đứng 2,0 s với 500 dòng; 3,8 s với 5.000 dòng; 30,6 s với 50.000 dòng | Đọc một lần mỗi lượt chạy; giữ tối đa khoảng 2.000 dòng |
| P3 | Thêm và xoá từng dòng, mỗi lần tính lại cả hàng đợi | Xoá 500 dòng 0,24 s; 1.000 dòng 0,62 s; 2.000 dòng 2,63 s (chưa tính phần vẽ giao diện) | Tạm dừng tính tổng khi thao tác hàng loạt, tính một lần ở cuối |
| P4 | Nhập thư mục: phân loại tối đa 25.000 tệp (kể cả đọc CUE) trên luồng giao diện | Chưa đo | Chuyển sang luồng nền |
| P5 | Cùng một tệp bị đọc thông tin nhiều lần trong một lượt chuyển | Chưa đo | Dùng lại kết quả theo đường dẫn, kích thước và ngày sửa |

P1 chỉ đo một lượt, dữ liệu là tiếng ồn tổng hợp; con số thực tế sẽ khác nhưng chiều hướng rõ ràng.

## 4. Đề xuất nâng cấp từ tính năng hiện có

Điểm ưu tiên = (Lợi ích + Rủi ro nếu không làm) × (6 − Công sức), mỗi mục 1–5.

| # | Nâng cấp | Dựa trên | L | R | C | Điểm |
|---|---|---|---|---|---|---|
| N1 | Tự tắt máy không cần người trực, có đếm ngược và nút Hủy | Tác vụ sau chuyển đổi | 4 | 3 | 1 | 35 |
| N2 | Độ phân giải thông minh: "không phóng to" và hiểu video dọc | Preset video | 4 | 3 | 1 | 35 |
| N3 | Giữ tất cả track tiếng khi xuất MKV/MP4 (hiện chỉ giữ một) | Chuyển đổi video | 5 | 3 | 2 | 32 |
| N4 | Watch Folder xử lý cả tệp đã có sẵn khi bật | Watch Folder | 4 | 3 | 2 | 28 |
| N5 | Chỉ chuyển các mục đang chọn | Hàng đợi | 4 | 1 | 1 | 25 |
| N9 | Tự cập nhật (mục 17): đã có mã, còn thiếu địa chỉ phát hành và khóa công khai | Cập nhật | 4 | 3 | 3 | 21 |
| N6 | Ảnh bìa cho Opus và OGG | Giữ ảnh bìa | 3 | 2 | 2 | 20 |
| N7 | Tùy chọn 10-bit cho HEVC/AV1 | Mã hóa video | 3 | 2 | 2 | 20 |
| N8 | Tạo phụ đề tự động bằng Whisper (mục 16 trong kế hoạch) | Phụ đề | 5 | 1 | 4 | 12 |

Không đề xuất lại mục 1–15 trong `KE_HOACH_PHAT_TRIEN_TINH_NANG.md` vì phần lớn đã có.

## 5. Nợ kỹ thuật

- `MainWindow.xaml` 4.239 dòng và `MainViewModel.cs` 3.722 dòng. Nên tách dần khi sửa tính năng liên quan (nhập tệp, chạy hàng đợi), không viết lại một lần.
- Bộ kiểm thử chưa có ca cho: preset tùy chỉnh so với preset video, video có góc xoay kết hợp tự cắt, nguồn 10-bit, EXIF trong tệp ra, và máy không có ffprobe.

## 6. Thứ tự thực hiện đề xuất

1. **Sửa nhanh, ít rủi ro:** B1, B2, B3, P1, P2, B8. (đã sửa 24/12/2026)
2. **Tương thích đầu ra:** B4, B6, B7, B5, B10, B11. (đã sửa 24/12/2026)
3. **Nâng cấp nhỏ:** N1 (kèm B9), N2 (kèm B12), N5, P3. (đã sửa 24/12/2026)
4. **Nâng cấp vừa:** N3, N4, N6, N7, P4, P5.
5. **Dự án lớn:** N9, N8.

Mỗi lỗi nên có một test tái hiện trước khi sửa.

## 7. Kết quả sửa nhóm 1 (24/12/2026)

| # | Đã sửa |
|---|---|
| B1 | Chỉ khớp preset cùng loại. Preset video chỉ khớp với chính nó, và giữ codec, độ phân giải khi bấm Áp dụng. |
| B2 | Giới hạn vùng cắt lấy từ kích thước khung hình mà cropdetect thấy, tức là đã xoay. |
| B3 | Loại riêng dữ liệu EXIF đi kèm khung hình, không đụng tới hồ sơ màu ICC. |
| B8 | Hủy nhập hiện "Đã hủy nhập tệp."; các mục đã thêm được giữ lại. Lệnh `--start` không chuyển đổi nếu việc nhập bị hủy. |
| P1 | Giới hạn luồng của GPU chỉ áp dụng khi hàng đợi có video bật GPU. |
| P2 | Lịch sử đọc một lần mỗi lượt, trên luồng nền. Tệp vượt 2 MB được rút còn 2.000 dòng mới nhất. |

Kiểm thử: 18 ca mới trong `Tests/ReviewDecember23RegressionTests.cs`; toàn bộ 440/440 qua. Chưa thử trên giao diện thật.

Còn lại: phần "tắt xoá EXIF nhưng JPEG/WebP/AVIF/BMP/TIFF vẫn mất EXIF" của B3 chưa sửa.

## 8. Kết quả sửa nhóm 2 (24/12/2026)

| # | Đã sửa |
|---|---|
| B4 | H.264 luôn ra 8-bit 4:2:0, giữ nguyên dải màu đầy đủ của video điện thoại. HEVC và AV1 vẫn giữ 10-bit. Với HEVC/AV1, lỗi GPU ở nguồn 10-bit, 4:2:2 hoặc 4:4:4 không còn tắt GPU cho các tệp sau. |
| B5 | Khi không có ffprobe, chỉ đọc phần đầu vào và đọc thêm định dạng điểm ảnh, profile, tốc độ khung hình, góc xoay. Không nối thẳng video khi thiếu thông tin. Dự án và CI tự đóng gói `tools\ffprobe.exe` nếu có; script tạo bộ cài cảnh báo nếu thiếu. |
| B6 | JPEG và BMP có nền trắng thay cho vùng trong suốt, và ảnh gốc không bị tự xoá. AVIF giữ được trong suốt. Ảnh có kênh alpha nhưng đục hoàn toàn không bị ảnh hưởng. |
| B7 | HEVC trong MP4/MOV dùng nhãn `hvc1`, kể cả khi sao chép luồng. MP4/MOV có chỉ mục ở đầu tệp, gồm cả cắt, ghép video và rip đĩa. |
| B10 | Nhận UTF-8, UTF-16; tệp cũ thử lần lượt các bảng mã và chọn bảng mã khớp với tệp nhạc có thật. Đọc được mốc từ 100 phút trở lên. |
| B11 | WAV có thể vượt 4 GB được ghi với phần đầu RF64. Tệp thường giữ phần đầu WAV cũ. |

**Lỗi mới phát hiện và đã sửa (B16):** tên tệp có dấu cách trong dòng `FILE` của CUE bị cắt ở dấu cách đầu tiên, nên không tìm thấy tệp nhạc.

Kiểm thử: 34 ca mới trong `Tests/ReviewDecember23OutputTests.cs`; toàn bộ 474/474 qua, cả khi có và không có ffprobe. Đã thử GPU AMD thật với H.264 và HEVC từ nguồn 8-bit, 10-bit và 4:4:4.

Chưa làm hoặc chưa thử:
- `tools\ffprobe.exe` bản "full" 9.0.1 đã được thêm vào máy phát triển (cùng gói với `ffmpeg.exe`, đã khớp SHA-256) và được sao chép vào thư mục dựng. Tệp nặng 222 MB, làm bộ cài tăng tối đa khoảng 58 MB. Tệp không nằm trong Git. Chưa dựng lại bộ cài.
- Chưa thử trên thiết bị Apple, GPU NVIDIA/Intel, đĩa thật và giao diện thật.
- AVIF đầu vào có nền trong suốt vẫn bị đọc như ảnh đục.

## 9. Kết quả sửa nhóm 3 (24/12/2026)

| # | Đã sửa |
|---|---|
| N1, B9 | Hỏi xác nhận tắt máy lúc bấm bắt đầu; chọn Không thì vẫn chuyển đổi. Khi xong, ứng dụng tự hiện lên với 60 giây đếm ngược, nút "Hủy tắt máy" và "Tắt ngay". Đếm ngược chạy sau khi dọn tệp gốc, chờ các tác vụ khác xong, và giữ máy không ngủ. |
| N2, B12 | Độ phân giải tính theo cạnh ngắn: video dọc 1080x1920 chọn 720p ra 720x1280. Video nhỏ hơn giữ nguyên kích thước, trừ khi bật "Cho phép phóng to video nhỏ hơn". Đúng cả khi tự cắt viền đen. |
| N5 | Nút "Chuyển mục chọn" trên thanh công cụ và phím `Ctrl+Shift+Enter`. |
| P3 | Xoá, thêm đầu ra, thêm title đĩa và khôi phục hàng đợi chỉ tính tổng một lần. Xoá 2.000 dòng: 2,63 s còn 0,06–0,11 s (chưa tính phần vẽ giao diện). |

Thay đổi hành vi cần biết:
- Lệnh tắt máy không còn ép đóng chương trình khác (`shutdown /s /t 60` có ép đóng). Nếu chương trình khác còn tài liệu chưa lưu, Windows có thể dừng lại để hỏi và máy chưa tắt.
- Lệnh tùy chỉnh cũng được xác nhận lúc bắt đầu; chỉ hỏi lại nếu lệnh bị đổi trong lúc chuyển đổi. Thiếu tệp chương trình thì báo ngay và không bắt đầu.
- Tác vụ "Sau khi xong" không còn chạy sau từng tệp của Watch Folder.
- Khởi động bằng dòng lệnh `--start` không hỏi trước khi tắt máy, chỉ đếm ngược.
- "Chuyển mục chọn" bỏ qua mục đã xong, trừ khi mọi mục được chọn đều đã xong (giống nút Bắt đầu).
- Video ngang rất rộng không cắt viền vẫn theo chiều cao như cũ: 2560x1080 chọn 1080p giữ 2560x1080.

Kiểm thử: 31 ca mới trong `Tests/ReviewDecember23WorkflowTests.cs`; toàn bộ 505/505 qua. Bản dựng Release không có cảnh báo.

Chưa thử: tắt máy thật (test thay lệnh tắt máy bằng lệnh giả) và thao tác trực tiếp trên ứng dụng đang chạy. Giao diện mới xem qua ảnh dựng từ cửa sổ thật, ở bề rộng 980 và 1280.

## 10. ffprobe tải khi cần (24/12/2026)

Thay cho cách đóng gói ở mục 8: bộ cài không còn kèm `ffprobe.exe`. Khi thêm video hoặc mở công cụ cắt/ghép mà máy chưa có ffprobe, ứng dụng hỏi rồi tải gói FFmpeg "essentials" 9.0.1 (111 MB, địa chỉ và SHA-256 ghim trong mã), giữ `ffprobe.exe` ở `%LOCALAPPDATA%\VTMediaConvert\tools`. Không hỏi khi chạy `--start` hoặc Watch Folder.
