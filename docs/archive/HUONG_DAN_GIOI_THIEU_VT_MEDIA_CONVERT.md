# VT Media Convert — Giới thiệu và hướng dẫn sử dụng

**Phiên bản tài liệu:** 1.0.20
**Nền tảng:** Windows 64-bit  
**Ngôn ngữ giao diện:** Tiếng Việt

## 1. Giới thiệu

VT Media Convert là ứng dụng Windows dùng để chuyển đổi và xử lý hàng loạt audio, video và hình ảnh. Phần mềm gom các công việc thường ngày — đổi định dạng, chọn chất lượng đầu ra, rip nội dung DVD/Blu-ray, theo dõi thư mục, cắt/ghép audio — vào một giao diện duy nhất.

Ứng dụng sử dụng FFmpeg để xử lý media. Gói phát hành Windows x64 hiện tại được publish self-contained và có FFmpeg đi kèm, vì vậy người dùng thông thường không cần cài .NET hoặc FFmpeg riêng. Một số codec và khả năng tăng tốc phụ thuộc vào phiên bản FFmpeg, thiết bị và driver của máy.

## 2. Tải, cài đặt và chạy lần đầu

### Dùng bộ cài đặt

1. Chạy `VTMediaConvert-Setup-1.0.20-win-x64.exe`.
2. Chọn thư mục cài đặt và hoàn tất trình hướng dẫn. Windows có thể yêu cầu xác nhận quyền quản trị.
3. Mở VT Media Convert từ Start Menu hoặc shortcut Desktop nếu đã chọn tạo shortcut.

### Dùng bản portable

1. Giải nén toàn bộ `VTMediaConvert-Portable-1.0.20-win-x64.zip` vào một thư mục.
2. Giữ nguyên cấu trúc thư mục sau khi giải nén, đặc biệt thư mục `tools` chứa FFmpeg.
3. Chạy `VTMediaConvert.exe`.

Bản portable đã kèm .NET runtime và FFmpeg. Không chạy trực tiếp ứng dụng bên trong file ZIP. Ứng dụng giới hạn một phiên bản đang chạy trong cùng phiên Windows; nếu hiện thông báo ứng dụng đã chạy, hãy chuyển sang cửa sổ hiện có.

## 3. Nhận biết giao diện

- **Thanh tab trên cùng:** Audio, Video, Rip DVD/Blu-ray, Theo dõi thư mục, Ảnh và Cắt ghép Audio.
- **Nút ☰:** ẩn hoặc hiện cột thiết lập bên trái để dành thêm diện tích cho hàng đợi.
- **Cột thiết lập bên trái:** tùy chọn theo tab, preset, thông số chất lượng và thư mục lưu.
- **Vùng giữa:** thả tệp/thư mục, xem nội dung hàng đợi hoặc thao tác riêng của tab đang chọn.
- **Biểu tượng GPU:** trạng thái được nhận diện bằng độ sáng; di chuột để xem thông tin chi tiết. Tăng tốc chỉ hoạt động khi máy có encoder tương thích và tùy chọn GPU được bật.
- **CPU / Tự tối ưu:** chọn số luồng thủ công hoặc để ứng dụng đề xuất số luồng theo tài nguyên máy. Chế độ tự tối ưu có thể giới hạn mức chạy song song trên máy ít RAM hoặc khi dùng GPU.
- **Thanh dưới:** theo dõi tiến trình tổng của tab/tác vụ, xem cấu hình đầu ra, chọn hành động sau khi hoàn tất và bắt đầu chuyển đổi.

Các trường chọn định dạng có menu xổ xuống; danh sách codec, mức chất lượng và thao tác cụ thể phụ thuộc tab đang hoạt động.

## 4. Quy trình chuyển đổi cơ bản

1. Chọn tab tương ứng với loại media cần xử lý.
2. Thêm tệp bằng nút chọn tệp hoặc kéo thả tệp/thư mục vào cửa sổ.
3. Chọn preset hoặc điều chỉnh các thông số trong cột trái.
4. Kiểm tra **thư mục đích xuất**. Mặc định, ứng dụng dùng thư mục `VT_Converted` bên trong thư mục Music của người dùng. Có thể chọn lưu cạnh tệp nguồn nếu tùy chọn đó được bật.
5. Kiểm tra hàng đợi, sau đó bấm **Bắt đầu chuyển đổi**.
6. Theo dõi tiến trình tổng ở thanh dưới và trạng thái từng tệp trong hàng đợi. Khi cần, dùng thao tác hủy tác vụ trên giao diện.

