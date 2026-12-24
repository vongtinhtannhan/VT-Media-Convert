# Tách VideoToolsViewModel khỏi MainViewModel — Kế hoạch triển khai

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Cửa sổ "Công cụ video" (cắt, xuất GIF, ghép) có ViewModel riêng, không còn là một phần của `MainViewModel`; người dùng không thấy khác biệt nào.

**Architecture:** `VideoToolsViewModel` giữ toàn bộ trạng thái và lệnh của cửa sổ. Nó chỉ biết ứng dụng chính qua interface hẹp `IVideoToolsHost`, do `MainViewModel` cài đặt. `MainViewModel` sở hữu một instance duy nhất (`VideoTools`), nghe `PropertyChanged` của nó để cập nhật trạng thái bận chung.

**Tech Stack:** .NET 10 WPF, CommunityToolkit.Mvvm, MSTest 4.

**Spec:** Không có spec riêng. Yêu cầu nằm ở Goal và Global Constraints; căn cứ là phân tích phụ thuộc ngày 25/12/2026: VideoTools chỉ cần `OutputDirectory`, `SaveInSourceFolder`, `ResolveFileOutputDirectory`, `CurrentSettings`, `_dialogs`, `HasUnseenFailure`; phần còn lại chỉ dùng `IsVideoToolBusy`, `VideoToolProgress`, `_videoToolCts`.

## Global Constraints

- Không đổi hành vi, chuỗi giao diện hay tên file đầu ra.
- **Giữ nguyên tên mọi property và command** (`VideoToolFile`, `IsVideoToolBusy`, `TrimVideoFastCommand`…). Nhờ vậy `Controls/VideoToolsWindow.xaml` không phải sửa: chỉ `DataContext` đổi.
- Chuỗi hiển thị cho người dùng bằng tiếng Việt.
- Không tách phần nào khác; không tạo interface "tác vụ bận" chung khi mới có một nơi dùng.
- Không thêm thư viện, không tăng phiên bản ứng dụng.

## Review Focus

1. Đổi thư mục lưu sau khi cửa sổ đã mở: lần cắt kế tiếp phải dùng thư mục mới (Task 1, `OutputFolderIsReadWhenTheCutStarts`).
2. Thoát ứng dụng khi đang cắt: FFmpeg phải dừng (Task 1, `ClosingTheAppStopsARunningCut`).
3. Binding sai `DataContext` không báo lỗi mà chỉ hiện trống (Task 1, `WindowBindingsFollowTheViewModel`).
4. Đóng rồi mở lại cửa sổ: file đang mở và danh sách ghép vẫn còn (Task 2, `ReopeningTheWindowKeepsItsState`).
5. Đổi preset trong lúc đang ghép: lần ghép đang chạy không bị ảnh hưởng (Task 2, `HostHandsOutACopyOfTheSettings`).

## Bản đồ file

| File | Thay đổi |
|---|---|
| `ViewModels/VideoToolsViewModel.cs` | Mới: `IVideoToolsHost`, `MergeVideo` (chuyển sang), `VideoToolsViewModel` |
| `ViewModels/MainViewModel.VideoTools.cs` | Rút còn property `VideoTools`, cài đặt host và nối sự kiện |
| `ViewModels/MainViewModel.BusyState.cs` | Đọc trạng thái từ `VideoTools`; tách hàm `OnBusyChanged()` |
| `ViewModels/MainViewModel.cs` | Constructor tạo `VideoTools`; `Dispose` hủy qua `VideoTools` |
| `Controls/VideoToolsWindow.xaml.cs` | Nhận `VideoToolsViewModel` |
| `MainWindow.xaml.cs` | `OpenVideoTools_Click` dùng `ViewModel.VideoTools` |
| `Tests/VideoToolsCharacterizationTests.cs` | Mới |
| `Tests/VideoToolsViewModelTests.cs`, `VideoToolsUiTests.cs`, `ReviewFixUiTests.cs`, `KeepAwakeTests.cs` | Đổi đường truy cập / thêm test |
| `CLAUDE.md`, `AGENTS.md` | Cập nhật mô tả kiến trúc |

---

### Task 1: Khóa hành vi hiện tại bằng test

Các test này phải **qua ngay** trên code chưa sửa. Nếu test nào hỏng, dừng lại và tìm hiểu trước khi sang Task 2.

**Files:**
- Create: `Tests/VideoToolsCharacterizationTests.cs`
- Modify: `Tests/KeepAwakeTests.cs` (danh sách `tasks` trong `EveryKindOfTaskKeepsTheComputerAwakeUntilItEnds`)

**Interfaces:**
- Consumes: `TestHost.CreateViewModel`, `TestHost.WithDispatcherAsync`, `VideoTestFiles.CreateAsync`.
- Produces: năm test, được Task 2 chuyển sang `vm.VideoTools`.

