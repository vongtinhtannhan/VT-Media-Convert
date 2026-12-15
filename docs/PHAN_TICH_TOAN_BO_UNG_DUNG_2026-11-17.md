# Rà soát VT Media Convert 1.0.18 — 17/11/2026

Mã nguồn hiện tại vẫn còn **15 phát hiện** gồm **3 P1, 11 P2 và 1 P3**. Đã kiểm chứng 12 phát hiện bằng tệp tổng hợp, luồng ViewModel trên WPF hoặc kiểm tra trực tiếp gói phát hành. Ba phát hiện còn lại được xác định từ luồng mã. P1 ảnh hưởng đến một tính năng chính, trạng thái kết quả hoặc bản phát hành. P2 ảnh hưởng đến một luồng hay tổ hợp cụ thể. P3 ảnh hưởng đến thông tin hiển thị.

Bản Release biên dịch thành công. Bộ kiểm thử hiện có đạt **110/110** khi máy có `ffprobe` trên PATH. Trong 13 ca bổ sung, 12 ca xác nhận hành vi lỗi hoặc tổ hợp lỗi, và 1 ca đối chứng xác nhận VP9 + Opus xuất được WebM. Khi chạy lại cả hai bộ chỉ với FFmpeg đi kèm, kết quả là **122/123**, với một lỗi đọc độ sâu bit của WAV float. Các ca chạy trên bản sao nguồn trong thư mục tạm. Báo cáo này là thay đổi duy nhất trong dự án.

## Phát hiện theo mức độ

| Mã | Mức | Phát hiện | Bằng chứng |
| --- | --- | --- | --- |
| F01 | P1 | Gói Portable và bản mà `Run-App.bat` khởi chạy thiếu tính năng AI trong nguồn | Đối chiếu DLL |
| F02 | P1 | Xuất AV1 bằng CPU lỗi ở chế độ Auto (CRF) | FFmpeg và luồng chuyển đổi thật |
| F03 | P1 | Hàng đợi báo thiếu phụ đề sau khi đã xuất tệp đúng | Hai ca xuất tệp thật |
| F04 | P2 | Tab Video chấp nhận tổ hợp codec không tương thích với WebM | Hai ca lỗi, một ca đối chứng |
| F05 | P2 | Hộp thoại cho chọn xuất VobSub mà bộ FFmpeg đi kèm không ghi được | Gọi dịch vụ phụ đề thật |
| F06 | P2 | Xác minh chapter DVD trực tiếp so với thời lượng cả title | Mục chapter tạo bằng mã thật, đầu ra tổng hợp |
| F07 | P2 | Khôi phục hàng đợi báo mất nguồn DVD đang nằm trong thư mục hợp lệ | Snapshot thật và ViewModel |
| F08 | P2 | Bấm Dừng Watch Folder vẫn có thể nhập tệp đã phát hiện | FileSystemWatcher với tệp đang khóa |
| F09 | P2 | Tệp thay thế cùng đường dẫn không được xếp lại vào hàng đợi Watch Folder | ViewModel và tệp WAV thật |
| F10 | P2 | Ảnh bìa đổi trong trình sửa tag không đi vào FLAC đã xuất | ViewModel, FFmpeg và probe đầu ra |
| F11 | P2 | Thêm thư mục bỏ qua CUE sheet ngoài của album | So sánh hai cách nhập cùng album |
| F12 | P2 | Rip mục đã chọn hoặc Watch Folder có thể khởi chạy mục ngoài dự kiến | Luồng mã |
| F13 | P2 | Tùy chọn giữ cây thư mục chỉ giữ tên thư mục cha gần nhất | Luồng mã |
| F14 | P2 | Bộ đọc dự phòng trả về độ sâu bit bằng 0 cho WAV float 32-bit | Một ca hồi quy thất bại khi ẩn `ffprobe` |
| F15 | P3 | Hai cột VU dùng số ngẫu nhiên khi phát | Luồng mã và nhãn giao diện |

