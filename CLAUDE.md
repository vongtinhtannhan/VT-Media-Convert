# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project

VT Media Convert: a Windows-only WPF desktop app (.NET 10, `net10.0-windows`, WPF-UI dark theme, CommunityToolkit.Mvvm) for converting audio/video/images with FFmpeg, ripping audio CDs and CD images, editing audio (trim, waveform, ReplayGain), AI image upscaling and MIDI transcription. UI strings, docs and analysis reports are in Vietnamese; keep new user-facing text in Vietnamese.

## Commands

```powershell
dotnet build .\VTMediaConvert.csproj
dotnet run --project .\VTMediaConvert.csproj
dotnet test .\Tests\VTMediaConvert.Tests.csproj                 # MSTest 4
dotnet test .\Tests\VTMediaConvert.Tests.csproj --filter "FullyQualifiedName~QueuePersistenceTests"   # one class
dotnet test .\Tests\VTMediaConvert.Tests.csproj --filter "Name=SomeTestMethod"                        # one test
.\installer\build_installer.ps1                                  # self-contained win-x64 publish -> publish\portable, then Inno Setup installer
.\Run-App.bat                                                    # launches publish\portable\VTMediaConvert.exe (needs the publish step first)
```

There is no linter. `docs\RELEASE_CHECKLIST.md` lists the release steps (restore, test, publish, manual checks, rollback criteria).

The main csproj excludes `Tests\**` from compilation; the test project references it and sees internals via `InternalsVisibleTo`. Test fixtures live in `Tests\Fixtures` and are copied to the output.

## Architecture

**Single-window MVVM with one very large ViewModel.** `MainWindow.xaml(.cs)` binds to `ViewModels/MainViewModel`, which is split into partial classes by feature: `.cs` (core, ~3.5k lines: queue, presets, conversion orchestration, settings), `.AI`, `.AudioCd`, `.AudioEditor`, `.Images`, `.CommandLine`, `.WatchFolder`, `.Notifications`. New feature logic goes in a new partial or, better, a service under `Services/`; services are mostly plain classes constructed by the ViewModel, with interfaces (`IAudioConverterService`, `IAudioMetadataService`, `IDiscRipService`) only where tests need a seam. `VideoToolsViewModel` is separate and reaches the app only through `IVideoToolsHost`; follow it when extracting another feature.

**FFmpeg is the engine.** `FfmpegLocator` is the single place that resolves `ffmpeg`/`ffprobe` (bundled `tools\ffmpeg.exe` first, then PATH, winget, chocolatey); do not add other path lookups. `FfmpegAudioConverterService` (largest service) builds arguments and parses progress; `FfprobeService` reads media info; `FfmpegProcessPauseCoordinator` pauses and resumes running processes; `GpuHardwareAccelerationService` only enables GPU encoders (e.g. NVENC) after a successful capability probe; `PerformanceProfile` / `ConversionEstimateService` tune parallelism and ETA. `ffmpeg.exe` is a checked-in binary copied to output by the csproj.

**Disc and image pipeline.** `DiscRipService` (audio CD, with MusicBrainz, Cover Art Archive and AccurateRip lookups, read offset, verify) and `DiscImageAudioService` + `CueSheetParser` + `NrgImageParser` (CD images; extracts temporary WAV tracks that `App.OnStartup` cleans up from crashed sessions). `ImageConversionService` and `AiImageService` (`Controls/AiUpscalePanel`) handle the Images tab.

**Persistence is under `%APPDATA%\VTMediaConvert`.** `UserSettingsStore` (settings.json, user_presets.json; best-effort, never throws; `UserSettingsData` is the DTO) and `ConversionQueueStore` (conversion-queue.json, schema-versioned, restores a resumable queue). `AppLogService` writes `app.log`; `DiagnosticsExportService` bundles it.

**Process model.** `App.xaml.cs` enforces one interactive instance with a named mutex. Later launches (Explorer "Open with", drag onto exe, `VTMediaConvert.exe [--start] [paths]`) forward their args through `SingleInstanceChannel` to the running window, where `CommandLineOptions` parsing feeds the queue. `TrayIconService` + `WatchFolderService` / `WatchFolderImportCoordinator` implement background watch-folder import (must cope with files still being copied, same-name replacement and bursts).

**Auto-update** (`AppUpdateService`) only accepts a `release-manifest.json` with a valid detached RSA-PSS/SHA-256 signature, verified against `TrustedPublisherPublicKeyPem`. The official endpoint and public key are not configured yet; never weaken signature checks. The signing private key comes from `VTMC_UPDATE_SIGNING_KEY` and must never enter the repo.

## Conventions

- Nullable reference types and implicit usings are on; `Helpers/`, `Models/` hold converters, formatters and DTOs.
- The version lives in `VTMediaConvert.csproj` (`Version`, `AssemblyVersion`, `FileVersion`, `InformationalVersion` must be bumped together) and `VTMediaConvert.iss` for the installer.
- Many tests are regression tests named after audit reports (`AuditFixRegressionTests`, `NovemberAuditRegressionTests`, ...). The reports in `docs\archive\` (`ANALYSIS_REPORT_*.md`, `BAO_CAO_*.md`, `KET_QUA_SUA_LOI_*.md`) and `docs\PHAN_TICH_*.md` / `KET_QUA_SUA_LOI_*.md` record known issues and fixes; check them before re-fixing something.
- `docs\HUONG_DAN_GIOI_THIEU_VT_MEDIA_CONVERT.html` (the user guide) and `docs\THIRD_PARTY_NOTICES.md` ship with the app via the csproj.
