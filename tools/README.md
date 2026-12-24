# tools/

`ffmpeg.exe` and `ffprobe.exe` go here. They are **not** stored in the repository.

- Download a Windows build from <https://www.gyan.dev/ffmpeg/builds/> (the "full" build is what releases use) or install it with `winget install Gyan.FFmpeg`, then copy `ffmpeg.exe` and `ffprobe.exe` (same build) into this folder.
- `ffprobe.exe` is used by builds and tests only. It is not published: the installed app downloads it on demand (`Services/FfprobeInstaller.cs`, pinned URL and SHA-256).
- Without it the app still runs: it falls back to FFmpeg on `PATH`, then winget/Chocolatey locations. Release installers (`installer\build_installer.ps1`) need the file here so it is bundled.
- FFmpeg builds are GPL: if you redistribute an installer that contains one, follow its license (see `docs\THIRD_PARTY_NOTICES.md`).