### F01 — Bản chạy sẵn và Portable thiếu AI

`Run-App.bat` mở bản có sẵn trong `bin/Release/net10.0-windows`. DLL ở đó, trong `publish/portable` và trong ZIP phát hành đều thiếu kiểu `AiImageService`. DLL build từ nguồn và DLL publish `win-x64` mới trong thư mục tạm đều có kiểu này. DLL trong ZIP khớp SHA-256 với DLL trong `publish/portable` (`0D946DA35829563BF27189B5AD44D643A4AB59553888D0FCF778F5D783B26410`). Hash và kích thước của ZIP và installer hiện có đều khớp manifest. Nội dung bên trong installer chưa được trích hay chạy.

**Hướng sửa.** Build lại bản chạy và cả hai gói từ cùng một checkout. Kiểm tra tính năng AI từ chính DLL được đóng gói rồi mới cập nhật manifest. Nếu tiếp tục phát hành, dùng phiên bản mới để người dùng phân biệt các gói.

Nguồn `Run-App.bat:2`, `installer/build_installer.ps1:30–44, 121–145`, `VTMediaConvert.iss:81`, `ViewModels/MainViewModel.AI.cs:17–46`.

### F02 — AV1 qua CPU lỗi khi dùng Auto (CRF)

Khi dùng bộ mã hóa AV1 bằng CPU, ứng dụng chọn `libsvtav1` rồi truyền `-preset medium` từ nhánh dùng chung. FFmpeg 9.0.1 đi kèm từ chối giá trị này với thông báo `Unable to parse "preset" option value "medium"`. Ca MKV + AV1 + AAC trên video tổng hợp dài một giây trả lỗi từ dịch vụ chuyển đổi. Cùng lệnh FFmpeg chạy được khi thay `medium` bằng preset số `6`.

**Hướng sửa.** Dùng tham số chất lượng riêng theo bộ mã hóa. Thêm ca xuất thật AV1 CPU ở Auto (CRF), kể cả khi phải dùng CPU vì GPU không hỗ trợ.

Nguồn `Services/FfmpegAudioConverterService.cs:451–499`, `Models/ConversionPreset.cs:154–157`.

### F03 — Xác minh bắt buộc có phụ đề sai trường hợp

Hàng đợi coi cả lựa chọn **Tất cả track** và phụ đề gắn/chọn trên mục nguồn là yêu cầu có phụ đề trong mọi đầu ra. Đã tái hiện hai tình huống:

- Remux sang MKV với **Tất cả track** từ video không có phụ đề. FFmpeg tạo MKV hợp lệ và dịch vụ chuyển đổi trả thành công.
- Tách FLAC từ mục video đang có chỉ số phụ đề được chọn. Dịch vụ tạo FLAC hợp lệ vì nhánh xuất âm thanh chỉ map audio.

Cả hai lần, bước xác minh hàng đợi đổi trạng thái thành `Failed`, báo “Đầu ra thiếu track phụ đề đã chọn.” và để lại tệp đã xuất. Điều kiện này có thể khiến người dùng chạy lại tác vụ đã tạo kết quả đúng.

**Hướng sửa.** Kiểm tra phụ đề khi đầu ra là video và cấu hình thực sự yêu cầu nhúng track cụ thể, tệp phụ đề ngoài hoặc các track tương thích tồn tại. Dùng cùng quy tắc khi lập lệnh FFmpeg và khi xác minh.

Nguồn `Services/FfmpegAudioConverterService.cs:427–449, 521–539`, `ViewModels/MainViewModel.cs:2365–2374, 2758–2781`.

### F04 — WebM cho chọn codec không tương thích

Preset mặc định dùng AAC. Giao diện lấy danh sách đầy đủ cho container, codec video và codec audio, nên có thể giữ AAC khi chuyển sang WebM hoặc chọn H.264 với WebM. Trên cùng video có tiếng, VP9 + AAC và H.264 + Opus đều thất bại khi ghi WebM. Ca đối chứng VP9 + Opus xuất thành công.

