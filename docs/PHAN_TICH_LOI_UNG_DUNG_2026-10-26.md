# Phân tích lỗi VT Media Convert — kiểm tra mới ngày 26/10/2026

> **Cập nhật sau sửa lỗi:** Đã sửa F01–F07 trong mã nguồn và bổ sung 16 trường hợp kiểm thử hồi quy. Lượt kiểm thử mới nhất: **97 đạt, 0 lỗi, 0 bỏ qua**. Chi tiết tại [Kết quả sửa lỗi](KET_QUA_SUA_LOI_2026-10-26.md). Nội dung phân tích và hash bên dưới giữ lại để mô tả trạng thái trước khi sửa; harness cũ áp dụng cho bản nguồn trước sửa.

## Kết quả

Phát hiện **7 lỗi có bằng chứng trong mã nguồn hiện tại**: 3 lỗi ưu tiên cao (P1), 4 lỗi mức trung bình (P2). Các lỗi ảnh hưởng đến chất lượng đầu ra, chọn track, chuẩn hóa âm lượng, metadata và xuất theo cấu trúc thư mục.

Đây là lần phân tích mới, không sử dụng báo cáo phân tích trước, lịch sử chuyển đổi, log cũ hoặc dữ liệu media cá nhân để suy ra kết luận. Chỉ đọc mã nguồn, cấu hình dự án, bộ test hiện tại và thực hiện thí nghiệm mới với media tự tạo. Chưa sửa mã ứng dụng.

| Mã | Mức độ | Vấn đề | Cách xác nhận |
| --- | --- | --- | --- |
| F01 | P1 | Remux/Stream Copy video vẫn mã hóa lại | Gọi trực tiếp hàm sinh lệnh đang dùng trong hàng đợi |
| F02 | P1 | WAV với bit depth Original âm thầm xuất 16-bit | Chạy lệnh sinh từ mã hiện tại bằng FFmpeg thật |
| F03 | P1 | Cắt WAV 24-bit làm giảm xuống 16-bit | Gọi trực tiếp `AudioEditService.TrimAsync` |
| F04 | P2 | Tách audio bỏ qua track đã chọn | Gọi trực tiếp hàm sinh lệnh |
| F05 | P2 | Chuẩn hóa hai lượt luôn rơi về một lượt với JSON FFmpeg thông thường | Gọi trực tiếp hàm đo private bằng reflection và đối chiếu stderr mới |
| F06 | P2 | Bỏ chọn giữ metadata nhưng thẻ nguồn vẫn được sao chép | Xuất FLAC, đọc lại metadata bằng FFmpeg |
| F07 | P2 | Mẫu tên có thư mục con không xuất được | Dùng hàm tạo tên thực tế, chạy lệnh FFmpeg và nhận lỗi đường dẫn |

P1: cần ưu tiên sửa vì có thể làm đầu ra suy hao trái với lựa chọn của người dùng. P2: tính năng hoạt động sai trong điều kiện cụ thể, cần sửa sau các lỗi chất lượng.

## Phạm vi và phương pháp

- Dự án hiện tại khai báo phiên bản **1.0.18**, WPF, `net10.0-windows`; SDK chạy kiểm tra: **10.0.401**.
- FFmpeg đi kèm được dùng cho thí nghiệm: **9.0.1-full_build-www.gyan.dev**.
- Đọc luồng nhập file, hàng đợi, tạo lệnh, kiểm tra đầu ra, thiết lập preset, đọc đĩa và các phần liên quan đến ảnh, audio editor, watch folder, lưu/khôi phục hàng đợi và cập nhật.
- Dùng chương trình kiểm chứng riêng ngoài thư mục mã ứng dụng để gọi các hàm hiện tại. Không thay thế thuật toán bằng một bản viết lại khi kiểm tra.
- Tạo WAV mono 96 kHz, PCM 24-bit, dài 2 giây bằng bộ phát sine của FFmpeg; gắn title `FreshAuditMarker` để kiểm tra metadata.
- Chưa kiểm thử tương tác toàn bộ giao diện, chưa có đĩa DVD/Blu-ray thật và chưa kiểm tra mọi GPU/codec/container. Không xem những phần chưa có phát hiện là đã được chứng minh không có lỗi.

## F01 — P1: Chế độ Remux/Stream Copy video vẫn mã hóa lại

**Vị trí:** `ViewModels/MainViewModel.cs:3336`, `Services/FfmpegAudioConverterService.cs:393`, `:424`, `:476`, `:492`.