Đầu ra được đặt tên theo thiết lập hiện hành. Trong các luồng ảnh/audio có cơ chế tránh ghi đè bằng cách tạo tên khác khi tên đích đã tồn tại. Dù vậy, hãy kiểm tra thư mục đích và sao lưu tệp quan trọng trước khi chạy các batch lớn.

## 5. Hướng dẫn theo từng tab

### 5.1. Chuyển đổi Audio

1. Mở tab **Audio** và thêm một hoặc nhiều tệp hoặc cả thư mục.
2. Chọn preset/định dạng đầu ra. Các định dạng đầu ra chính gồm MP3, FLAC, AAC, Opus, OGG, WAV và ALAC.
3. Với định dạng nén mất dữ liệu, chọn bitrate phù hợp. Danh sách bitrate audio thông thường gồm 64–320 kbps; MP3 có thêm tùy chọn VBR.
4. Mở thiết lập chuyên sâu để điều chỉnh những mục được cung cấp như mức nén FLAC, tần số lấy mẫu, bit depth, resampling, chuẩn hóa loudness, dithering và xử lý SoXR.
5. Nếu cần giữ thông tin bài hát hoặc ảnh bìa, giữ các tùy chọn bảo toàn metadata/cover art đang bật.
6. Chọn thư mục xuất rồi bắt đầu chuyển đổi.

**Gợi ý:** MP3/AAC/Opus phù hợp khi ưu tiên dung lượng và khả năng tương thích. FLAC/ALAC/WAV phù hợp với quy trình cần lossless; tuy nhiên việc đổi sample rate hoặc bit depth có thể làm thay đổi tín hiệu, nên giữ nguyên nguồn nếu không có nhu cầu chuyển đổi cụ thể. Tăng mức nén FLAC thường làm mã hóa chậm hơn nhưng không làm tăng chất lượng âm thanh.

### 5.2. Chuyển đổi Video

1. Mở tab **Video**, sau đó chọn tệp hoặc thư mục video.
2. Chọn container (ví dụ MP4, MKV, WebM hoặc MOV) và codec video (H.264, H.265/HEVC, AV1, VP9 hoặc Copy, tùy cấu hình).
3. Chọn độ phân giải: giữ nguyên hoặc chọn một mức đầu ra có sẵn như 4K, 2K, 1080p, 720p hay 480p.
4. Chọn chất lượng theo bitrate hoặc **Auto (CRF)**:
   - **Bitrate cố định:** dễ dự đoán dung lượng tương đối; mức cao thường giữ nhiều chi tiết hơn nhưng tạo tệp lớn hơn.
   - **Auto (CRF):** ưu tiên mức chất lượng hình ảnh; thanh CRF có giá trị thấp cho chất lượng cao hơn và thường tạo tệp lớn hơn. Kích thước chính xác còn tùy nội dung video và codec.
   - **Tùy chỉnh:** nhập bitrate theo đơn vị FFmpeg, ví dụ `8000k` hoặc `12M`.
5. Chọn codec âm thanh đi kèm (AAC, AC3 hoặc Opus) và bitrate audio nếu muốn mã hóa lại âm thanh.
6. Bật tăng tốc GPU nếu muốn dùng encoder phần cứng được nhận diện. Nếu gặp lỗi encoder hoặc cần ưu tiên khả năng tương thích, tắt GPU để dùng encoder phần mềm khi codec đó hỗ trợ.
7. Kiểm tra thư mục đích và bắt đầu chuyển đổi.

Tăng tốc phần cứng có thể cải thiện tốc độ nhưng không phải mọi GPU/codec đều tương thích; chất lượng và kích thước đầu ra có thể khác encoder phần mềm ở cùng mức bitrate. Tùy chọn **Copy** nhằm giữ luồng video khi container và định dạng nguồn/đích tương thích; nó không đồng nghĩa với việc chuyển mã video.

### 5.3. Rip DVD / Blu-ray

Tab này nhận nguồn đĩa dưới dạng ISO/IMG hoặc thư mục DVD `VIDEO_TS` và Blu-ray `BDMV` theo hướng dẫn trong giao diện.

1. Chọn tệp ISO hoặc thư mục đĩa.
2. Chờ chương trình quét và hiển thị các title/tựa phim.
3. Chọn title cần xử lý; kiểm tra thời lượng và các luồng audio/phụ đề mà ứng dụng tìm thấy.
4. Chọn audio track, subtitle track và thiết lập video đầu ra (codec, bitrate/chất lượng, độ phân giải, audio codec/bitrate) nếu có.
5. Thêm title vào hàng đợi hoặc dùng nút rip trực tiếp theo lựa chọn trên giao diện.
6. Chọn nơi lưu và theo dõi tiến trình.