- [ ] **Step 1: Chạy toàn bộ test, ghi lại số test qua/hỏng làm mốc**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj`

- [ ] **Step 2: Viết lớp test**

Mỗi test tạo `TestHost.TempDirectory`, chạy trong `TestHost.WithDispatcherAsync`, tạo `vm` bằng `TestHost.CreateViewModel(temp.Path)` và gọi `vm.Dispose()` trong `finally` (trừ test 4, vì nó tự gọi).

```csharp
// 1. BusyAndProgressReachTheAppStatus
var raised = new List<string?>();
vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
vm.IsVideoToolBusy = true;
vm.VideoToolProgress = 40;
Assert.IsTrue(vm.IsAnyTaskRunning);
Assert.AreEqual(40, vm.RunningTaskPercent, 0.0001);
CollectionAssert.Contains(raised, "IsAnyTaskRunning");
Assert.IsGreaterThanOrEqualTo(2, raised.Count(n => n == "RunningTaskPercent"));
vm.IsVideoToolBusy = false;
Assert.IsFalse(vm.IsAnyTaskRunning);

// 2. AFailedCutIsReportedAsAnUnseenFailure
vm.VideoToolFile = Path.Combine(temp.Path, "mất.mp4");
vm.VideoMarkOutSeconds = 2;
await vm.TrimVideoPreciseCommand.ExecuteAsync(null);
Assert.IsTrue(vm.HasUnseenFailure);
Assert.AreEqual("Không hoàn tất được.", vm.VideoToolStatus);

// 3. OutputFolderIsReadWhenTheCutStarts — video 3 giây nằm trong thư mục con `source`
await vm.OpenVideoToolFileAsync(video);
vm.VideoMarkOutSeconds = 1;
vm.SaveInSourceFolder = true;
await vm.TrimVideoPreciseCommand.ExecuteAsync(null);
Assert.HasCount(2, Directory.GetFiles(source));

// 4. ClosingTheAppStopsARunningCut — video dài 120 giây
await vm.OpenVideoToolFileAsync(video);
var run = vm.TrimVideoPreciseCommand.ExecuteAsync(null);
vm.Dispose();
await run;
Assert.AreEqual("Đã dừng.", vm.VideoToolStatus);

// 5. WindowBindingsFollowTheViewModel — tạo cửa sổ như WindowAndSettingsPanelLoad
vm.VideoToolDurationSeconds = 42;
await Dispatcher.Yield(DispatcherPriority.Background);
Assert.AreEqual(42, window.PositionSlider.Maximum, 0.0001);
Assert.AreSame(vm.MergeVideos, window.MergeList.ItemsSource);
window.Close();
```

- [ ] **Step 3: Thêm `value => vm.IsVideoToolBusy = value` vào mảng `tasks` của `KeepAwakeTests`**

- [ ] **Step 4: Chạy test**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --filter "FullyQualifiedName~VideoTools|FullyQualifiedName~KeepAwake"`
Expected: PASS toàn bộ.

- [ ] **Step 5: Commit** — `Pin down the video tools behaviour before extracting it`

---

### Task 2: Tách ViewModel

Phải làm trọn trong một commit: đổi giữa chừng thì không biên dịch được.

**Files:** các file còn lại trong bản đồ file, và `Tests/VideoToolsCharacterizationTests.cs`.

**Interfaces:**
- Consumes: năm test của Task 1.
- Produces:

```csharp
/// <summary>What the video tools need from the main window.</summary>
internal interface IVideoToolsHost
{
    IDialogService Dialogs { get; }
    /// <summary>Folder for the output of this source, from the current save settings.</summary>
    string ResolveOutputDirectory(string sourcePath);
    /// <summary>A copy, so later preset changes do not reach a running job.</summary>
    ConversionPreset CloneCurrentSettings();
    void ReportFailure();
}

public sealed partial class VideoToolsViewModel : ObservableObject
{
    internal VideoToolsViewModel(IVideoToolsHost host);
    // mọi thành viên public hiện có của MainViewModel.VideoTools.cs, giữ nguyên tên
}

public partial class MainViewModel // : IVideoToolsHost, cài đặt tường minh
{
    public VideoToolsViewModel VideoTools { get; }
}

internal VideoToolsWindow(VideoToolsViewModel viewModel, Func<Task<LibVLC>> libVlc);
```

- [ ] **Step 1: Chuyển test sang API mới**

Trong `VideoToolsCharacterizationTests`, `VideoToolsViewModelTests`, `MergeListMoveTests` (`VideoToolsUiTests.cs`), `ReviewFixUiTests` và `KeepAwakeTests`: thành viên của VideoTools đi qua `vm.VideoTools.`, cửa sổ nhận `vm.VideoTools`. Các thành viên `IsAnyTaskRunning`, `RunningTaskPercent`, `HasUnseenFailure`, `OutputDirectory`, `SaveInSourceFolder`, `KeepAwake` và `Dispose` vẫn ở `vm`; `VideoAdjustPanel` vẫn nhận `vm`. Không sửa giá trị nào trong các assert.

- [ ] **Step 2: Thêm hai test vào `VideoToolsCharacterizationTests`**