**Hướng sửa.** Lọc codec theo container hoặc báo lỗi rõ trước khi chạy. Khi đổi sang WebM, đề xuất một tổ hợp hỗ trợ, sau đó vẫn kiểm tra codec đầu vào nếu đang Stream Copy.

Nguồn `MainWindow.xaml:548–592`, `ViewModels/MainViewModel.cs:543–561`, `Models/ConversionPreset.cs:147–163`, `Services/FfmpegAudioConverterService.cs:451–517`.

### F05 — Không xuất được VobSub bằng FFmpeg đi kèm

Hộp thoại hứa tạo cặp `.idx/.sub`. Dịch vụ truyền `-f vobsub`, trong khi danh sách muxer của FFmpeg đi kèm có `sup` nhưng thiếu `vobsub`. Ca gọi dịch vụ với một luồng phụ đề hợp lệ trả về `Requested output format 'vobsub' is not known` ngay tại bước chọn muxer.

**Hướng sửa.** Chỉ hiện `.idx/.sub` khi có bộ ghi đã được kiểm chứng, hoặc tích hợp đường xuất khác rồi kiểm tra cả hai tệp. Có thể giữ lựa chọn nhúng VobSub vào MKV ở luồng riêng.

Nguồn `MainWindow.xaml:1203–1218`, `ViewModels/MainViewModel.cs:1857–1874`, `Services/SubtitleService.cs:9–25`.

### F06 — Chapter DVD trực tiếp bị đo theo thời lượng toàn title

Khi tạo mục chapter DVD dùng demuxer `dvdvideo`, mã gán `DvdVideoChapterStart` và `DvdVideoChapterEnd` nhưng giữ `Duration` của title. Bước xác minh dùng `item.Duration` vì mục này không có cặp `SegmentStart/SegmentEnd`. Mô hình title 120 giây, chapter một giây và MKV đầu ra hợp lệ một giây đã cho kết quả `Failed` vì dự kiến 02:00. Ca này kiểm thử tạo mục và xác minh, không cần ổ đĩa vật lý.

**Hướng sửa.** Gán thời lượng chapter cho cả nhánh DVD trực tiếp và nhánh cắt theo mốc thời gian. Dùng thời lượng đó cho ước lượng, tiến trình và xác minh.

Nguồn `Services/DiscRipService.cs:1097–1122, 1131–1153`, `Services/FfmpegAudioConverterService.cs:379–383`, `ViewModels/MainViewModel.cs:2783–2795`.

### F07 — Khôi phục hàng đợi không nhận nguồn DVD dạng thư mục

Khôi phục snapshot dùng `File.Exists` để kiểm tra nguồn. Mục DVD trực tiếp có thể trỏ vào thư mục `VIDEO_TS`, loại đầu vào mà service probe chấp nhận. Ca thử đã lưu một tác vụ `Ready` có nguồn là thư mục tồn tại, rồi khởi tạo lại ViewModel. Mục được khôi phục thành `Failed` với thông báo không tìm thấy file nguồn.

**Hướng sửa.** Xác minh nguồn theo loại tác vụ. Chấp nhận thư mục cho DVD trực tiếp và kiểm tra lại nguồn khi người dùng chọn thử lại.

Nguồn `Services/DiscRipService.cs:1102–1109`, `Services/FfprobeService.cs:239–245`, `ViewModels/MainViewModel.cs:825–850`.

### F08 — Dừng theo dõi vẫn có thể nhập tệp đang đợi mở khóa

`Stop()` dừng nhận sự kiện mới từ `FileSystemWatcher` nhưng tác vụ đã tạo vẫn đợi mở khóa rồi gọi hàm nhập. Ca tái hiện tạo một WAV đang bị khóa trong thư mục theo dõi, gọi `Stop()`, rồi đóng tệp. Sau khi `IsWatching` đã là `false`, callback vẫn nhận đường dẫn. Trong ứng dụng, callback này chuyển tiếp vào bộ điều phối nhập và có thể kích hoạt chuyển đổi.