Khả năng đọc đĩa phụ thuộc cấu trúc nguồn, ổ đĩa và khả năng của FFmpeg. Tài liệu này không khẳng định hỗ trợ giải mã mọi đĩa được bảo vệ hoặc mọi cấu hình Blu-ray; hãy chỉ xử lý nội dung bạn có quyền sử dụng.

### 5.4. Theo dõi thư mục

Tab **Theo dõi thư mục** cho phép chọn thư mục để ứng dụng nhận biết tệp media mới xuất hiện và đưa chúng vào luồng nhập/xử lý.

1. Chọn thư mục cần theo dõi.
2. Kích hoạt theo dõi bằng nút trên tab và kiểm tra trạng thái hiển thị.
3. Đặt preset và thư mục xuất như với chuyển đổi thông thường.
4. Chép một tệp media vào thư mục; chờ tệp được ghi xong để ứng dụng phát hiện và nhập.
5. Theo dõi hàng đợi và thông báo trạng thái. Dừng watcher khi không còn cần tự động theo dõi.

Watcher tập trung vào file mới/tên file mới trong thư mục đã chọn, không thay thế hệ thống sao lưu hoặc đồng bộ. Không nên dùng chung thư mục nguồn và đích nếu đầu ra cũng thuộc loại được theo dõi, để tránh xử lý lặp ngoài ý muốn.

### 5.5. Chuyển đổi Ảnh

Tab **Ảnh** xử lý hàng loạt JPG/JPEG, PNG, WebP, BMP, TIFF và GIF (lấy khung đầu tiên của GIF động).

1. Thêm ảnh hoặc thư mục ảnh.
2. Chọn định dạng đích: JPEG, PNG, WebP, BMP hoặc TIFF.
3. Chọn mức chất lượng Small, Balanced, High hoặc Maximum khi định dạng/encoder áp dụng tùy chọn chất lượng.
4. Chọn giữ kích thước gốc hoặc giới hạn cạnh dài nhất (2160/1440/1080/720 px); tỷ lệ ảnh được giữ nguyên.
5. Chọn thư mục đầu ra chung và bắt đầu. Tên đầu ra được đổi phần mở rộng tương ứng; khi trùng tên, ứng dụng thêm hậu tố thay vì ghi đè.

Ảnh gốc được giữ nguyên. Chuyển GIF sang định dạng ảnh tĩnh không giữ hoạt ảnh.

### 5.6. Cắt ghép Audio

Tab này có hai chế độ tách biệt:

**Cắt**

1. Chọn hoặc thả một tệp audio vào giao diện cắt.
2. Chờ waveform được tạo.
3. Đặt vùng cắt trực tiếp trên waveform: **nhấp** để tua, **kéo vào vùng trống** để tạo vùng chọn mới, **kéo tay xanh (IN) / đỏ (OUT)** để chỉnh điểm đầu/cuối. Hoặc gõ thời gian vào ô IN/OUT (ví dụ `01:23.500` hay `83.5`) rồi nhấn Enter; các nút ±0.1s / ±1s dùng để tinh chỉnh.
4. Nghe thử: **Nghe Đoạn Chọn** (bật **Lặp** nếu muốn), **▶ 3s đầu** / **▶ 3s cuối** để kiểm tra chính xác chỗ cắt.
5. Chọn định dạng đầu ra và xuất đoạn audio.

Phím tắt khi cắt (không áp dụng lúc đang gõ trong ô nhập): `Space` phát/tạm dừng, `I` / `O` đặt điểm đầu / cuối tại vị trí phát, `←` `→` tua 1 giây (`Shift` 0,1 giây, `Ctrl` 5 giây), `Home` về điểm đầu.

**Ghép**

1. Thêm các tệp/đoạn audio cần ghép.
2. Kéo thả để thay đổi thứ tự các đoạn.
3. Với từng đoạn, đặt thời gian bắt đầu/kết thúc hoặc mở waveform để cắt ngay trong timeline.
4. Nghe thử và kiểm tra thứ tự trước khi xuất.
5. Chọn MP3, AAC/M4A, Opus, FLAC hoặc WAV; MP3/AAC/Opus có bitrate 128–320 kbps trong giao diện.

File nguồn không bị chỉnh sửa. Các đoạn được ghép theo phạm vi người dùng chọn. Việc chuẩn hóa thông số kỹ thuật giữa các nguồn khác nhau có thể ảnh hưởng chất lượng; hãy kiểm tra đầu ra nếu nguồn có sample rate, bit depth hoặc số kênh khác nhau.

