# Chuyển đổi ảnh — VT Media Convert

Tab **Chuyển đổi ảnh** hỗ trợ xử lý hàng loạt:

- Đầu vào: JPG/JPEG, PNG, WebP, BMP, TIFF và GIF (khung đầu tiên).
- Đầu ra: JPEG, PNG, WebP, BMP hoặc TIFF.
- Chất lượng: Small, Balanced, High, Maximum; mỗi mức được ánh xạ sang tham số encoder tương ứng.
- Kích thước: giữ nguyên hoặc giới hạn cạnh lớn nhất ở 2160/1440/1080/720 px, giữ nguyên tỷ lệ.
- Hàng đợi: chống thêm trùng, hiển thị tiến trình/trạng thái, tự tạo tên đầu ra không ghi đè file cũ.
- Kéo thả: khi đang ở tab Ảnh, file/thư mục ảnh được đưa vào hàng đợi ảnh; các tab khác vẫn dùng luồng audio/video cũ.

## Quy tắc đầu ra

Mặc định, ảnh được ghi vào thư mục đầu ra chung của ứng dụng (`OutputDirectory`). Khi bật **Lưu ngay tại thư mục nguồn của tệp**, từng ảnh được xuất cạnh tệp nguồn tương ứng, kể cả khi hàng đợi chứa ảnh từ nhiều thư mục. Tùy chọn này cũng áp dụng cho tab **AI**.

Tab **Chuyển đổi ảnh** giữ tên gốc và đổi phần mở rộng theo định dạng đã chọn. Tab **AI** thêm hậu tố như `_AI_2x`. Khi trùng tên, ứng dụng thêm `(2)`, `(3)` và tiếp tục tăng số để giữ lại các tệp hiện có.

## Lưu ý

GIF động hiện lấy khung đầu tiên để tạo ảnh tĩnh. Chuyển đổi ảnh dùng FFmpeg đi kèm bản cài đặt, không cần cài thêm ImageMagick hoặc codec ngoài.
