using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace VTMediaConvert.Services;

public enum PdfPageSize { FitImage, A4 }

/// <summary>
/// Puts pictures into one PDF, a page each. FFmpeg turns every picture into a JPEG, which a PDF
/// can embed as it is, so no PDF library is needed.
/// </summary>
public sealed class ImagePdfService
{
    private const double A4Short = 595.28, A4Long = 841.89;
    private const double PointsPerPixel = 0.75; // 96 pixels per inch
    private const double MaxPageSide = 14400;   // the largest page PDF readers accept

    /// <returns>The file written; a numbered name when <paramref name="outputPath"/> already exists.</returns>
    public async Task<string> CreateAsync(IReadOnlyList<string> images, string outputPath, PdfPageSize pageSize,
        CancellationToken token, IProgress<double>? progress = null)
    {
        if (images.Count == 0) throw new ArgumentException("Chưa có ảnh nào để gộp.", nameof(images));

        string directory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        Directory.CreateDirectory(directory);
        string partial = Path.Combine(directory, $".vtmc-{Guid.NewGuid():N}.pdf.part");
        string jpeg = Path.Combine(Path.GetTempPath(), $"vtmc-pdf-{Guid.NewGuid():N}.jpg");
        try
        {
            await using (var pdf = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
            {
                var offsets = new List<long>();
                // Binary comment after the header marks the file as binary for transfer tools.
                pdf.Write("%PDF-1.4\n%"u8);
                pdf.Write([0xE2, 0xE3, 0xCF, 0xD3, (byte)'\n']);

                int pageCount = images.Count;
                // Objects: 1 catalog, 2 page tree, then page, content and image for every picture.
                BeginObject(1);
                Write("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
                BeginObject(2);
                string kids = string.Join(" ", Enumerable.Range(0, pageCount).Select(i => $"{3 + i * 3} 0 R"));
                Write($"<< /Type /Pages /Count {pageCount} /Kids [{kids}] >>\nendobj\n");

                for (int i = 0; i < pageCount; i++)
                {
                    token.ThrowIfCancellationRequested();
                    await ToJpegAsync(images[i], jpeg, token);
                    byte[] data = await File.ReadAllBytesAsync(jpeg, token);
                    var (width, height) = ReadJpegSize(data);
                    var (pageWidth, pageHeight, drawWidth, drawHeight) = Layout(width, height, pageSize);
                    int page = 3 + i * 3, content = page + 1, image = page + 2;

                    BeginObject(page);
                    Write($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(pageWidth)} {N(pageHeight)}] " +
                          $"/Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>\nendobj\n");

                    string draw = $"q {N(drawWidth)} 0 0 {N(drawHeight)} {N((pageWidth - drawWidth) / 2)} {N((pageHeight - drawHeight) / 2)} cm /Im0 Do Q";
                    BeginObject(content);
                    Write($"<< /Length {draw.Length} >>\nstream\n{draw}\nendstream\nendobj\n");

                    BeginObject(image);
                    Write($"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB " +
                          $"/BitsPerComponent 8 /Filter /DCTDecode /Length {data.Length} >>\nstream\n");
                    pdf.Write(data);
                    Write("\nendstream\nendobj\n");

                    progress?.Report((i + 1) * 100d / pageCount);
                }

                token.ThrowIfCancellationRequested();
                long table = pdf.Position;
                Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
                foreach (long offset in offsets)
                    Write($"{offset:D10} 00000 n \n");
                Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");

                // Objects are written in number order, so the list index is the object number.
                void BeginObject(int number)
                {
                    offsets.Add(pdf.Position);
                    Write($"{number} 0 obj\n");
                }
                void Write(string text) => pdf.Write(Encoding.ASCII.GetBytes(text));
            }

            string final = UniquePath(outputPath);
            File.Move(partial, final);
            return final;
        }
        finally
        {
            TryDelete(partial);
            TryDelete(jpeg);
        }
    }

    private static string N(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static (double PageWidth, double PageHeight, double DrawWidth, double DrawHeight) Layout(
        int width, int height, PdfPageSize pageSize)
    {
        if (pageSize == PdfPageSize.FitImage)
        {
            double shrink = Math.Min(1, MaxPageSide / (Math.Max(width, height) * PointsPerPixel));
            double w = width * PointsPerPixel * shrink, h = height * PointsPerPixel * shrink;
            return (w, h, w, h);
        }

        double pageWidth = width > height ? A4Long : A4Short;
        double pageHeight = width > height ? A4Short : A4Long;
        double fit = Math.Min(pageWidth / width, pageHeight / height);
        return (pageWidth, pageHeight, width * fit, height * fit);
    }

    private static async Task ToJpegAsync(string source, string jpeg, CancellationToken token)
    {
        string? decodedHeic = HeicDecoder.IsHeif(source)
            ? await HeicDecoder.DecodeToTemporaryPngAsync(source, token)
            : null;
        try
        {
            TryDelete(jpeg);
            var start = new ProcessStartInfo(FfmpegLocator.ResolveFfmpegPath())
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
            };
            // JPEG has no transparency: put the picture on white first, or clear areas turn black.
            foreach (string argument in new[]
                     {
                         "-nostdin", "-y", "-v", "error", "-i", decodedHeic ?? source, "-filter_complex",
                         "[0:v]format=rgba,split[a][b];[a]drawbox=color=white:t=fill:replace=1[white];[white][b]overlay=format=auto,format=yuvj420p",
                         "-frames:v", "1", "-update", "1", "-c:v", "mjpeg", "-q:v", "3", jpeg
                     })
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start) ?? throw new InvalidOperationException("Không chạy được FFmpeg.");
            using var kill = token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            });
            Task<string> errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
            await process.WaitForExitAsync(CancellationToken.None);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || !File.Exists(jpeg))
                throw new InvalidOperationException($"Không đọc được ảnh “{Path.GetFileName(source)}”. {(await errors).Trim()}");
        }
        finally
        {
            if (decodedHeic is not null) TryDelete(decodedHeic);
        }
    }

    /// <summary>Reads the picture size from the JPEG start-of-frame marker.</summary>
    private static (int Width, int Height) ReadJpegSize(byte[] data)
    {
        int position = 2;
        while (position + 9 < data.Length && data[position] == 0xFF)
        {
            byte marker = data[position + 1];
            int length = (data[position + 2] << 8) | data[position + 3];
            if (marker is >= 0xC0 and <= 0xC3)
                return ((data[position + 7] << 8) | data[position + 8], (data[position + 5] << 8) | data[position + 6]);
            position += 2 + length;
        }
        throw new InvalidDataException("Không đọc được kích thước ảnh JPEG tạm.");
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string name = Path.GetFileNameWithoutExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(directory, $"{name} ({i}).pdf");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