**Hướng sửa.** Tạo token cho mỗi phiên theo dõi. Hủy công việc chờ mở khóa, chờ hàng đợi và quét phục hồi khi dừng; kiểm tra lại token ngay trước khi chuyển giao sang ViewModel.

Nguồn `Services/WatchFolderService.cs:113–144, 147–185, 197–226`, `Services/WatchFolderImportCoordinator.cs:24–35`, `ViewModels/MainViewModel.WatchFolder.cs:13–20`.

### F09 — Watch Folder nhận sự kiện thay tệp nhưng không xếp lại tác vụ

Bộ theo dõi phân biệt phiên bản tệp theo kích thước và thời điểm ghi. Khi chuyển tới ViewModel, bộ nhập chung bỏ qua đường dẫn đã xuất hiện trong hàng đợi. Watch Folder sau đó tìm và gán preset vào mục cũ nhưng không đổi trạng thái. Ca thay một WAV tại cùng đường dẫn đã giữ nguyên một mục `Completed`, không có mục `Ready` để tự chạy.

**Hướng sửa.** Cho Watch Folder nhận biết phiên bản mới của nguồn khi đường dẫn trùng. Tạo mục mới hoặc xếp lại mục cũ theo quy tắc rõ ràng, đồng thời bảo toàn tệp đầu ra trước đó.

Nguồn `Services/WatchFolderService.cs:154–175`, `ViewModels/MainViewModel.cs:582–589, 1455–1456`, `ViewModels/MainViewModel.WatchFolder.cs:64–85`.

### F10 — Ảnh bìa mới chỉ hiện trong giao diện

Trình sửa tag đọc byte ảnh nhưng thao tác Áp dụng chỉ gán thumbnail và `HasCoverArt`. Khi bật giữ bìa, FFmpeg vẫn map ảnh nhúng từ tệp nguồn bằng `0:v?`. Ca thử áp dụng ảnh bìa vào WAV chưa có ảnh, xuất FLAC với giữ metadata và bìa. Hàng đợi có thumbnail, nhưng probe của FLAC không thấy luồng ảnh đi kèm.

**Hướng sửa.** Lưu ảnh bìa được chọn thành dữ liệu của tác vụ và dùng nó làm đầu vào cho FFmpeg hoặc ghi ảnh sau xuất. Kiểm tra bằng cách mở lại tag/luồng ảnh từ tệp đầu ra, kể cả sau khi khôi phục hàng đợi.

Nguồn `ViewModels/MainViewModel.cs:2079–2086, 2096–2130`, `Services/FfmpegAudioConverterService.cs:530–539`.

### F11 — Thêm thư mục bỏ qua CUE sheet ngoài

Đã tạo thư mục chứa WAV và một CUE tham chiếu WAV với hai track. Thêm trực tiếp CUE cho hai mục track. Thêm cả thư mục chỉ cho một mục WAV nguyên album. Nhánh chọn tệp có parser CUE; nhánh quét thư mục chỉ nhận ảnh đĩa hoặc phần mở rộng media trong danh sách metadata.

**Hướng sửa.** Dùng cùng logic nhận dạng CUE cho nhập tệp và nhập thư mục. Khi tách album theo CUE, xác định rõ cách xử lý WAV tham chiếu để tránh xuất trùng cả album.

Nguồn `ViewModels/MainViewModel.cs:1366–1397, 1430–1441, 1521–1540`, `Services/AudioMetadataService.cs:9–18`.

### F12 — Một thao tác có thể chạy cả các mục ngoài phạm vi dự kiến

