# VT Media Convert — Rà soát lỗi & đề xuất thiết kế lại giao diện

**Ngày:** 26/10/2026 · **Phiên bản:** 1.0.18 · **Stack:** WPF .NET 10, WPF-UI 4.3, LibVLCSharp, FFmpeg
**Phạm vi:** đọc mã `App`, `MainWindow` (xaml + code-behind), phần hàng đợi/pause/hậu xử lý của `MainViewModel`, `FfmpegProcessPauseCoordinator`, `GpuHardwareAccelerationService`, `DiscRipService` (đoạn probe). Chưa chạy app, chưa chạy test, chưa kiểm thử media thật. Các báo cáo cũ (`ANALYSIS_REPORT_*.md`) không được liệt kê lại; chỉ ghi các vấn đề **mới** hoặc **còn tồn tại**.

---

## 1. Tóm tắt

Mã nguồn nhìn chung chắc tay: có xử lý hủy, timeout, kill process tree, ghi file tạm rồi đổi tên, single-instance mutex. Không thấy lỗi gây mất dữ liệu. Vấn đề chính nằm ở:

1. Một vài **lỗi hành vi** nhỏ–vừa (mục 2).
2. **Giao diện** chưa nhất quán: 641 mã màu hex viết cứng (121 màu khác nhau), 12 cỡ chữ khác nhau, nhiều chữ 10–11.5 px, `MainWindow.xaml` dài 3.659 dòng chứa mọi thứ (mục 3).
3. **Cấu trúc**: `MainViewModel.cs` 3.374 dòng, khó bảo trì (mục 2.9).

---

## 2. Lỗi và rủi ro