**Điều kiện:** chọn Remux Lossless khi rip đĩa, hoặc bật `CurrentSettings.IsStreamCopy` trong chế độ video.

**Nguyên nhân:** `ApplyDiscRipModeToSettings` đặt `IsStreamCopy = true` và `TargetMediaType = Video`, nhưng nhánh video của `BuildFfmpegArguments` chọn encoder từ `VideoCodec`, chọn AAC/AC3/Opus cho audio rồi `return`. Kiểm tra `IsStreamCopy` chỉ xuất hiện sau nhánh video nên không được thực thi. Luồng nút rip thực tế gọi `StartConversion`, sử dụng converter này.

**Bằng chứng mới:** gọi builder với `TargetMediaType=Video`, `IsStreamCopy=true`, GPU tắt và các lựa chọn codec mặc định sinh:

```text
REMUX: IsStreamCopy=true -> -c:v libx264, -c:a aac
```

Đây là xác nhận ở cấp bộ sinh lệnh; không phải thí nghiệm rip một đĩa thật. Ngay cả khi chọn `VideoCodec.Copy` thủ công, audio vẫn bị gán encoder thay vì `copy`.

**Ảnh hưởng:** thao tác được gọi là không mất chất lượng thực tế có thể nén lại cả hình và tiếng, tốn thời gian và làm thay đổi nội dung. Các test của `DiscRipService.BuildRipFfmpegArguments` không đủ xác nhận đường đi từ nút giao diện qua converter hàng đợi.

**Hướng sửa:** xử lý remux trước nhánh transcode; giữ mapping track/chapter cần thiết, đặt codec copy cho các luồng yêu cầu, kiểm tra tương thích container. Thêm kiểm thử đường đi từ lệnh rip đến converter thực sự được gọi.

## F02 — P1: WAV với bit depth Original không giữ độ sâu bit

**Vị trí:** `Services/FfmpegAudioConverterService.cs:621` (nhánh WAV).

**Tái hiện:** nhập WAV 24-bit, chọn WAV và `BitDepthOption.Original`, không bật chuẩn hóa âm lượng, rồi xuất.

**Nguyên nhân:** mã chỉ đặt codec PCM khi chọn 16-bit, 24-bit hoặc 32-bit float. Với Original, không đặt codec/sample format theo nguồn; muxer WAV dùng lựa chọn mặc định.

**Kết quả chạy thật từ lệnh do ứng dụng tạo:**

```text
Nguồn: pcm_s24le, 96000 Hz, mono, 24-bit
WAV_ORIGINAL: exit=0
Đầu ra: pcm_s16le, 96000 Hz, mono, s16
```

**Ảnh hưởng:** đầu ra vẫn hợp lệ và có thể được báo hoàn tất nhưng giảm từ 24 xuống 16-bit, trái với lựa chọn Original. Kiểm tra có luồng audio/thời lượng không phát hiện sai khác này.

**Hướng sửa:** ánh xạ định dạng PCM/bit depth nguồn sang codec WAV phù hợp; phân biệt PCM integer và float. Kiểm thử nguồn 16/24/32-bit float và xác minh bit depth thực của đầu ra.

## F03 — P1: Cắt WAV 24-bit luôn đi qua cấu hình xuất 16-bit

**Vị trí:** `Services/AudioEditService.cs:70`, `:231`, `:239`.

**Tái hiện:** gọi `TrimAsync` cắt đoạn 0–1 giây từ WAV 24-bit, chọn đầu ra WAV, fade bằng 0.

**Nguyên nhân:** `TrimAsync` gọi `AddEncodingArgs(args, format, bitrate)` mà không truyền bit depth nguồn. Tham số `sourceBitsPerSample` mặc định bằng 16; nhánh WAV chọn `pcm_s16le`. Đây là nguyên nhân riêng với F02: sửa nhánh WAV trong converter chính không sửa đường cắt audio này.

**Bằng chứng:** gọi service hiện tại hoàn tất, đọc lại file nhận `pcm_s16le`, 96 kHz, mono; nguồn tự tạo là `pcm_s24le`.

**Ảnh hưởng:** mất độ sâu bit khi người dùng chỉ định cắt một đoạn từ bản thu Hi-Res. Luồng ghép đã có cơ chế truyền bit depth, nhưng luồng cắt chưa có.

**Hướng sửa:** đọc thông tin nguồn trước khi xuất, truyền bit depth/định dạng mẫu thực đến bộ chọn encoder; xác minh file sau cắt giữ cấu hình đã cam kết.

## F04 — P2: Tách audio bỏ qua track đã chọn

