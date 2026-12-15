# Kế hoạch thêm tab AI cho VT Media Convert

Thêm tab **AI** trên thanh điều hướng, cạnh **Chuyển đổi ảnh**. Tab AI có hai chế độ **Ảnh** và **Video** cùng một hàng đợi riêng. Người dùng có thể kéo thả tệp, chọn preset, xem trước và chạy hàng loạt. Ứng dụng tải engine và model khi người dùng chọn cài. Ảnh và video được xử lý trên máy.

**Trạng thái kế hoạch** — Đề xuất kỹ thuật, chờ kiểm chứng gói engine, tốc độ và dung lượng tạm trên máy thực tế.

## 1. Giao diện và hành vi

| Khu vực | Yêu cầu |
| --- | --- |
| Chế độ | **Ảnh** và **Video** dùng chung bố cục. Chế độ đang chọn quyết định loại tệp có thể thêm và thiết lập mặc định áp dụng cho tệp mới. |
| Thiết lập | Ảnh có preset **Ảnh thường** và **Anime / minh họa**. Video có **Video thường** và **Hoạt hình**. Hiển thị kích thước nguồn, kích thước đầu ra và các mức 2× hoặc 4× đã kiểm chứng cho preset đang chọn. |
| Xem trước | So sánh nguồn và kết quả ở cùng mức zoom. Với video, cho chọn thời điểm để xử lý thử một khung hình. |
| Hàng đợi | Hiển thị loại tệp, preset, đầu ra dự kiến, trạng thái và tiến trình. Có các nút **Bắt đầu**, **Dừng**, **Thử lại** và **Mở thư mục đầu ra**. |
| Engine | Hiển thị các trạng thái **Chưa cài**, **Đang tải**, **Sẵn sàng** và lỗi cài đặt hoặc lỗi Vulkan kèm hướng xử lý. |
| Đầu ra | Mặc định dùng thư mục đầu ra hiện có. Thêm hậu tố như `_AI_2x` và số thứ tự khi trùng tên. |

Chốt cấu hình của từng tác vụ trước khi chạy. Đổi chế độ hoặc chuyển tab vẫn giữ hàng đợi và tiến trình. Khi người dùng dừng, hủy tác vụ đang chạy và giữ các mục còn chờ để có thể chạy tiếp. Bản đầu chạy tối đa một tác vụ AI tại một thời điểm, kể cả xem trước.

## 2. Điểm tích hợp trong mã nguồn

| Thành phần | Thay đổi dự kiến |
| --- | --- |
| `MainWindow.xaml`, `MainWindow.xaml.cs` | Thêm nút điều hướng, trang AI và phân luồng kéo thả qua `Window_Drop`. |
| `ViewModels/MainViewModel.cs` | Thêm trạng thái tab AI vào `SelectedStudioTab`, thanh tiến trình chung và điều kiện hiển thị hàng đợi tiêu chuẩn. |
| `ViewModels/MainViewModel.AI.cs` | Quản lý chế độ, thiết lập, xem trước, hàng đợi và hủy tác vụ theo mẫu của `MainViewModel.Images.cs`. |
| `Models` và `Services` | Thêm mô hình tác vụ AI, danh mục model và hệ số được hỗ trợ, cùng service cài và chạy engine. Dùng `FfmpegLocator` và mở rộng thông tin đầu vào từ `FfprobeService` cho luồng video. |