| # | Mức | Vị trí | Vấn đề |
|---|-----|--------|--------|
| 2.1 | Trung bình | `GpuHardwareAccelerationService.cs:40-60` | **Kết quả dò GPU bị cache vĩnh viễn, kể cả khi chưa có FFmpeg.** Nếu lần đầu chưa tìm thấy ffmpeg, `caps` rỗng được lưu vào `_cachedCapabilities`; sau khi người dùng cài FFmpeg vào `tools\` thì app vẫn hiển thị "CPU thuần" và không dùng GPU cho tới khi khởi động lại. Nên không cache khi ffmpeg không khả dụng, hoặc cho nút "Dò lại". |
| 2.2 | Trung bình | `MainViewModel.cs:2445` (`PauseQueue`) | `_queueDispatchGate.Wait(0)` thất bại thì lệnh Tạm dừng **bị bỏ qua im lặng** (không báo gì). Xảy ra khi một worker vừa chiếm cổng trong tích tắc, người dùng bấm mà không thấy phản hồi. Nên dùng cờ `volatile` + kiểm tra ở worker thay vì dùng semaphore làm cờ nhị phân. |
| 2.3 | Thấp–TB | `App.xaml.cs:43-47` | `DispatcherUnhandledException` đặt `Handled = false` → **mọi exception UI đều làm app thoát**, kể cả lỗi vô hại (binding, converter). Đang ghi log nhưng không cho người dùng cơ hội lưu hàng đợi/tiếp tục. Đề xuất: hiện hộp thoại "Lỗi không mong muốn – Tiếp tục / Thoát", chỉ `Handled = true` với lỗi không nguy hiểm. |
| 2.4 | Thấp | `App.xaml.cs:37-41` | Handler `AppDomain.UnhandledException` gọi `MessageBox.Show` trên thread có thể không phải UI, và hiển thị nguyên `ExceptionObject` (stack trace) cho người dùng. Chỉ nên ghi log + thông báo ngắn. |
| 2.5 | Thấp | `DiscRipService.cs:613` | `Task.Run(...).GetAwaiter().GetResult()` — đồng bộ chặn thread. Chỉ an toàn nếu hàm chạy trên thread nền; nếu có ai gọi từ UI thread sẽ treo giao diện khi ffprobe chậm (đĩa quang). Nên chuyển hàm sang `async`. |
| 2.6 | Thấp | `GpuHardwareAccelerationService.cs:130-135` | `QueryFfmpegEncoders` chờ tối đa 3 s; máy chậm/antivirus quét lần đầu có thể timeout → danh sách encoder rỗng → app kết luận "không có GPU" rồi **cache luôn** (liên quan 2.1). `TestEncoder` cũng dò lần lượt 3 hãng + HEVC + AV1 nối tiếp, làm chậm khởi động. |
| 2.7 | Thấp | `MainViewModel.cs:2978-3003` | `QuoteCommandArgument` chỉ escape `"`; đường dẫn thư mục kết thúc bằng `\` (ví dụ `D:\Out\`) khi bọc trong dấu nháy sẽ thành `"D:\Out\"` → `\"` bị hiểu là dấu nháy thoát, làm hỏng các tham số phía sau. Cần `TrimEnd('\\')` hoặc nhân đôi dấu `\` cuối. |
| 2.8 | Thấp | `MainViewModel.cs:2484` (`ShouldAutomaticallyRetry`) | Phân loại lỗi để retry bằng so khớp chuỗi tiếng Anh của FFmpeg — dễ vỡ khi FFmpeg đổi thông điệp, và lỗi không khớp danh sách sẽ bị **retry vô ích** (ví dụ codec không hỗ trợ, encoder không có). Nên phân loại theo exit code/loại lỗi nội bộ. |
| 2.9 | Bảo trì | `MainViewModel*.cs`, `MainWindow.xaml` | God-class 3.374 dòng + 1 file XAML 3.659 dòng chứa 6 tab, 4 modal, mọi style. Khó test, khó thay đổi giao diện, dễ xung đột. Nên tách theo tab (UserControl + ViewModel con). |
| 2.10 | Thấp | `MainWindow.xaml.cs:37-39`, `:149`, `:207` | Dùng `MessageBox.Show` trực tiếp trong code-behind trong khi đã có `AppDialogService`. Giao diện hộp thoại không đồng bộ, khó test. |
| 2.11 | Thấp | `MainWindow.xaml:11` và `:114` | Hai tiêu đề khác nhau ("Hi-Res & Lossless Studio Converter" vs "Studio Hi-Res & Lossless Converter"). |
| 2.12 | Thấp | `VTMediaConvert.csproj:44` | `tools\ffmpeg.exe` là `Content` bắt buộc; thiếu file là build/publish lỗi. Nên có điều kiện `Exists(...)` hoặc thông báo rõ khi build. |
| 2.13 | Thấp | Thư mục gốc | 4 file `ANALYSIS_REPORT_*.md` + `HUONG_DAN_...md` nằm lẫn với mã; thư mục `publish\` (916 file, gồm cả LibVLC) nằm trong cây dự án — dễ bị đưa vào backup/commit nhầm. Nên chuyển báo cáo vào `docs\reports\` và thêm `.gitignore` cho `publish/`, `dist/`, `bin/`, `obj/`. Dự án hiện **chưa là git repo**, không có lịch sử thay đổi. |

**Đã xác minh là ổn (không phải lỗi):** pause/resume dùng `NtSuspendProcess` có hoàn tác khi lỗi; hủy khi đang pause vẫn kill được tiến trình; `finally` khôi phục trạng thái pause; ghi output kiểm tra file 0 byte; xác nhận trước khi tắt máy và trước khi chạy lệnh ngoài; `UseShellExecute=false` cho lệnh tùy chỉnh.

**Chưa kiểm tra (nên làm tiếp):** `FfmpegAudioConverterService` (1.004 dòng), phần còn lại của `DiscRipService`, `ConversionQueueStore`, `WatchFolderService`, và chạy `dotnet test` để xác nhận 80 test vẫn đạt.

---

## 3. Đánh giá giao diện hiện tại

**Thấy gì trong `MainWindow.xaml`:**

- Phong cách "neon" (gradient `#00F5FF → #7928CA → #FF0080 → #00FF87`) trên nền xanh đen; mỗi nhóm điều khiển một màu nhấn riêng (cyan, xanh lá, hồng) → rực rỡ nhưng **không có hệ thống**: màu nhấn không gắn với ý nghĩa.
- **641 lần** dùng màu hex trực tiếp, 121 màu khác nhau; `App.xaml` chỉ ghi đè brush của ComboBox. Đổi theme hay chỉnh tương phản phải sửa hàng trăm chỗ.
- Cỡ chữ: 10, 10.5, 11, 11.5, 12, 12.5, 13, 14, 15, 16, 18, 20 — **12 cỡ**, phần lớn nhãn chỉ 10–11.5 px; chữ xám `#94A3B8`/`#64748B` trên nền `#0D1524` có độ tương phản thấp.
- Thanh trên cùng nhồi trong một hàng: 6 tab, nút ☰, chẩn đoán, cập nhật, hướng dẫn, ô GPU, ô CPU + 2 checkbox ("Tự tối ưu", "Xác minh sâu"). Hẹp thì phải cuộn ngang.
- Tab dùng ký tự Unicode làm icon (`♫ ▣ ◉ ▱ ▧ ✂`) lẫn với `ui:SymbolIcon` — hai kiểu icon, hai tab đều tên "AUDIO" (một là chuyển đổi, một là cắt/ghép).
- Sidebar trái rộng tối đa 450 chứa rất nhiều ComboBox/checkbox xếp dọc, nhãn tiếng Việt kèm thuật ngữ tiếng Anh dài ("Chất lượng Bitrate (CBR/VBR)").
- Modal cỡ cố định (640, 880, 920×600, 940) — chật trên màn hình 1366×768 hoặc DPI 150%+.
- Cửa sổ mở **Maximized** mỗi lần, Mica + title bar tùy biến (tốt).
- Chỉ 4 chỗ có `AutomationProperties` → trình đọc màn hình gần như không dùng được.