**Vị trí:** `Services/FfmpegAudioConverterService.cs:492–501`; nơi ghi track đĩa vào hàng đợi: `Services/DiscRipService.cs:1119`.

**Điều kiện:** nguồn có nhiều luồng audio, chọn track thứ hai hoặc cao hơn và xuất audio/Audio Extraction.

**Nguyên nhân:** nhánh audio thông thường luôn dùng `-map 0:a:0`; không đọc `item.SelectedAudioStreamIndex` hoặc `preset.AudioStreamIndex`. Nhánh audio stream copy còn trả về trước đoạn map nên để FFmpeg tự chọn luồng. Trong khi đó nhánh video có dùng chỉ số người dùng chọn.

**Bằng chứng ở cấp builder:**

```text
AUDIO_TRACK: item=1,preset=1 -> -map 0:a:0
```

Chỉ số ordinal 1 là track thứ hai, nhưng lệnh vẫn trỏ track đầu. Thí nghiệm này kiểm tra mapping được sinh, chưa đo âm thanh đầu ra từ đĩa nhiều ngôn ngữ.

**Ảnh hưởng:** file xuất có thể chứa sai ngôn ngữ, commentary hoặc bản mix, dù tác vụ thành công.

**Hướng sửa:** dùng chung quy tắc ưu tiên track cho video, audio encode và audio copy; map tường minh trước khi trả về. Kiểm tra lỗi khi track được yêu cầu không tồn tại.

## F05 — P2: Phân tích loudness hai lượt không đọc được JSON thực tế

**Vị trí:** `Services/FfmpegAudioConverterService.cs:109–111`, `:737–753`, nhánh chọn filter tại `:579`.

**Nguyên nhân:** `ReadMetric` dùng regex tìm số ngay sau dấu `:`. FFmpeg xuất giá trị các metric dưới dạng chuỗi JSON có dấu nháy. Regex không khớp, metric thành `NaN`, hàm đo trả về `null`. Builder dùng filter chuẩn hóa một lượt khi measurement bằng null.

**Bằng chứng mới:** gọi hàm đo hiện tại bằng reflection trên fixture, đồng thời chạy phép đo FFmpeg để đối chiếu:

```text
DUAL_PASS: measureReturnedNull=True, FFmpegExit=0
"input_i" : "-21.75",
"input_tp" : "-18.06",
```

**Ảnh hưởng:** tùy chọn hai lượt vẫn tốn lượt phân tích đầy đủ nhưng không sử dụng kết quả, âm thầm trở về một lượt. Ngoài ra, lượt đo hiện chỉ nhận đường dẫn nguồn, không nhận mapping track hay đoạn cắt; cần xử lý điều này khi sửa parser.

**Hướng sửa:** lấy object JSON và đọc bằng `System.Text.Json`, parse giá trị chuỗi với invariant culture; đo đúng track/đoạn sẽ xuất. Kiểm thử lệnh lượt hai có đủ `measured_I`, `measured_TP`, `measured_LRA`, `measured_thresh` và offset.

## F06 — P2: Bỏ chọn giữ metadata vẫn giữ thẻ từ nguồn

**Vị trí:** `Services/FfmpegAudioConverterService.cs:516`; checkbox: `MainWindow.xaml:491`.

**Tái hiện:** tạo WAV có title `FreshAuditMarker`, chọn xuất FLAC, đặt `PreserveMetadata=false`.

**Nguyên nhân:** khi false, mã chỉ bỏ qua các tham số sao chép/ghi đè metadata. Không thêm `-map_metadata -1`, nên cơ chế sao chép metadata mặc định của FFmpeg vẫn hoạt động.

**Bằng chứng chạy thật:**

```text
METADATA_FALSE: exit=0, markerRetained=True
```

**Ảnh hưởng:** tùy chọn không thực hiện đúng lựa chọn của người dùng; thẻ mà người dùng muốn bỏ vẫn xuất hiện trong file kết quả. Phát hiện này không khẳng định mọi loại metadata của mọi container đều được giữ.

**Hướng sửa:** vô hiệu hóa sao chép metadata khi người dùng bỏ chọn; xác định rõ phạm vi tag toàn file/track/chapter/cover art và kiểm thử tương ứng.

## F07 — P2: Mẫu tên tạo thư mục con dẫn đến lỗi xuất

**Vị trí:** `ViewModels/MainViewModel.cs:2929–2950`, `Services/FfmpegAudioConverterService.cs:94–103`, `:981`; tính năng được mô tả ở `MainWindow.xaml:1030`.

