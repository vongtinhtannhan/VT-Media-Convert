# Reliability Performance Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make VT Media Convert choose safe performance settings for each installed computer while eliminating remaining watch-folder, DiscRip, and startup reliability failures.

**Architecture:** A bounded watch-folder cache and serialized coordinator separate filesystem events from UI orchestration. A deterministic hardware profile service supplies automatic worker counts, while DiscRip consumes verified GPU capability rather than assuming NVENC. UI extraction is deferred until behavior is protected by tests.

**Tech Stack:** .NET 10, WPF, CommunityToolkit.Mvvm, MSTest, FFmpeg, TagLibSharp.

**Spec:** `docs/superpowers/specs/2026-09-22-reliability-performance-design.md`

## Global Constraints

- Target `net10.0-windows`; do not add a package dependency.
- Keep all FFmpeg process arguments in `ProcessStartInfo.ArgumentList`.
- Keep blocking I/O and FFmpeg work off the WPF dispatcher.
- Preserve existing codec defaults and user settings compatibility.
- Use MSTest and keep every existing test passing.
- This workspace is not a Git repository; do not run commit commands.

## Inline execution status (2026-09-22)

- Task 1 complete: bounded, TTL-based, version-aware watch-folder cache.
- Task 2 complete: serialized watch-folder import/conversion coordinator.
- Task 3 complete: automatic/manual worker tuning via `PerformanceProfile`, persisted setting, and XAML checkbox.
- Task 4 complete: asynchronous FFmpeg startup probe.
- Task 5 complete: safe fallback enumeration and verified-GPU opt-in for DiscRip.
- Task 6 partial: Watch Folder commands extracted to `MainViewModel.WatchFolder.cs`; larger XAML control extraction remains a follow-up.
- Task 7 partial/validated: self-contained `win-x64` publish profile and release checklist added; publish verified with `tools\\ffmpeg.exe` present. Installer smoke test remains environment-dependent because Inno Setup is not installed on this machine.

---

## File Structure

| File | Responsibility |
|---|---|
| `Models/PerformanceProfile.cs` | Immutable hardware summary and automatic worker recommendation. |
| `Services/PerformanceProfileService.cs` | Deterministic recommendation policy, independent of WPF. |
| `Services/WatchFolderService.cs` | File readiness and bounded dedupe only. |
| `Services/WatchFolderImportCoordinator.cs` | Serial import/conversion orchestration for watch events. |
| `ViewModels/MainViewModel.cs` | Compose services, expose auto/manual mode, delegate watch events. |
| `Services/FfmpegAudioConverterService.cs` | Async FFmpeg availability probe. |
| `Services/DiscRipService.cs` | Safe fallback enumeration and verified GPU selection. |
| `Tests/ConverterTests.cs` | Unit and integration regressions for each behavior. |

### Task 1: Make watch-folder dedupe bounded and version-aware

**Files:**
- Modify: `Services/WatchFolderService.cs:7-105`
- Test: `Tests/ConverterTests.cs`

**Interfaces:**
- Produces: `internal readonly record struct WatchedFileFingerprint(string Path, long Length, long LastWriteUtcTicks)`.
- Produces: `internal bool TryMarkForProcessing(WatchedFileFingerprint fingerprint, DateTimeOffset now)`.

- [ ] **Step 1: Write failing dedupe tests**

```csharp
[TestMethod]
public void WatchFolderAcceptsReplacementAtSamePath()
{
    var cache = new WatchFolderService.ProcessingCache(TimeSpan.FromMinutes(30), 4);
    var first = new WatchedFileFingerprint(@"C:\\Inbox\\song.flac", 100, 10);
    var replacement = new WatchedFileFingerprint(@"C:\\Inbox\\song.flac", 200, 20);

    Assert.IsTrue(cache.TryMarkForProcessing(first, DateTimeOffset.UnixEpoch));
    Assert.IsTrue(cache.TryMarkForProcessing(replacement, DateTimeOffset.UnixEpoch));
}
```