---

## 4. Đề xuất thiết kế lại

### 4.1 Nguyên tắc

1. **Một tác vụ chính mỗi màn hình**: Thêm tệp → Chọn đích → Chuyển đổi. Cấu hình chi tiết ẩn sau "Nâng cao".
2. **Một màu nhấn duy nhất** (đề xuất cyan/teal `#2DD4BF`) + màu ngữ nghĩa (thành công/cảnh báo/lỗi). Bỏ gradient neon trừ thanh tiến độ.
3. **Thang kích thước cố định** thay vì giá trị tùy ý.
4. **Mọi màu/cỡ chữ/khoảng cách lấy từ `ResourceDictionary`** (Theme.xaml) — cho phép Sáng/Tối/Theo hệ thống.
5. Tối thiểu chữ 12 px cho nội dung, 11 px cho chú thích phụ.

### 4.2 Bố cục đề xuất

```
┌───────────────────────────────────────────────────────────────┐
│ ▣ VT Media Convert                         [GPU●]   ⚙  ?      │  ← title bar gọn
├──────┬────────────────────────────────────────────────────────┤
│      │  Hàng đợi (12)            [+ Thêm tệp] [+ Thêm thư mục]│
│ ♫    │ ┌────────────────────────────────────────────────────┐ │
│Audio │ │ ▸ song01.flac   FLAC 24/96   →  MP3 320   ✓ 100%   │ │
│ ▣    │ │ ▸ song02.wav    WAV 16/44    →  MP3 320   ▓▓░ 45%  │ │
│Video │ │ ▸ song03.dsf    DSD64        →  FLAC      Chờ      │ │
│ ◉    │ │        (kéo-thả tệp vào đây khi danh sách trống)   │ │
│ Đĩa  │ └────────────────────────────────────────────────────┘ │
│ ▧    ├────────────────────────────────────┬───────────────────┤
│ Ảnh  │ Định dạng đích: [MP3 320 kbps ▾]   │ Lưu vào: D:\Out ▾ │
│ ✂    │ Cài đặt chi tiết ▸ (thu gọn)       │ [ ▶ Chuyển đổi ]  │
│Chỉnh │                                    │                   │
│ ▱    ├────────────────────────────────────┴───────────────────┤
│Theo  │ Tổng 4/12 · 02:14 · còn ~06:30        ⏸  ⏹            │  ← status bar
│dõi   │                                                        │
└──────┴────────────────────────────────────────────────────────┘
```

**Thay đổi chính**

| Hiện tại | Đề xuất |
|----------|---------|
| 6 tab ngang + 6 nút tiện ích trên cùng | **Thanh điều hướng dọc bên trái** (icon + nhãn ngắn, thu gọn được), dùng `ui:NavigationView` có sẵn trong WPF-UI |
| Tab "AUDIO" trùng tên | Đổi: **Âm thanh**, **Video**, **Rip đĩa**, **Ảnh**, **Cắt/Ghép**, **Theo dõi thư mục** |
| Sidebar cấu hình 450 px đầy ComboBox | Dưới danh sách: **Preset** + **Thư mục đích** + nút Chuyển đổi; phần còn lại vào `Expander` "Cài đặt chi tiết" (hoặc panel trượt bên phải) |
| GPU/CPU/Tự tối ưu/Xác minh sâu trên thanh trên cùng | Gom vào **một chip GPU** ở title bar (tooltip trạng thái) + trang **Cài đặt** (hiệu năng, xác minh, hậu xử lý, cập nhật, chẩn đoán) |
| Chẩn đoán, Cập nhật, Hướng dẫn | Vào menu `⚙` / `?` |
| Cảnh báo thiếu FFmpeg dạng banner hồng | `ui:InfoBar` (Warning) trên đầu nội dung, kèm nút "Chỉ cách cài thủ công" |
| Danh sách trống | **Empty state** lớn: icon + "Kéo thả tệp vào đây hoặc bấm Thêm tệp" |
| Modal tiến độ/preview/editor cỡ cố định | `MaxWidth` + `Width="*"` co giãn, hoặc `ContentDialog` của WPF-UI |
| Hộp thoại `MessageBox` | `ui:Snackbar` cho thông báo nhẹ, `ContentDialog` cho xác nhận |

