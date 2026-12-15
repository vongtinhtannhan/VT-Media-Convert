# Kết quả sửa lỗi VT Media Convert trên Windows

Ngày kiểm tra 27/11/2026. Phiên bản mã nguồn 1.0.27, Windows 11, .NET SDK 10.0.404 và FFmpeg 9.0.1 đi kèm. Đã xử lý sáu mục trong [báo cáo phân tích PC](BAO_CAO_PHAN_TICH_PC_2026-11-27.md).

## Sáu lỗi đã sửa

| Lỗi | Thay đổi và kết quả xác minh |
| --- | --- |
| **Xoá GIF gốc khi bản xuất chỉ có một khung hình** | Bộ chọn tệp để xoá loại tất cả nguồn có đuôi `.gif`, kể cả GIF tĩnh và đuôi viết hoa. Quy tắc áp dụng trước khi chọn chuyển vào Thùng rác hay xoá vĩnh viễn. Giao diện thông báo quy tắc này. Đã chạy cả lượt chuyển đổi với chế độ xoá vĩnh viễn trên dữ liệu mẫu. PNG vẫn được tạo và GIF gốc 4 khung hình vẫn tồn tại. [Điều kiện giữ GIF](Services/SourceFileCleanupService.cs#L41) · [Thông báo trên giao diện](MainWindow.xaml#L1083) · [Kiểm thử hồi quy](Tests/SourceFileCleanupTests.cs#L118) |
| **Nút chỉnh điểm cắt ném ngoại lệ với WAV dưới 100 ms** | Chặn giới hạn theo thời lượng thực và đọc bước thời gian từ nút theo định dạng số của XAML. Kiểm thử với WAV 50 ms cho thấy hai lệnh giữ vùng chọn hợp lệ và không ném ngoại lệ. [Giới hạn điểm cắt](ViewModels/MainViewModel.AudioEditor.cs#L331) · [Kiểm thử hồi quy](Tests/NovemberAuditRegressionTests.cs#L315) |
| **Ghép WAV dấu phẩy động làm cắt đỉnh tín hiệu** | Đọc codec của từng nguồn để phân biệt PCM số nguyên và dấu phẩy động. Khi xuất WAV từ nguồn float, dùng PCM dấu phẩy động cho các đoạn trung gian và đầu ra. Kiểm thử so sánh mẫu PCM sau khi giải mã cho WAV float 32 và 64 bit. Phép thử riêng với WAV float 64 bit xác nhận cả đầu vào và đầu ra có đỉnh `+1,938200 dBFS`. [Chọn PCM để ghép](Services/AudioEditService.cs#L117) · [Kiểm thử hồi quy](Tests/NovemberAuditRegressionTests.cs#L345) |
| **Fade bị bỏ qua khi dài bằng hoặc vượt đoạn cắt** | Cắt và ghép dùng chung quy tắc giới hạn fade theo độ dài đoạn. Fade bằng độ dài đoạn được áp dụng trên toàn đoạn. Đã kiểm tra Fade In 1 giây trên đoạn 1 giây và Fade Out dài hơn đoạn khi ghép. [Áp dụng bộ lọc fade](Services/AudioEditService.cs#L253) · [Kiểm thử hồi quy](Tests/NovemberAuditRegressionTests.cs#L369) |
| **Một lượt chuyển đổi ảnh xuất nhiều định dạng khi đổi cấu hình** | Chụp định dạng, chất lượng, kích thước, tuỳ chọn xoá EXIF và WebP lossless khi bấm bắt đầu. Khi đổi từ PNG sang JPEG giữa hai ảnh, cả hai đầu ra của lượt đang chạy đều là PNG. [Chụp cấu hình đầu lượt](ViewModels/MainViewModel.Images.cs#L178) · [Kiểm thử hồi quy](Tests/NovemberAuditRegressionTests.cs#L408) |
| **Chuyển đổi ảnh lỗi khi tên đầu ra trùng tên thư mục** | Kiểm tra cả tệp lẫn thư mục khi chọn tên. Kiểm thử tạo sẵn `picture.png` và `picture (2).png` dưới dạng thư mục, rồi xác nhận ứng dụng tạo `picture (3).png`. [Kiểm tra tên đầu ra](Services/ImageConversionService.cs#L164) · [Kiểm thử hồi quy](Tests/NovemberAuditRegressionTests.cs#L391) |

## Điều tra bài kiểm tra WPF

Bài `MainWindow_InitializesAndSwitchesTabsOnStaThread` trước đó hết thời gian chờ 30 giây trong hai lần chạy toàn bộ và đạt khi chạy riêng. Sau khi thêm mốc chẩn đoán, bốn lần chạy bộ 231 bài đều đạt trước khi thay đổi cách chờ của bài WPF. Vì lần hết thời gian chờ cũ chỉ ghi lỗi ở `Thread.Join`, chưa có bằng chứng để xác định bước bị kẹt trong hai lần đó.

Bài kiểm tra cũ đợi dispatcher hai lần ở mức `ApplicationIdle` trong khi chỉ cần xử lý liên kết WPF. Thử bỏ các lượt chờ cho thấy nút xoá ảnh có thể chưa nhận được `Command`. Thử chỉ chờ sau khi chọn ảnh cho thấy nút có thể vẫn bị vô hiệu hoá. Bài hiện tại chờ ở mức `Loaded` trước khi chọn ảnh và trước khi kiểm tra nút. Mỗi lượt chờ có thời hạn 10 giây. Mốc chẩn đoán ghi bước đang chạy nếu chạm giới hạn ngoài 30 giây.

Bài WPF được tách khỏi nhóm chạy song song do `Application.Current` và tài nguyên WPF dùng chung trong tiến trình. Phép thử độc lập xác nhận `Application.Current` vẫn trỏ đến ứng dụng ngay sau `Shutdown()`, và chỉ được giải phóng sau khi dispatcher xử lý yêu cầu thoát. Bài WPF hiện đóng cửa sổ trong `finally`, xử lý yêu cầu thoát qua dispatcher và kiểm tra lại `Application.Current`. [Bài kiểm tra WPF](Tests/QueuePersistenceTests.cs#L109)

## Build và kiểm thử

| Phép kiểm tra | Kết quả |
| --- | --- |
| `dotnet build .\VTMediaConvert.csproj -c Release --nologo` | Thành công, 0 lỗi, 0 cảnh báo. |
| Chạy riêng bài WPF sau khi sửa | 1/1 đạt trong khoảng 3 giây. |
| `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-build --nologo` | Ba lần chạy toàn bộ đạt 238/238 bài, gồm 7 ca hồi quy mới. |
| Chạy lại sáu tình huống trên bản Release với dữ liệu tự tạo | Cả sáu đạt. Đã kiểm tra riêng chế độ xoá vĩnh viễn trên GIF mẫu. |

Khi biên dịch dự án kiểm thử, trình phân tích MSTest vẫn báo `MSTEST0037` tại các câu assert có sẵn. Chưa đóng gói bộ cài trong lượt sửa này.