- [ ] **Step 2: Run the focused test and verify it fails**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore --filter "FullyQualifiedName~WatchFolderAcceptsReplacementAtSamePath"`

Expected: FAIL because `ProcessingCache` and `WatchedFileFingerprint` do not exist.

- [ ] **Step 3: Add the bounded cache**

```csharp
internal sealed class ProcessingCache
{
    private readonly Dictionary<WatchedFileFingerprint, DateTimeOffset> _entries = new();
    private readonly TimeSpan _ttl;
    private readonly int _capacity;

    internal bool TryMarkForProcessing(WatchedFileFingerprint fingerprint, DateTimeOffset now)
    {
        Prune(now);
        if (_entries.ContainsKey(fingerprint)) return false;
        if (_entries.Count >= _capacity) _entries.Remove(_entries.OrderBy(x => x.Value).First().Key);
        _entries[fingerprint] = now;
        return true;
    }
}
```

Build the fingerprint from `new FileInfo(filePath).Length` and `LastWriteTimeUtc.Ticks` after the file becomes unlocked. Replace `_processedFiles` with this cache under the existing lock.

- [ ] **Step 4: Add TTL and capacity regression tests**

```csharp
Assert.IsTrue(cache.TryMarkForProcessing(first, DateTimeOffset.UnixEpoch));
Assert.IsFalse(cache.TryMarkForProcessing(first, DateTimeOffset.UnixEpoch.AddMinutes(1)));
Assert.IsTrue(cache.TryMarkForProcessing(first, DateTimeOffset.UnixEpoch.AddMinutes(31)));
```

- [ ] **Step 5: Run the focused tests**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore --filter "FullyQualifiedName~WatchFolder"`

Expected: all watch-folder cache tests pass.

### Task 2: Serialize watch imports and awaited auto-conversion

**Files:**
- Create: `Services/WatchFolderImportCoordinator.cs`
- Modify: `ViewModels/MainViewModel.cs:467-478,1890-1920,2110-2124`
- Test: `Tests/ConverterTests.cs`

**Interfaces:**
- Consumes: `Func<string, Task> importAsync`, `Func<Task> startConversionAsync`, `Func<bool> canStartConversion`.
- Produces: `Task EnqueueAsync(string filePath)`.

- [ ] **Step 1: Write a sequencing test**

```csharp
[TestMethod]
public async Task WatchFolderCoordinatorRunsBurstSequentially()
{
    var calls = new List<string>();
    var coordinator = new WatchFolderImportCoordinator(
        file => { calls.Add($"import:{file}"); return Task.CompletedTask; },
        () => { calls.Add("convert"); return Task.CompletedTask; },
        () => true);

    await Task.WhenAll(coordinator.EnqueueAsync("a.flac"), coordinator.EnqueueAsync("b.flac"));
    CollectionAssert.AreEqual(new[] { "import:a.flac", "convert", "import:b.flac", "convert" }, calls);
}
```

- [ ] **Step 2: Run the focused test and verify it fails**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore --filter "FullyQualifiedName~WatchFolderCoordinatorRunsBurstSequentially"`

Expected: FAIL because `WatchFolderImportCoordinator` does not exist.

- [ ] **Step 3: Implement the coordinator**

```csharp
public sealed class WatchFolderImportCoordinator : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    public async Task EnqueueAsync(string filePath)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await _importAsync(filePath); if (_canStartConversion()) await _startConversionAsync(); }
        finally { _gate.Release(); }
    }
}
```

In `MainViewModel`, invoke it with a dispatcher-safe import delegate:

```csharp
file => Application.Current.Dispatcher
    .InvokeAsync(() => ProcessImportedPathsAsync(new[] { file }))
    .Task.Unwrap()