**Rip mục đã chọn** xác nhận có mục khớp những title/chapter được chọn rồi gọi `StartConversion()`. Hàm này lấy toàn bộ mục chưa `Completed`, kể cả các mục nhập tay hoặc mục đĩa khác; mục không có preset riêng sẽ nhận cấu hình đang áp dụng của lượt rip. Watch Folder cũng gọi hàm này khi thấy bất kỳ mục `Ready` nào, kể cả trong trường hợp callback không thêm được mục. Có thể kiểm tra bằng cách đặt sẵn một mục nhập tay chưa chạy, rồi bắt đầu rip một title đã chọn hoặc thả tệp vào Watch Folder.

**Hướng sửa.** Truyền danh sách mục và bản sao preset dành cho lượt chạy vào bộ điều phối. Tách điểm vào chạy hàng đợi chung khỏi các thao tác rip lựa chọn và xử lý tệp tự động.

Nguồn `ViewModels/MainViewModel.cs:582–590, 2227–2237, 2326–2329, 3377–3388, 3416–3426`, `Services/WatchFolderImportCoordinator.cs:24–35`.

### F13 — Giữ cây thư mục chỉ giữ một cấp

Giao diện và hướng dẫn hứa giữ cây thư mục con. Khi bật lựa chọn này, bộ phân giải chỉ lấy tên thư mục cha trực tiếp. Ví dụ, hai nguồn `A/Album/x.wav` và `B/Album/x.wav` cùng được đưa vào `Output/Album`. Quy tắc chống trùng vẫn đổi tên tệp, nhưng hai nhánh nguồn bị gom chung.

**Hướng sửa.** Lưu thư mục gốc của thao tác nhập và tạo đường dẫn tương đối từ gốc. Với tệp được chọn riêng, xác định rõ thư mục gốc hoặc dùng quy tắc giữ thư mục cha.

Nguồn `MainWindow.xaml:1080`, `docs/HUONG_DAN_GIOI_THIEU_VT_MEDIA_CONVERT.html:223`, `ViewModels/MainViewModel.cs:2578–2596`.

### F14 — WAV float mất thông tin độ sâu bit trên bản chỉ có FFmpeg

ZIP Portable chỉ chứa `tools/ffmpeg.exe`. Khi gỡ `ffprobe` khỏi PATH riêng của test runner, FFmpeg báo luồng WAV dưới dạng `Audio: pcm_f32le … flt`. Parser dự phòng tìm các token dạng `s16`, `s32` hoặc `f32` và bỏ qua `flt`, khiến `BitsPerSample` bằng 0. Ca hồi quy `OriginalWavAndTrimPreserveSourcePrecision("pcm_f32le", 32)` thất bại ở phép so sánh 32 với 0. Phép kiểm tra ngay trước đó vẫn xác nhận WAV đã xuất đúng codec `pcm_f32le`.

**Hướng sửa.** Suy ra độ sâu từ codec PCM khi FFmpeg in `flt` hoặc `dbl`, đồng thời giữ trường số bit gốc nếu FFmpeg cung cấp. Chạy ca hồi quy với và không có `ffprobe` để bao phủ môi trường bản Portable.

Nguồn `VTMediaConvert.csproj:34–36`, `Services/FfprobeService.cs:152–183, 239–245`, `Services/PcmAudioEncoding.cs:5–12`, `Tests/ConversionBugFixTests.cs:108–128`.

### F15 — Chỉ báo VU hiển thị mức âm lượng giả lập

Hai cột trái/phải được cập nhật bằng `Random.NextDouble()` khi trình phát báo đang chạy. Công thức giữ chúng ở tối thiểu 8 kể cả khi đoạn đang phát im lặng. Tooltip chỉ ghi “Stereo VU Meter (Kênh Trái / Kênh Phải)”, khiến người dùng có thể đọc nhầm đây là mức tín hiệu thực đo.

**Hướng sửa.** Lấy mức từ mẫu PCM của hai kênh, hoặc dùng nhãn cho biết đây là chỉ báo đang phát.

Nguồn `ViewModels/MainViewModel.cs:637–655`, `MainWindow.xaml:2563–2564`.