### 4.3 Bảng thiết kế (design tokens)

**Màu (Dark — mặc định)**

| Token | Giá trị | Dùng cho |
|-------|---------|----------|
| `Surface.0` | `#0B0F17` | Nền cửa sổ |
| `Surface.1` | `#111826` | Thẻ, danh sách |
| `Surface.2` | `#182233` | Hover, hàng chọn |
| `Border` | `#243044` | Viền 1 px |
| `Text.Primary` | `#E6EDF7` | Nội dung (tương phản ≥ 12:1) |
| `Text.Secondary` | `#9FB0C6` | Nhãn phụ (≥ 7:1) |
| `Accent` | `#2DD4BF` | Nút chính, tab đang chọn, tiến độ |
| `Success` / `Warning` / `Danger` | `#34D399` / `#FBBF24` / `#F87171` | Trạng thái |

Bổ sung bản **Sáng** cùng tên token để chuyển theme bằng `ApplicationThemeManager`.

**Chữ:** Segoe UI Variable — `Caption 12` · `Body 13` · `Subtitle 15 SemiBold` · `Title 20 SemiBold`. (4 cỡ thay cho 12 cỡ.)

**Khoảng cách:** lưới 4 px — `4 / 8 / 12 / 16 / 24`. **Bo góc:** `6` (điều khiển), `10` (thẻ). **Chiều cao điều khiển:** 36 px (đang rải rác 28/32/34/36).

### 4.4 Thành phần cần có

- `Theme.xaml` (token màu, cỡ chữ, spacing) + `Styles.xaml` (Button, ComboBox, CheckBox, ListViewItem, ProgressBar) gộp vào `App.xaml`.
- `Views\AudioView.xaml`, `VideoView.xaml`, `DiscRipView.xaml`, `ImageView.xaml`, `AudioEditorView.xaml`, `WatchFolderView.xaml`, `SettingsView.xaml` (UserControl) — mỗi view một ViewModel con. Giải quyết luôn 2.9.
- Dòng hàng đợi: tên tệp (đậm) + dòng phụ "định dạng nguồn → đích"; thanh tiến độ mảnh 4 px dưới dòng; chip trạng thái; menu `⋯` thay cho context menu 10 mục.
- Chế độ "Cơ bản / Nâng cao": mặc định chỉ Preset + thư mục đích; Nâng cao mở codec, bitrate, sample rate, DSP, phụ đề.
- Phím tắt: `Ctrl+O` thêm tệp, `Ctrl+Enter` bắt đầu, `Space` tạm dừng/tiếp tục, `Del` xóa mục chọn.
- Truy cập: `AutomationProperties.Name` cho mọi nút icon, focus ring rõ, thứ tự Tab hợp lý, kiểm tra DPI 125–200% và cỡ chữ lớn.

### 4.5 Lộ trình triển khai (đề xuất, từng bước nhỏ, mỗi bước build chạy được)

| Bước | Việc | Rủi ro | Ước lượng |
|------|------|--------|-----------|
| 0 | Sửa lỗi 2.1, 2.2, 2.3, 2.7 + chạy `dotnet test` | Thấp | 0,5 ngày |
| 1 | Tạo `Theme.xaml`/`Styles.xaml`, thay màu & cỡ chữ cứng bằng token (tìm-thay có kiểm soát), **chưa đổi bố cục** | Thấp | 1–2 ngày |
| 2 | Thay thanh tab bằng `NavigationView`; chuyển nút phụ vào menu/Settings; gom chip GPU | TB | 1–2 ngày |
| 3 | Tách từng tab thành UserControl + ViewModel con (bắt đầu từ Ảnh vì nhỏ nhất) | TB | 3–5 ngày |
| 4 | Panel "Nâng cao" thu gọn, empty state, dòng hàng đợi mới, modal co giãn | TB | 2–3 ngày |
| 5 | Chủ đề Sáng, kiểm thử DPI/trợ năng, chụp ảnh màn hình so sánh | Thấp | 1–2 ngày |

Gợi ý bắt đầu từ **Bước 0 + 1**: ít rủi ro nhất, cho thấy rõ cải thiện đồng nhất ngay cả khi chưa đổi bố cục.

---

## 5. Việc nên làm ngay (ưu tiên)

1. Sửa **2.1** (cache GPU rỗng) và **2.2** (Tạm dừng bị nuốt) — ảnh hưởng người dùng trực tiếp.
2. Sửa **2.3** — thay vì thoát app, hỏi người dùng và lưu hàng đợi.
3. Thêm `.gitignore`, `git init`, chuyển báo cáo vào `docs\reports\` (**2.13**).
4. Quyết định hướng thiết kế (mục 4) rồi triển khai theo bước 1 trước.