## 6. Preset và cấu hình theo máy

- **Preset chuẩn:** chọn nhanh cấu hình đầu ra thông dụng.
- **Thiết lập chuyên sâu:** điều chỉnh thông số encoder và chất lượng có sẵn cho loại tác vụ đang chọn.
- **Preset riêng:** nếu giao diện cung cấp chức năng lưu preset, đặt tên dễ nhớ để dùng lại thông số đã cấu hình.
- **Tự tối ưu:** để ứng dụng đề xuất mức chạy song song thận trọng dựa trên CPU, bộ nhớ khả dụng và việc dùng GPU. Tắt tùy chọn này khi muốn tự chọn số luồng.
- **GPU:** biểu tượng sáng/tối biểu thị trạng thái tăng tốc theo khả năng nhận diện và thiết lập hiện hành; trạng thái này không đảm bảo mọi codec đều chạy bằng GPU.

Nếu máy ít RAM, đang chạy nhiều ứng dụng nặng hoặc xử lý video độ phân giải cao, nên giảm số luồng và số tác vụ đồng thời để tránh thiếu tài nguyên.

## 7. Vấn đề thường gặp

| Hiện tượng | Cách xử lý |
|---|---|
| Không thấy file đầu ra | Kiểm tra đường dẫn trong mục thư mục đích, tùy chọn lưu cạnh nguồn và trạng thái từng tệp trong hàng đợi. |
| Thông báo thiếu FFmpeg | Tải và cài FFmpeg thủ công từ nguồn chính thức; đặt `tools\ffmpeg.exe` cạnh ứng dụng hoặc thêm FFmpeg vào `PATH`. Tải tự động đang tạm dừng cho đến khi có xác thực chữ ký nhà phát hành. |
| Encoder GPU lỗi hoặc không khả dụng | Tắt tăng tốc GPU, cập nhật driver đồ họa rồi thử lại; có thể dùng encoder phần mềm nếu được hỗ trợ. |
| Tệp không được nhận diện | Xác nhận định dạng được hỗ trợ, tệp đã chép xong và có quyền đọc thư mục. |
| Rip không thấy title/track | Kiểm tra lại nguồn ISO/IMG hoặc cấu trúc `VIDEO_TS`/`BDMV`, sau đó thử quét lại. Khả năng đọc có thể phụ thuộc đĩa và FFmpeg. |
| Không ghi được đầu ra | Chọn thư mục có quyền ghi, kiểm tra dung lượng trống và tránh đặt tệp đầu ra ở vị trí chỉ đọc. |
| Ứng dụng báo đang chạy | Tìm cửa sổ VT Media Convert hiện có hoặc thoát phiên trước rồi mở lại. |

Khi cần báo lỗi, ghi lại thông báo đầy đủ, tab đang dùng, định dạng nguồn/đích và phiên bản ứng dụng. Log nằm trong thư mục dữ liệu người dùng của VT Media Convert, thường là `%LOCALAPPDATA%\VTMediaConvert`.

## 8. Lưu ý về chất lượng và quyền sử dụng

- Mã hóa lossy nhiều lần có thể làm giảm chất lượng; nếu cần bảo toàn, ưu tiên luồng lossless và giữ nguyên sample rate/bit depth khi phù hợp.
- Bitrate cao không thể khôi phục chi tiết đã mất ở nguồn chất lượng thấp.
- CRF là thiết lập chất lượng tương đối, không phải cam kết dung lượng tệp cố định.
- Dùng GPU có thể nhanh hơn nhưng kết quả phụ thuộc encoder phần cứng, codec và driver.
- Luôn kiểm tra một vài tệp đầu ra trước khi chạy batch lớn hoặc xóa nguồn.
- Chỉ chuyển đổi, sao chép hoặc rip nội dung mà bạn có quyền sử dụng và tuân thủ pháp luật tại nơi cư trú.

## 9. Thông tin phát hành

- **Sản phẩm:** VT Media Convert
- **Phiên bản được mô tả:** 1.0.20
- **Kiến trúc:** Windows x64
- **Bản cài đặt:** `dist\installer\VTMediaConvert-Setup-1.0.20-win-x64.exe`
- **Bản portable/update:** `dist\portable\VTMediaConvert-Portable-1.0.20-win-x64.zip`
- **Manifest/checksum:** `dist\release-manifest.json`

Tên tệp và vị trí phát hành có thể thay đổi ở các phiên bản sau; hãy dùng gói mới nhất do nhà phát hành cung cấp.