```

Use the same `Unwrap()` form for `StartConversion`. Replace the current `async` lambda passed to `Dispatcher.InvokeAsync`.

- [ ] **Step 4: Add exception and no-ready-file tests**

Verify the gate releases after a throwing import and that `startConversionAsync` is not called when `canStartConversion` returns false.

- [ ] **Step 5: Run the focused tests**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore --filter "FullyQualifiedName~WatchFolder"`

Expected: all watch-folder tests pass without timing delays.

### Task 3: Add adaptive performance profile and manual override

**Files:**
- Create: `Models/PerformanceProfile.cs`
- Create: `Services/PerformanceProfileService.cs`
- Modify: `ViewModels/MainViewModel.cs:390-404,1655-1735`
- Modify: `MainWindow.xaml` performance settings section
- Test: `Tests/ConverterTests.cs`

**Interfaces:**
- Produces: `public sealed record PerformanceProfile(int LogicalProcessorCount, long AvailableMemoryBytes, bool IsGpuEncodingAvailable, int RecommendedWorkerCount, string Reason)`.
- Produces: `public PerformanceProfile Create(string outputDirectory, GpuHardwareCapabilities? gpuCapabilities, int logicalProcessorCount, long availableMemoryBytes)`.

- [ ] **Step 1: Write deterministic profile tests**

```csharp
[DataTestMethod]
[DataRow(2, 4L * 1024 * 1024 * 1024, false, 1)]
[DataRow(8, 16L * 1024 * 1024 * 1024, false, 3)]
[DataRow(16, 32L * 1024 * 1024 * 1024, true, 4)]
public void PerformanceProfileCapsAutomaticWorkers(int cores, long memory, bool gpu, int expected)
{
    var profile = new PerformanceProfileService().Create(@"C:\\Output", new GpuHardwareCapabilities { HasHardwareEncoder = gpu }, cores, memory);
    Assert.AreEqual(expected, profile.RecommendedWorkerCount);
}
```

- [ ] **Step 2: Run the focused test and verify it fails**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore --filter "FullyQualifiedName~PerformanceProfileCapsAutomaticWorkers"`

Expected: FAIL because profile types do not exist.

- [ ] **Step 3: Implement recommendation policy**

Set workers to 1 for fewer than 4 GiB available memory or 2 cores; otherwise start at `logicalProcessorCount / 2`, cap at 3 for CPU encoding, cap at 4 for verified GPU encoding, and cap all outcomes at 4. Use `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes` in production; tests pass explicit values.

- [ ] **Step 4: Add settings and UI binding**

Add `UseAutomaticPerformanceProfile` to `UserSettings`, defaulting to `true` when missing. When true, set `MaxParallelThreads` from `PerformanceProfile.RecommendedWorkerCount`; when false, preserve the existing 1 to 32 selected value. Display `PerformanceProfile.Reason` near the worker selector and expose a checkbox named “Tự tối ưu theo máy này”.

- [ ] **Step 5: Run profile and settings tests**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore --filter "FullyQualifiedName~PerformanceProfile"`

Expected: profile worker caps and JSON backward-compatible defaults pass.

### Task 4: Make FFmpeg startup probing non-blocking

**Files:**
- Modify: `Services/IAudioConverterService.cs`
- Modify: `Services/FfmpegAudioConverterService.cs:22-67`
- Modify: `ViewModels/MainViewModel.cs:678-716`
- Test: `Tests/ConverterTests.cs`

**Interfaces:**
- Produces: `Task<(bool IsAvailable, string VersionInfo)> CheckFfmpegAvailableAsync(CancellationToken cancellationToken = default)`.

- [ ] **Step 1: Write the asynchronous availability test**

```csharp
[TestMethod]
public async Task FfmpegAvailabilityProbeReturnsVersionWhenBundledBinaryExists()
{
    var converter = new FfmpegAudioConverterService();
    var result = await converter.CheckFfmpegAvailableAsync();
    Assert.IsTrue(result.IsAvailable);
    Assert.IsFalse(string.IsNullOrWhiteSpace(result.VersionInfo));
}
```