**Tái hiện:** thư mục xuất ban đầu chưa có thư mục artist/album; nhập mẫu `{Artist}/{Album}/{Title}` và chuyển đổi.

**Nguyên nhân:** builder tên giữ dấu phân cách thư mục đúng như tooltip hỗ trợ. Converter chỉ tạo `outputDirectory`, không tạo thư mục cha của đường dẫn đầu ra đầy đủ. `GetUniqueFilePath` giữ đường dẫn con khi file chưa tồn tại nhưng cũng không tạo thư mục.

**Bằng chứng mới:**

```text
NESTED_PATTERN: name=Unknown Artist\Unknown Album\source24
parentExists=False, exit=-2
Error opening output ...\Unknown Artist\Unknown Album\source24.flac:
No such file or directory
```

**Ảnh hưởng:** mẫu tên được giao diện hỗ trợ không dùng được ở lần xuất đầu. Có thể tình cờ chạy được nếu người dùng đã tạo sẵn thư mục.

**Hướng sửa:** tạo thư mục cha của đường dẫn sau khi chuẩn hóa và kiểm tra giới hạn trong thư mục xuất. Khi tên trùng, giữ nguyên phần thư mục thay vì chỉ dùng basename để tạo tên thay thế.

## Kết quả build và kiểm thử hiện có

Chạy mới:

```powershell
dotnet test Tests/VTMediaConvert.Tests.csproj --no-restore --verbosity minimal
```

- Project ứng dụng và project test đều biên dịch thành công trong lượt chạy này.
- Có 5 cảnh báo MSTest analyzer `MSTEST0037` về cách viết assertion; không coi là lỗi vận hành ứng dụng.
- VSTest bị hủy với thông báo `testhost` không kết nối sau 90 giây. **Không có kết luận bộ test pass/fail**, không quy timeout này thành lỗi nghiệp vụ của ứng dụng.
- Chương trình kiểm chứng riêng chạy thành công, exit code 0, tạo được các bằng chứng F01–F07 bên trên. Đây là thí nghiệm tái hiện lỗi, không phải bộ regression test đã chứng minh bản sửa.
- Khi chạy harness, NuGet cảnh báo `NU1900` do không truy cập được nguồn dữ liệu lỗ hổng. Không kết luận các dependency không có lỗ hổng.

## Tài liệu kiểm chứng và nhận diện bản nguồn

Harness và log mới được giữ riêng tại:

- Mã kiểm chứng (tệp cục bộ, không đưa vào kho mã).
- Project kiểm chứng (tệp cục bộ, không đưa vào kho mã).
- Kết quả chạy mới (tệp cục bộ, không đưa vào kho mã).

Có thể chạy lại bằng `dotnet run --project <đường dẫn Audit.csproj> --no-restore`. Harness dùng đường dẫn FFmpeg và project hiện tại trên máy này; cần đổi các đường dẫn nếu chuyển sang máy khác. Mỗi lần chạy tạo/ghi lại fixture tổng hợp trong thư mục riêng của harness.

Thư mục làm việc không phải Git repository trong phiên kiểm tra, nên sử dụng SHA-256 để nhận diện các file nguồn quan trọng:

| File | SHA-256 |
| --- | --- |
| `VTMediaConvert.csproj` | `C30A7934BE80BC397C312B68DA2B332486C4CD068ADB36830ACBE605BEDA0555` |
| `Services/FfmpegAudioConverterService.cs` | `A507DDFFB7848AD3221B520D66F42E8320752C83B888F900203DE7A76FBB391B` |
| `Services/AudioEditService.cs` | `F031FC81D556161592E7CB2A1B9FA84CE060E51A17B9975AF2BE77646D61A684` |
| `ViewModels/MainViewModel.cs` | `B562473D3C921BBDB0454CAEC4604A92D82EC6242B1B532ED8593F46DD0EF524` |

## Thứ tự xử lý đề xuất

1. Sửa F01–F03 và kiểm tra codec/bit depth đầu ra, vì các tác vụ có thể báo thành công trong khi đã làm giảm chất lượng.
2. Sửa F04 và F05 để track được chọn và phép chuẩn hóa đúng với đầu ra người dùng yêu cầu.
3. Sửa F06–F07, bổ sung kiểm thử metadata và cấu trúc thư mục trên thư mục xuất trống.
4. Khôi phục khả năng chạy bộ test qua testhost, sau đó bổ sung regression test có fixture ngắn cho từng lỗi và chạy lại toàn bộ.