Luồng xử lý ảnh dự kiến là **đọc hoặc chuẩn hóa ảnh → Real-ESRGAN → xuất định dạng đã chọn**. Luồng video dùng **FFmpeg giải mã → Real-ESRGAN nâng cấp khung hình → FFmpeg mã hóa và ghép tiếng**. CLI NCNN/Vulkan xử lý tệp ảnh hoặc thư mục ảnh, vì vậy FFmpeg đảm nhiệm đọc và ghi video. [CLI Real-ESRGAN NCNN/Vulkan](https://github.com/xinntao/Real-ESRGAN-ncnn-vulkan#-usages) · [Pipeline video tham khảo](https://github.com/xinntao/Real-ESRGAN/blob/master/inference_realesrgan_video.py)

## 3. Các giai đoạn triển khai

### Giai đoạn 1 — Tab AI và engine

1. Thêm trang AI, phân luồng kéo thả, trạng thái hàng đợi và thanh tiến trình.
2. Chốt một phiên bản gói Windows và bộ model tương ứng. Kiểm tra tính toàn vẹn của gói trước khi kích hoạt. Lưu engine trong dữ liệu ứng dụng và cập nhật `docs/THIRD_PARTY_NOTICES.md` theo thành phần thực tế được phân phối.
3. Chạy thử một ảnh nhỏ để xác nhận engine, model và Vulkan hoạt động. Dùng chế độ chọn kích thước ô tự động theo GPU. Hiển thị lỗi cụ thể nếu thiếu GPU tương thích, tải thất bại hoặc gói bị hỏng. [Cấu hình GPU và kích thước ô](https://github.com/xinntao/Real-ESRGAN-ncnn-vulkan#-usages)

### Giai đoạn 2 — Nâng cấp ảnh

1. Đọc kích thước nguồn, kiểm tra tổ hợp model và hệ số, rồi hiển thị kích thước đầu ra trước khi chạy. Phạm vi nghiệm thu ban đầu là JPG, PNG và WebP, trong đó PNG trong suốt phải giữ kênh alpha khi xuất PNG.
2. Dùng các model NCNN cho ảnh thường và anime. Nếu một preset dùng model gốc 4× rồi thu về 2× bằng FFmpeg, xác minh kích thước và chất lượng trước khi bật mức 2× cho preset đó.
3. Hoàn thành xem trước, chạy hàng loạt và thử lại từng mục lỗi. Ghi ra tệp tạm và chỉ đưa vào thư mục đầu ra sau khi kiểm tra kết quả. Khi hủy, dừng tiến trình con và dọn dữ liệu tạm của tác vụ.

### Giai đoạn 3 — Nâng cấp video

1. Phạm vi ban đầu là **video SDR có tốc độ khung hình cố định**, xuất **MP4 H.264**. Đọc kích thước, thời lượng, tốc độ khung hình và danh sách track. Đối chiếu timestamp để xác định VFR khi metadata tốc độ khung hình chưa đủ, rồi báo rõ nếu nguồn nằm ngoài phạm vi hỗ trợ.
2. Giải mã thành từng lô ảnh có số thứ tự. Gọi NCNN theo thư mục lô và đưa kết quả đúng thứ tự vào một luồng mã hóa liên tục. Dọn lô đã dùng trước khi xử lý lô tiếp theo. Ước lượng dung lượng tạm từ kích thước khung hình và giới hạn lô, rồi kiểm tra dung lượng trống trước khi chạy.
3. Giữ tốc độ khung hình nguồn dưới dạng phân số. Ghép các track tiếng tương thích và báo trước nếu cần mã hóa lại tiếng hoặc đầu ra chưa hỗ trợ track phụ đề nguồn. Kiểm tra độ dài và đồng bộ tiếng sau khi ghép.
4. Hiển thị số khung hình đã xử lý và trạng thái **Đang ghép đầu ra**. Dừng tác vụ phải đóng toàn bộ tiến trình con và dọn thư mục tạm. Thử lại video bắt đầu từ đầu trong bản đầu tiên.

### Giai đoạn 4 — Kiểm thử và phát hành

| Hạng mục | Tiêu chí nghiệm thu |
| --- | --- |
| Tab AI | Kéo thả đúng loại tệp, đổi tab giữa lúc chạy và quay lại thấy tiến trình chính xác. Hàng đợi của các tab hiện có vẫn hoạt động theo luồng cũ. |
| Ảnh | Ảnh thật, anime và PNG trong suốt xuất đúng kích thước và định dạng. Preview dùng thiết lập của tác vụ. Tên tiếng Việt, đường dẫn có dấu cách và tệp trùng tên đều xử lý đúng. |
| Video | Clip có tiếng và clip không tiếng xuất đúng kích thước, số khung hình và tốc độ khung hình. Với clip mẫu có tiếng, chênh lệch đồng bộ không quá một khung hình so với nguồn ở các điểm kiểm tra đầu và cuối clip. |
| Lỗi và hủy | Kiểm tra tải engine lỗi, GPU không tương thích, thiếu dung lượng và hủy trong lúc xử lý. Không còn tiến trình con hoặc đầu ra hoàn chỉnh giả sau khi tác vụ thất bại. |
| Hiệu năng | Đo thời gian xử lý, mức dùng VRAM và dung lượng tạm trên ảnh mẫu và clip mẫu. Dùng số đo để chốt kích thước lô và ngưỡng cảnh báo trước khi bật Video. |

## 4. Mốc bàn giao

- **Mốc 1** — Tab AI chạy được ảnh hàng loạt, có xem trước, hủy và thử lại.
- **Mốc 2** — Tab AI chạy được video trong phạm vi SDR và CFR, đạt kiểm tra đồng bộ tiếng và giới hạn dung lượng tạm.
- **Sau bản đầu** — Đánh giá hỗ trợ VFR, HDR, phụ đề, phục hồi khuôn mặt và điều chỉnh mức khử nhiễu theo nhu cầu thực tế.