- [ ] **Step 2: Run the focused test and verify it fails**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore --filter "FullyQualifiedName~FfmpegAvailabilityProbeReturnsVersionWhenBundledBinaryExists"`

Expected: FAIL because the async interface does not exist.

- [ ] **Step 3: Implement the probe without blocking the dispatcher**

Use `ProcessStartInfo.ArgumentList.Add("-version")`, start stdout reading with `ReadToEndAsync`, and await `WaitForExitAsync` with a linked 3-second timeout cancellation token. Kill the process on timeout. Keep the current synchronous method only as a compatibility wrapper that calls the async method from a worker context; `MainViewModel` must use only the async method.

- [ ] **Step 4: Update startup state**

Set `IsFfmpegAvailable = false` and status text to “Đang kiểm tra FFmpeg...” before starting the background probe. Once complete, update `IsFfmpegAvailable`, `FfmpegStatusText`, and GPU state on the dispatcher. Show the download action only after a completed unavailable result.

- [ ] **Step 5: Run availability and full tests**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore`

Expected: all tests pass with zero skipped tests.

### Task 5: Harden DiscRip enumeration and GPU selection

**Files:**
- Modify: `Services/IDiscRipService.cs:29`
- Modify: `Services/DiscRipService.cs:79-96,439-523`
- Test: `Tests/ConverterTests.cs`

**Interfaces:**
- Changes: `BuildRipFfmpegArguments(DiscRipInfo disc, DiscTitleItem title, ConversionPreset preset, string outputFilePath, DiscRipMode ripMode, GpuHardwareCapabilities? gpuCapabilities = null)`.

- [ ] **Step 1: Write GPU fallback tests**

```csharp
[TestMethod]
public void DiscRipUsesSoftwareCodecWhenGpuIsNotVerified()
{
    var args = new DiscRipService().BuildRipFfmpegArguments(disc, title, preset, @"C:\\Out\\movie.mkv", DiscRipMode.Transcode, new GpuHardwareCapabilities());
    CollectionAssert.Contains(args, "libx264");
    CollectionAssert.DoesNotContain(args, "h264_nvenc");
}
```

- [ ] **Step 2: Run the focused test and verify it fails**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore --filter "FullyQualifiedName~DiscRipUsesSoftwareCodecWhenGpuIsNotVerified"`

Expected: FAIL because the builder selects NVENC solely from the preset.

- [ ] **Step 3: Implement verified encoder selection**

Choose `gpuCapabilities.H264Encoder`, `HevcEncoder`, or `Av1Encoder` only if `preset.UseGpuAcceleration`, `gpuCapabilities?.HasHardwareEncoder == true`, and the selected encoder is not the software default. Otherwise retain `libx264`, `libx265`, or `libsvtav1`.

- [ ] **Step 4: Replace fallback enumeration**

Use this enumeration options instance for fallback `.vob` and `.m2ts` scans:

```csharp
var options = new EnumerationOptions
{
    RecurseSubdirectories = true,
    IgnoreInaccessible = true,
    AttributesToSkip = FileAttributes.ReparsePoint
};
```

Stop collecting after 200 candidate paths. Preserve the existing top-10 display policy after sorting by `FileInfo.Length`.

- [ ] **Step 5: Run DiscRip tests**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore --filter "FullyQualifiedName~DiscRip"`

Expected: remux, extraction, GPU fallback, escaping, and queue-item tests pass.

### Task 6: Split high-churn UI ownership without behavior changes

**Files:**
- Create: `ViewModels/WatchFolderViewModel.cs`
- Create: `ViewModels/AnalysisViewModel.cs`
- Create: `Views/WatchFolderView.xaml`
- Create: `Views/AnalysisView.xaml`
- Modify: `ViewModels/MainViewModel.cs`
- Modify: `MainWindow.xaml`
- Test: `Tests/ConverterTests.cs`