```csharp
// ReopeningTheWindowKeepsItsState
vm.VideoTools.AddMergeVideos(["a.mp4", "b.mp4"]);
NewWindow(vm).Close();
var second = NewWindow(vm);
await Dispatcher.Yield(DispatcherPriority.Background);
Assert.AreEqual(2, second.MergeList.Items.Count);
second.Close();

// HostHandsOutACopyOfTheSettings
var copy = ((IVideoToolsHost)vm).CloneCurrentSettings();
Assert.AreNotSame(vm.CurrentSettings, copy);
```

- [ ] **Step 3: Build để thấy test hỏng**

Run: `dotnet build .\Tests\VTMediaConvert.Tests.csproj`
Expected: FAIL, `MainViewModel` không có `VideoTools`.

- [ ] **Step 4: Tạo `ViewModels/VideoToolsViewModel.cs`**

Chuyển nguyên văn `MergeVideo` và toàn bộ thân phần VideoTools. Chỉ thay:
- `_dialogs` → `host.Dialogs`
- `ResolveFileOutputDirectory(x, OutputDirectory, SaveInSourceFolder)` → `host.ResolveOutputDirectory(x)`, vẫn gọi **trước** `RunVideoToolAsync` để đọc cài đặt trên luồng UI
- `CurrentSettings.Clone()` → `host.CloneCurrentSettings()`
- `HasUnseenFailure |= failed` → `if (failed) host.ReportFailure();`, vẫn **sau** `IsVideoToolBusy = false`

- [ ] **Step 5: Rút gọn `MainViewModel.VideoTools.cs`**

Cài đặt tường minh `IVideoToolsHost`; `ReportFailure` đặt `HasUnseenFailure = true`. Thêm `OnVideoToolsPropertyChanged(object?, PropertyChangedEventArgs)`: `IsVideoToolBusy` gọi `OnBusyChanged()`; `VideoToolProgress` phát `PropertyChanged` cho `RunningTaskPercent`.

- [ ] **Step 6: Sửa `MainViewModel.BusyState.cs`**

Đưa thân nhánh `case` về cờ bận vào `private void OnBusyChanged()`, giữ nguyên thứ tự câu lệnh. Bỏ `IsVideoToolBusy` và `VideoToolProgress` khỏi `switch`; ba biểu thức tính trạng thái đọc `VideoTools.IsVideoToolBusy` / `VideoTools.VideoToolProgress`.

- [ ] **Step 7: Sửa `MainViewModel.cs`**

Trong constructor, ngay sau dòng gán `_dialogs`: tạo `VideoTools` rồi đăng ký `PropertyChanged`. Phải đặt ở đây vì các property gán phía sau có thể đọc trạng thái bận. Trong `Dispose`: `try { VideoTools.CancelVideoTool(); } catch { }` thay cho `_videoToolCts?.Cancel()`. Hai object cùng vòng đời nên không cần hủy đăng ký.

- [ ] **Step 8: Sửa hai file code-behind**

`VideoToolsWindow.xaml.cs`: đổi kiểu của field và tham số, đổi `nameof(MainViewModel.…)` thành `nameof(VideoToolsViewModel.…)`. `MainWindow.xaml.cs`: truyền `ViewModel.VideoTools`, và dùng nó cho `IsVideoToolBusy` / `OpenVideoToolFileAsync`; `OfferFfprobeAsync` và `AudioFiles` vẫn ở `ViewModel`.

- [ ] **Step 9: Chạy test liên quan**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --filter "FullyQualifiedName~VideoTools|FullyQualifiedName~MergeListMove|FullyQualifiedName~ReviewFixUi|FullyQualifiedName~KeepAwake|FullyQualifiedName~TaskbarProgress"`
Expected: PASS toàn bộ.

- [ ] **Step 10: Kiểm tra XAML không đổi và không còn tham chiếu cũ**

Run: `git diff --stat -- Controls/VideoToolsWindow.xaml` → không in gì.
Run: `git grep -n "_videoToolCts" -- ViewModels` → chỉ có `VideoToolsViewModel.cs`.

- [ ] **Step 11: Chạy toàn bộ test**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj`
Expected: không có test hỏng mới so với mốc ở Task 1; tổng số tăng thêm 7.

- [ ] **Step 12: Thử tay trong ứng dụng**

`dotnet run --project .\VTMediaConvert.csproj`, mở Công cụ video:
- mở một video, kéo hai mốc, thấy khung hình và dải ảnh;
- cắt chính xác: thanh tiến độ và taskbar cùng chạy, nút "Dừng" hoạt động;
- xuất GIF; ghép hai video sau khi kéo đổi thứ tự;
- đóng rồi mở lại cửa sổ: danh sách ghép còn nguyên.

- [ ] **Step 13: Cập nhật `CLAUDE.md` và `AGENTS.md`**

Ở đoạn "Single-window MVVM" thêm: "`VideoToolsViewModel` is separate and reaches the app only through `IVideoToolsHost`; follow it when extracting another feature."

- [ ] **Step 14: Commit** — `Extract VideoToolsViewModel from MainViewModel`

## Quay lui

Task 2 là một commit duy nhất, nên `git revert` commit đó là đủ. Test của Task 1 vẫn dùng được với code cũ.
