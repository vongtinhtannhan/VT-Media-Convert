# Kiểm tra VT Media Convert trên Android và web

Ngày kiểm tra 27/11/2026. Việc đối chiếu dựa trên cây thư mục và các tệp cấu hình hiện có. Không sử dụng báo cáo phân tích cũ.

## Kết quả

| Nền tảng | Bằng chứng kiểm tra | Trạng thái |
| --- | --- | --- |
| Android | Trong `<thư mục dự án>`, không tìm thấy `AndroidManifest.xml`, cấu hình Gradle hoặc APK/AAB. Tìm theo tên sản phẩm trong `<thư mục Android>` chưa xác định được dự án Android tương ứng. | Chưa có bản Android xác định để kiểm tra lỗi. |
| Web | Trong workspace, tệp HTML tìm thấy là [hướng dẫn sử dụng](docs/HUONG_DAN_GIOI_THIEU_VT_MEDIA_CONVERT.html). [Cấu hình dự án](VTMediaConvert.csproj#L56) khai báo tệp này là nội dung đi kèm bản Windows. [Cấu hình bộ cài](VTMediaConvert.iss#L20) dùng cùng một URL cho nhà phát hành, hỗ trợ và cập nhật. Tìm theo tên sản phẩm trong các thư mục dự án và thư mục web lân cận chưa xác định được dự án web tương ứng. | Chưa có mã nguồn hoặc URL đã xác định của ứng dụng web để kiểm tra lỗi. |

[Cấu hình dự án chính](VTMediaConvert.csproj#L5) đặt `TargetFramework` là `net10.0-windows` và bật `UseWPF`. Vì vậy, mã nguồn trong workspace hiện xác nhận được bản desktop Windows. Chưa có kết luận về lỗi trên Android và web vì chưa chạy hoặc đọc mã nguồn của hai bản đó.

## Đầu vào cần để tiếp tục

- **Android** – đường dẫn thư mục mã nguồn hoặc tệp APK hiện tại.
- **Web** – đường dẫn thư mục mã nguồn hoặc URL của bản web đang chạy.