**Interfaces:**
- Produces: `WatchFolderViewModel(WatchFolderService service, WatchFolderImportCoordinator coordinator)`.
- Produces: `AnalysisViewModel(SpectralAnalyzerService spectralAnalyzer, ReplayGainService replayGainService, WaveformService waveformService)`.

- [ ] **Step 1: Write behavior-preserving tests before extraction**

Add tests that call the existing output-name formatter, waveform target selection, and ReplayGain target selection through the extracted ViewModel public methods. Assert no source file is changed during analysis-only commands.

- [ ] **Step 2: Extract watch-folder state and commands**

Move `WatchFolderPath`, `IsWatchFolderActive`, `WatchFolderStatusText`, start/stop commands, and event subscription disposal into `WatchFolderViewModel`. Keep `MainViewModel` responsible only for exposing `WatchFolder` and wiring the queue import delegate.

- [ ] **Step 3: Extract analysis state and commands**

Move spectrogram path, fake Hi-Res summary, waveform trimmer state, and ReplayGain state into `AnalysisViewModel`. Keep `AudioFileItem` as the selected-item contract.

- [ ] **Step 4: Replace XAML sections with controls**

Move only the existing watch-folder and analysis markup into the two UserControls. Bind each control to `MainViewModel.WatchFolder` or `MainViewModel.Analysis`; do not restyle controls in this task.

- [ ] **Step 5: Run full verification**

Run: `dotnet test .\Tests\VTMediaConvert.Tests.csproj --no-restore`

Run: `dotnet build .\VTMediaConvert.csproj --no-restore`

Expected: all tests pass; build has zero warnings/errors; `MainViewModel.cs` and `MainWindow.xaml` each lose the extracted feature code.

### Task 7: Verify dependency compatibility and release packaging

**Files:**
- Modify only if evidence requires it: `VTMediaConvert.csproj`, `Tests/VTMediaConvert.Tests.csproj`, `installer/VTMediaConvert.iss`, `installer/build_installer.ps1`
- Test: `Tests/ConverterTests.cs`

- [ ] **Step 1: Check suppressed compatibility warnings**

Temporarily remove `;NU1701` from both `NoWarn` properties in a local working copy and run:

`dotnet restore .\VTMediaConvert.csproj`

`dotnet build .\VTMediaConvert.csproj --no-restore`

If no NU1701 warning appears, permanently remove the suppression. If a warning appears, restore the suppression and record the exact package, version, and warning text in `ANALYSIS_REPORT_2026-09-22_FINAL.md`.

- [ ] **Step 2: Publish the release candidate**

Run: `dotnet publish .\VTMediaConvert.csproj -c Release -r win-x64 --self-contained true -o .\publish\win-x64`

Expected: publish contains `VTMediaConvert.exe` and `tools\ffmpeg.exe`.

- [ ] **Step 3: Build the installer**

Run: `.\installer\build_installer.ps1 -Configuration Release`

Expected: installer output in `dist\installer` has the VT Media Convert name and uses the executable icon for Start Menu/Desktop shortcuts.

- [ ] **Step 4: Perform release smoke test**

On a clean Windows user profile, confirm: application title is VT Media Convert; icon displays in executable and shortcut; bundled FFmpeg is detected; one audio conversion succeeds; cancel leaves no `ffmpeg.exe` child process.

- [ ] **Step 5: Update the report**

Append release verification date, installer filename, SHA-256, and smoke-test result to `ANALYSIS_REPORT_2026-09-22_FINAL.md`.

## Plan Self Review

- Spec coverage: Tasks 1-2 cover watch-folder reliability, Task 3 covers adaptive performance, Task 4 covers non-blocking startup, Task 5 covers DiscRip/GPU, Task 6 covers maintainability, and Task 7 covers dependency/release verification.
- Placeholder scan: no TBD/TODO markers; each task contains concrete files, interfaces, commands, and expected outcomes.
- Type consistency: the coordinator, profile, cache, and GPU argument signatures are defined before their consuming tasks.
