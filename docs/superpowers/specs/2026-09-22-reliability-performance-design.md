# Reliability Performance Design

## Purpose

Make VT Media Convert adapt safely to the computer it is installed on while removing the remaining reliability risks in watch folders, DiscRip, FFmpeg startup, and long-running batches.

## Goals

- Process watch-folder events once, in order, including a file replaced at the same path.
- Choose safe conversion concurrency from available CPU, memory, drive type, and verified GPU capability.
- Keep a manual advanced override without persisting an unsafe automatic value as a user choice.
- Never select a GPU encoder that has not been verified by FFmpeg probing.
- Avoid unbounded filesystem materialization and inaccessible-directory failures during disc scanning.
- Reduce the responsibilities held by `MainViewModel` and `MainWindow.xaml` without changing user-facing behavior.

## Non Goals

- No new package dependency.
- No change to audio/video codec quality defaults.
- No cloud telemetry, background upload, or hardware fingerprint persistence.
- No automatic GPU overclocking, priority change, or system-wide tuning.

## Architecture

`WatchFolderService` owns only stable-file detection and bounded deduplication. A new `WatchFolderImportCoordinator` owns serial execution on the WPF dispatcher and starts conversion only after the import task completes.

`PerformanceProfileService` produces an immutable `PerformanceProfile` at startup from logical processors, available managed memory estimate, local output drive characteristics, and `GpuHardwareCapabilities`. `MainViewModel` maps this profile to a safe automatic worker count. Manual mode stores an explicit worker count separately from automatic mode.

Disc scanning uses a shared safe enumeration policy. DiscRip argument creation accepts verified GPU capabilities and chooses CPU encoding unless the requested hardware encoder has been verified.

## Data and Interface Decisions

- `PerformanceProfile` contains `LogicalProcessorCount`, `AvailableMemoryBytes`, `RecommendedWorkerCount`, `IsGpuEncodingAvailable`, and a short Vietnamese `Reason` string.
- `PerformanceProfileService.Create(string outputDirectory, GpuHardwareCapabilities? gpuCapabilities)` is synchronous, deterministic, and has no side effects.
- `WatchFolderImportCoordinator.EnqueueAsync(string filePath)` returns a task that completes only after import and optional conversion start finish.
- `WatchFolderService` stores a bounded cache keyed by path, last-write UTC ticks, and byte length. Cache entries expire after 30 minutes and the cache is capped at 4,096 entries.
- `BuildRipFfmpegArguments` receives an optional verified `GpuHardwareCapabilities`; a missing or unverified capability always yields the software encoder.

## Global Constraints

- Target framework: `net10.0-windows`; UI: WPF.
- Keep existing packages only: CommunityToolkit.Mvvm, TagLibSharp, WPF-UI, MSTest.
- Keep FFmpeg invocations shell-free through `ProcessStartInfo.ArgumentList`.
- All blocking filesystem or FFmpeg work stays off the WPF UI thread.
- Cancellation must kill child FFmpeg processes when applicable.
- Existing 21 tests remain green; add regression tests before changing behavior.
- This workspace currently has no Git repository metadata. Do not add commit steps until Git is initialized.

## Acceptance Criteria

1. A burst of ten watch events never overlaps import or conversion starts; the same path with a newer size or timestamp is accepted again.
2. Automatic mode chooses 1 to 4 workers and never exceeds the safe profile recommendation; manual mode preserves the selected 1 to 32 worker count.
3. DiscRip uses NVENC, AMF, or QSV only when the supplied capability declares that exact encoder available; otherwise it uses the corresponding software codec.
4. Inaccessible files during fallback disc scans are skipped rather than failing the whole scan.
5. FFmpeg availability probing does not block the UI thread.
6. `dotnet test .\\Tests\\VTMediaConvert.Tests.csproj --no-restore` passes with no skipped tests and `dotnet build .\\VTMediaConvert.csproj --no-restore` has zero warnings/errors.
