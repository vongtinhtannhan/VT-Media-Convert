# Third-party notices

## LibVLC / LibVLCSharp

The Windows preview player uses LibVLCSharp.WPF 3.9.7.1 and VideoLAN.LibVLC.Windows 3.0.23.1.
These components are distributed under LGPL-2.1-or-later. The upstream project and license are available at:

- https://code.videolan.org/videolan/LibVLCSharp
- https://code.videolan.org/videolan/libvlc-nuget
- https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html

The bundled VLC native runtime is included with installer/portable packages so preview does not rely on a separately installed codec pack.

## Real-ESRGAN / Real-ESRGAN-ncnn-vulkan

The AI tab downloads the upstream Real-ESRGAN v0.2.5.0 portable Windows release on demand. The package includes the NCNN/Vulkan executable, models, and the Microsoft Visual C++ OpenMP runtime. Real-ESRGAN and the upstream NCNN/Vulkan implementation use the BSD 3-Clause license. NCNN uses the BSD 3-Clause license.

- [Windows release and model package](https://github.com/xinntao/Real-ESRGAN/releases/tag/v0.2.5.0)
- [Real-ESRGAN license](https://github.com/xinntao/Real-ESRGAN/blob/v0.2.5.0/LICENSE)
- [Real-ESRGAN-ncnn-vulkan license](https://github.com/xinntao/Real-ESRGAN-ncnn-vulkan/blob/master/LICENSE)
- [NCNN license](https://github.com/Tencent/ncnn/blob/master/LICENSE.txt)

## ffprobe (tải khi cần)

Bộ cài không kèm `ffprobe.exe`. Khi người dùng đồng ý, ứng dụng tải bản FFmpeg 9.0.1 "essentials" của gyan.dev từ <https://github.com/GyanD/codexffmpeg/releases/tag/9.0.1>, kiểm tra SHA-256 rồi chỉ giữ `ffprobe.exe`. Bản dựng này theo giấy phép GPL v3; mã nguồn: <https://ffmpeg.org/download.html>.
