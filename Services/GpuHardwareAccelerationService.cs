using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace VTMediaConvert.Services;

public enum GpuBrand
{
    None,
    Nvidia,
    Amd,
    Intel
}

public class GpuHardwareCapabilities
{
    public bool HasHardwareEncoder { get; set; }
    public GpuBrand Brand { get; set; } = GpuBrand.None;
    public string GpuDisplayName { get; set; } = "CPU thuần";
    public string H264Encoder { get; set; } = "libx264";
    public string HevcEncoder { get; set; } = "libx265";
    public string Av1Encoder { get; set; } = "libsvtav1";
    public string Vp9Encoder { get; set; } = "libvpx-vp9";
    public List<string> AvailableEncoders { get; set; } = new();

    public string BadgeDescription => Brand switch
    {
        GpuBrand.Nvidia => $"🟢 NVIDIA NVENC ({H264Encoder})",
        GpuBrand.Amd => $"🔴 AMD AMF ({H264Encoder})",
        GpuBrand.Intel => $"🔵 Intel QSV ({H264Encoder})",
        _ => "⚡ CPU Software Encoding (x264/x265)"
    };
}

public class GpuHardwareAccelerationService
{
    private static GpuHardwareCapabilities? _cachedCapabilities;
    private static readonly object _lock = new();

    public async Task<GpuHardwareCapabilities> DetectCapabilitiesAsync(string? ffmpegPath = null)
    {
        lock (_lock)
        {
            if (_cachedCapabilities != null) return _cachedCapabilities;
        }

        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            ffmpegPath = FfmpegLocator.ResolveFfmpegPath();
        }

        string resolved = ffmpegPath;
        return await Task.Run(() =>
        {
            var caps = new GpuHardwareCapabilities();
            if (!FfmpegLocator.IsExecutableAvailable(resolved))
            {
                // Do not cache: FFmpeg may be installed later in this session.
                return caps;
            }
            bool isPathFallback = !File.Exists(resolved);

            // 1. Kiểm tra nhanh qua danh sách encoders hỗ trợ trong FFmpeg
            var availableEncoders = QueryFfmpegEncoders(resolved);
            caps.AvailableEncoders = availableEncoders;

            // 2. Thử nghiệm mã hóa 1 frame thực tế để kiểm tra driver phần cứng
            // Thứ tự ưu tiên: NVIDIA NVENC -> AMD AMF -> Intel QSV
            // A probe that only timed out (cold driver start, busy machine) says nothing about the GPU:
            // such a result must not be cached for the whole session.
            bool probeTimedOut = false;
            bool Probe(string encoder)
            {
                if (!availableEncoders.Contains(encoder)) return false;
                var outcome = TestEncoder(resolved, encoder);
                if (outcome == EncoderProbeOutcome.TimedOut) probeTimedOut = true;
                return outcome == EncoderProbeOutcome.Works;
            }

            bool hasNvidia = Probe("h264_nvenc");
            bool hasAmd = Probe("h264_amf");
            bool hasIntel = Probe("h264_qsv");

            if (hasNvidia)
            {
                caps.HasHardwareEncoder = true;
                caps.Brand = GpuBrand.Nvidia;
                caps.GpuDisplayName = "NVIDIA GeForce / RTX";
                caps.H264Encoder = "h264_nvenc";
                caps.HevcEncoder = Probe("hevc_nvenc") ? "hevc_nvenc" : "libx265";
                caps.Av1Encoder = Probe("av1_nvenc") ? "av1_nvenc" : "libsvtav1";
            }
            else if (hasAmd)
            {
                caps.HasHardwareEncoder = true;
                caps.Brand = GpuBrand.Amd;
                caps.GpuDisplayName = "AMD Radeon GPU";
                caps.H264Encoder = "h264_amf";
                caps.HevcEncoder = Probe("hevc_amf") ? "hevc_amf" : "libx265";
                caps.Av1Encoder = Probe("av1_amf") ? "av1_amf" : "libsvtav1";
            }
            else if (hasIntel)
            {
                caps.HasHardwareEncoder = true;
                caps.Brand = GpuBrand.Intel;
                caps.GpuDisplayName = "Intel QuickSync / Arc";
                caps.H264Encoder = "h264_qsv";
                caps.HevcEncoder = Probe("hevc_qsv") ? "hevc_qsv" : "libx265";
                caps.Av1Encoder = Probe("av1_qsv") ? "av1_qsv" : "libsvtav1";
                caps.Vp9Encoder = availableEncoders.Contains("vp9_qsv") ? "vp9_qsv" : "libvpx-vp9";
            }

            // An empty encoder list usually means the query timed out; retry next time.
            if (availableEncoders.Count > 0 && !probeTimedOut)
            {
                lock (_lock)
                {
                    _cachedCapabilities = caps;
                }
            }

            return caps;
        });
    }

    private static List<string> QueryFfmpegEncoders(string ffmpegPath)
    {
        var list = new List<string>();
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.StartInfo.ArgumentList.Add("-hide_banner");
            proc.StartInfo.ArgumentList.Add("-encoders");
            proc.Start();
            Task<string> outputTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(8000))
            {
                proc.Kill(entireProcessTree: true);
                return list;
            }
            string output = outputTask.GetAwaiter().GetResult();

            var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var match = Regex.Match(line, @"^\s*V[\.\w]*\s+([a-zA-Z0-9_\-]+)");
                if (match.Success)
                {
                    list.Add(match.Groups[1].Value.ToLowerInvariant());
                }
            }
        }
        catch { }
        return list;
    }

    private enum EncoderProbeOutcome { Works, Fails, TimedOut }

    // First use of a GPU driver can take seconds on a busy machine; 2.5 s produced false "no GPU" results.
    private const int EncoderProbeTimeoutMilliseconds = 8000;

    private static EncoderProbeOutcome TestEncoder(string ffmpegPath, string encoder)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    // Dùng kích thước 256x256 để tương thích mọi GPU vendor (AMF/NVENC/QSV)
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.StartInfo.ArgumentList.Add("-hide_banner");
            proc.StartInfo.ArgumentList.Add("-f");
            proc.StartInfo.ArgumentList.Add("lavfi");
            proc.StartInfo.ArgumentList.Add("-i");
            proc.StartInfo.ArgumentList.Add("color=s=256x256:d=0.1");
            proc.StartInfo.ArgumentList.Add("-frames:v");
            proc.StartInfo.ArgumentList.Add("1");
            proc.StartInfo.ArgumentList.Add("-c:v");
            proc.StartInfo.ArgumentList.Add(encoder);
            proc.StartInfo.ArgumentList.Add("-f");
            proc.StartInfo.ArgumentList.Add("null");
            proc.StartInfo.ArgumentList.Add("-");
            proc.Start();
            if (!proc.WaitForExit(EncoderProbeTimeoutMilliseconds))
            {
                proc.Kill(entireProcessTree: true);
                return EncoderProbeOutcome.TimedOut;
            }
            return proc.ExitCode == 0 ? EncoderProbeOutcome.Works : EncoderProbeOutcome.Fails;
        }
        catch
        {
            return EncoderProbeOutcome.Fails;
        }
    }
}