## Phạm vi và kết quả kiểm tra

| Khu vực | Đã rà và kiểm thử |
| --- | --- |
| WPF, điều hướng và preview | Smoke test STA khởi tạo cửa sổ, đổi tab Video/Ảnh/AI, chọn và xóa các job AI; test nạp runtime LibVLC. Rà binding và luồng xem trước. |
| Audio, Video, phụ đề và hàng đợi | Bộ test hiện có cộng các ca codec, phụ đề và xác minh đầu ra. Đối chiếu bảy lỗi tháng 10 qua các ca hồi quy về remux, bit depth WAV, track audio, loudness, metadata và thư mục con trong mẫu tên. Ca float WAV còn lỗi ở bộ đọc dự phòng trên môi trường chỉ có FFmpeg. |
| DVD/Blu-ray, CUE và ảnh đĩa audio | Bộ test parser playlist, tham số dvdvideo và trích track audio. Thử khôi phục nguồn DVD thư mục, xác minh chapter và so sánh hai cách nhập CUE. |
| Watch Folder, lưu trạng thái, tag và công cụ audio | Bộ test cache, điều phối, phục hồi, MIDI, waveform; chạy thêm ca dừng và thay tệp Watch Folder, xuất ảnh bìa. Rà trim/merge, ReplayGain và spectrogram. |
| Ảnh và AI | Test tham số ảnh, lưu cạnh nguồn, chống ghi đè và khởi tạo giao diện AI. Rà xác minh SHA-256, chạy tiến trình và ghi đầu ra của AI; kiểm tra có mặt AI trong bản publish mới. |
| Đóng gói, cập nhật và chẩn đoán | Publish self-contained `win-x64` thành công trong thư mục tạm. Hash và kích thước hai gói hiện có khớp manifest. NuGet không báo gói có lỗ hổng với nguồn dữ liệu tại thời điểm chạy; kết quả này chỉ áp dụng cho gói NuGet, không bao phủ FFmpeg/LibVLC đã đóng gói. |

Môi trường chạy là Windows x64, .NET SDK 10.0.404, Windows Desktop Runtime 10.0.15 và FFmpeg đi kèm 9.0.1 full build. Source snapshot không có metadata Git. Build test có năm cảnh báo phân tích `MSTEST0037` về cách viết assertion; không có lỗi build.

Lệnh chính chạy từ bản sao nguồn:

~~~powershell
dotnet test .\Tests\VTMediaConvert.Tests.csproj -c Release --logger 'trx;LogFileName=audit.trx'
dotnet list .\VTMediaConvert.csproj package --vulnerable --include-transitive
dotnet publish .\VTMediaConvert.csproj -c Release -p:PublishProfile=win-x64 -o <thu-muc-tam>
~~~

Lượt kiểm tra thứ hai chạy lại DLL kiểm thử đã biên dịch, gồm cả 13 ca bổ sung. PATH chỉ thay đổi trong tiến trình kiểm thử. `where.exe ffprobe` xác nhận không tìm thấy công cụ trước khi chạy. Kết quả gồm 122 qua, 1 lỗi và 0 bỏ qua.

Kiểm tra chưa thực hiện gồm cài/gỡ installer thực tế, đọc DVD/Blu-ray vật lý, thử toàn bộ tổ hợp GPU và chạy tải/cài Real-ESRGAN rồi upscale từ đầu đến cuối. Installer hiện có trả về `NotSigned` khi kiểm tra Authenticode. Cập nhật trong ứng dụng đang được vô hiệu hóa do khóa xác thực nhà phát hành chưa được cấu hình.

Xử lý F02–F03 trước, sau đó kiểm thử lại từ gói mới để chốt F01. F06–F12 nên đi kèm các ca qua điểm vào thực của hàng đợi, vì test chỉ kiểm tra tham số FFmpeg sẽ bỏ sót các lỗi trạng thái và phạm vi tác vụ.
