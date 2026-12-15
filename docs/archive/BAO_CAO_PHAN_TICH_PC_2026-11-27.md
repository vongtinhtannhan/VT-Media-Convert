# Phân tích lỗi VT Media Convert trên Windows

Ngày kiểm tra 27/11/2026. Phiên bản mã nguồn 1.0.27, Windows 11 build 26300, .NET SDK 10.0.404 và FFmpeg đi kèm 9.0.1. Kết quả dựa trên mã nguồn hiện tại, các lần chạy kiểm thử mới và tệp mẫu được tạo trong lần phân tích này. Không sử dụng báo cáo, log hoặc kết quả kiểm thử cũ.

Xác nhận **6 lỗi**, trong đó có **1 lỗi có thể làm mất ảnh động gốc** khi bật xoá nguồn. Build Release thành công. Một bài kiểm tra WPF hết thời gian chờ khi chạy toàn bộ bộ kiểm thử và đạt khi chạy riêng.

## 1. Cao — GIF động có thể bị xoá sau khi chỉ xuất một khung hình

- **Tái hiện** — Chuyển GIF động 4 khung hình sang PNG. Dịch vụ chuyển đổi báo `Completed`, PNG có 1 khung hình và bộ chọn tệp để xoá trả về chính GIF gốc. Phép thử dừng ở khâu chọn tệp nên GIF mẫu vẫn còn.
- **Ảnh hưởng** — Khi bật xoá ảnh gốc, ứng dụng có thể chuyển nguồn vào Thùng rác hoặc xoá vĩnh viễn tùy thiết lập. PNG đầu ra chỉ giữ khung đầu, vì vậy người dùng có thể mất phần chuyển động còn lại.
- **Nguyên nhân** — Bộ chuyển đổi chấp nhận GIF và luôn giới hạn đầu ra bằng `-frames:v 1`. Bộ chọn tệp để xoá dựa vào trạng thái hoàn tất và sự tồn tại của đầu ra, thiếu kiểm tra ảnh nhiều khung. [Đọc ảnh GIF](Services/ImageConversionService.cs#L10) · [Đối số FFmpeg](Services/ImageConversionService.cs#L94) · [Điều kiện xoá ảnh](Services/SourceFileCleanupService.cs#L41) · [Gọi tác vụ xoá](ViewModels/MainViewModel.SourceCleanup.cs#L93)

## 2. Trung bình — Các nút chỉnh điểm cắt ném ngoại lệ với audio ngắn hơn 100 ms

- **Tái hiện** — Tạo WAV 50 ms và xác nhận dịch vụ đọc metadata nhận đúng 50 ms. Với vùng chọn toàn tệp, thực thi lệnh `+1s` của điểm bắt đầu và điểm kết thúc. Cả hai ném `ArgumentException`.
- **Ảnh hưởng** — Các nút chỉnh nhanh không xử lý được đoạn âm thanh ngắn hợp lệ. Giao diện nối trực tiếp các nút với hai lệnh này.
- **Nguyên nhân** — Hai lệnh áp dụng khoảng cách tối thiểu 0,1 giây ngay cả khi nguồn ngắn hơn. Giới hạn của `Math.Clamp` lần lượt là `0` đến `−0,05` và `0,1` đến `0,05`. [Lệnh chỉnh điểm cắt](ViewModels/MainViewModel.AudioEditor.cs#L330) · [Nút chỉnh điểm đầu](MainWindow.xaml#L2540) · [Nút chỉnh điểm cuối](MainWindow.xaml#L2568)

## 3. Trung bình — Ghép WAV dấu phẩy động làm cắt đỉnh tín hiệu

- **Tái hiện** — Tạo hai WAV dấu phẩy động 64 bit, 48 kHz với mẫu có biên độ đỉnh 1,25. Ghép hai đoạn, chọn WAV và tắt chuẩn hoá âm lượng. FFmpeg `astats` đo được đỉnh nguồn `+1,938200 dBFS`. Tệp ghép là `pcm_s32le` và đỉnh giảm xuống `0,000000 dBFS` do cắt đỉnh khi đổi sang PCM số nguyên.
- **Ảnh hưởng** — Làm biến dạng tín hiệu của nguồn WAV dấu phẩy động có mẫu vượt mức toàn thang trước khi người dùng có thể hạ âm lượng ở bước xử lý tiếp theo.
- **Nguyên nhân** — Dịch vụ giới hạn độ sâu bit ở 32 và tạo đoạn trung gian PCM số nguyên. Đầu ra WAV cũng được chọn từ độ sâu đã giới hạn. [Chọn PCM trung gian](Services/AudioEditService.cs#L136) · [Chọn mã hóa đầu ra](Services/AudioEditService.cs#L220)

## 4. Trung bình — Hiệu ứng fade bị bỏ qua nếu thời lượng bằng đoạn cắt

- **Tái hiện** — Cắt một đoạn WAV dài đúng 1 giây và xuất với Fade In 1 giây. SHA-256 của PCM đã giải mã trùng với bản tắt Fade In. Bản đối chứng Fade In 0,5 giây có PCM khác.
- **Ảnh hưởng** — Giao diện cho chọn giá trị này và tác vụ vẫn báo thành công, nhưng đầu ra thiếu hiệu ứng đã chọn. Fade Out và luồng ghép có cùng điều kiện so sánh trong mã nguồn.
- **Nguyên nhân** — Bộ lọc chỉ được thêm khi thời lượng fade nhỏ hơn nghiêm ngặt thời lượng đoạn. Không có thông báo khi hai giá trị bằng nhau hoặc fade dài hơn đoạn. [Tùy chọn Fade In và Fade Out](MainWindow.xaml#L1197) · [Bộ lọc khi cắt](Services/AudioEditService.cs#L64) · [Bộ lọc khi ghép](Services/AudioEditService.cs#L174)

## 5. Trung bình — Thay đổi cấu hình trong lúc xử lý làm một lượt xuất ảnh có nhiều định dạng

- **Tái hiện** — Chạy hàng đợi hai ảnh với một tác vụ đồng thời. Đặt PNG lúc bắt đầu, sau đó đổi sang JPEG tại thời điểm ảnh đầu báo hoàn tất. Kết quả là ảnh đầu `.png`, ảnh sau `.jpg` và cả hai đều `Completed`.
- **Ảnh hưởng** — Ảnh đang chờ có thể nhận cấu hình khác với cấu hình lúc bấm bắt đầu. Chất lượng, kích thước, xóa EXIF và WebP lossless cũng được đọc tại thời điểm xử lý từng ảnh.
- **Nguyên nhân** — Sau khi chờ đến lượt, mỗi tác vụ đọc trực tiếp cấu hình đang hiển thị. Các điều khiển cấu hình ảnh vẫn cho phép chỉnh sửa trong lúc xử lý. [Cấu hình trên giao diện](MainWindow.xaml#L1042) · [Lấy cấu hình cho từng ảnh](ViewModels/MainViewModel.Images.cs#L205)

## 6. Thấp — Chuyển đổi ảnh thất bại khi tên đầu ra trùng tên thư mục

- **Tái hiện** — Chuyển `blocked.gif` sang PNG khi thư mục đích đã chứa thư mục con `blocked.png`. Dịch vụ báo `Failed` và không sinh `blocked (2).png`.
- **Ảnh hưởng** — Một thư mục trùng tên chặn việc chuyển đổi dù vẫn có thể xuất sang tên có hậu tố như khi gặp tệp trùng tên.
- **Nguyên nhân** — Hàm giữ chỗ chỉ kiểm tra `File.Exists` và danh sách tên đang được giữ trong tiến trình. Thư mục cùng tên vượt qua kiểm tra này cả ở tên gốc lẫn tên có hậu tố. [Giữ chỗ tên đầu ra](Services/ImageConversionService.cs#L164)

## Kiểm thử và giới hạn

| Kiểm tra | Kết quả mới |
| --- | --- |
| `dotnet build .\VTMediaConvert.csproj -c Release --nologo` | Thành công, 0 lỗi, 0 cảnh báo. |
| `dotnet test .\Tests\VTMediaConvert.Tests.csproj --nologo` và chạy lại với `--no-build` | Mỗi lần đạt 230/231 bài. `MainWindow_InitializesAndSwitchesTabsOnStaThread` hết thời gian chờ 30 giây trong cả hai lần. |
| Chạy riêng `MainWindow_InitializesAndSwitchesTabsOnStaThread` | Đạt trong 12 giây. Chưa xác định được vì sao bài hết thời gian chờ khi chạy toàn bộ, cũng chưa xác nhận lỗi treo cửa sổ khi sử dụng thông thường. |
| Sáu phép thử với dữ liệu tự tạo | Gọi dịch vụ chuyển đổi và lệnh ViewModel trực tiếp. Với lệnh chỉnh điểm cắt và hàng đợi ảnh, phép thử cấp trạng thái cần thiết cho ViewModel mà không mở cửa sổ hay nạp cấu hình cá nhân. |

Phần kiểm tra tập trung vào các luồng cắt, ghép, chuyển đổi ảnh và xoá nguồn. Chưa kiểm tra thủ công bộ cài, rip trên ổ CD vật lý, tăng độ phân giải AI hoặc ma trận GPU và codec. Mã nguồn ứng dụng không được sửa trong lần phân tích này.
