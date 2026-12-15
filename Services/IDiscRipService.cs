using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VTMediaConvert.Models;

namespace VTMediaConvert.Services;

public interface IDiscRipService
{
    /// <summary>Detailed reason for the most recent source scan or ISO mount failure, if available.</summary>
    string? LastError => null;

    /// <summary>
    /// Scans an ISO image file or directory containing VIDEO_TS / BDMV to extract titles, audio tracks, and video streams.
    /// </summary>
    Task<DiscRipInfo?> ScanDiscSourceAsync(string sourcePath, IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Mounts an ISO image file using Windows Virtual Disk / PowerShell and returns the assigned drive letter (e.g. "E:\").
    /// </summary>
    Task<string?> MountIsoAsync(string isoPath);

    /// <summary>
    /// Dismounts a previously mounted ISO image.
    /// </summary>
    Task DismountIsoAsync(string isoPath);

    /// <summary>
    /// Generates FFmpeg arguments for ripping a specific disc title based on chosen mode.
    /// </summary>
    List<string> BuildRipFfmpegArguments(DiscRipInfo disc, DiscTitleItem title, ConversionPreset preset, string outputFilePath, DiscRipMode ripMode, bool gpuAvailable = false);

    /// <summary>
    /// Creates an AudioFileItem representing the disc title so it can be processed by the main conversion queue.
    /// </summary>
    AudioFileItem CreateQueueItemFromDiscTitle(DiscRipInfo disc, DiscTitleItem title);
    AudioFileItem CreateQueueItemFromDiscChapter(DiscRipInfo disc, DiscTitleItem title, DiscChapterItem chapter);
}
