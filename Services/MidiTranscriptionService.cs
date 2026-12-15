using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace VTMediaConvert.Services;

/// <summary>
/// Transcribes a monophonic melody from an audio/video source to a Standard MIDI File.
/// This is pitch-to-note transcription, not a polyphonic source separator.
/// </summary>
public sealed class MidiTranscriptionService
{
    private const int SampleRate = 22050;
    private const int WindowSize = 2048;
    private const int HopSize = 441;

    public async Task<MidiTranscriptionResult> ConvertAsync(
        string inputPath,
        string outputPath,
        IProgress<MidiTranscriptionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (!File.Exists(inputPath)) throw new FileNotFoundException("Không tìm thấy tệp nguồn.", inputPath);

        var startInfo = CreateFfmpegStartInfo(inputPath);
        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("Không thể khởi chạy FFmpeg.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException($"Không thể khởi chạy FFmpeg để đọc âm thanh: {ex.Message}", ex);
        }

        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var pitchFrames = new List<PitchFrame>(4096);
        try
        {
            await ReadPcmAndDetectPitchAsync(process.StandardOutput.BaseStream, pitchFrames, progress, cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var errorText = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(errorText)
                    ? $"FFmpeg không giải mã được tệp (mã {process.ExitCode})."
                    : $"FFmpeg không giải mã được tệp: {errorText.Trim()}");

            var notes = BuildNotes(pitchFrames, SampleRate, HopSize);
            if (notes.Count == 0)
                throw new InvalidOperationException("Không nhận diện được giai điệu có cao độ ổn định. Tệp có thể không có luồng âm thanh, chỉ có tiếng nói/tiếng ồn, hoặc chứa hợp âm nhiều nốt.");

            var midiBytes = BuildStandardMidiFile(notes);
            var fullOutputPath = Path.GetFullPath(outputPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
            await File.WriteAllBytesAsync(fullOutputPath, midiBytes, cancellationToken).ConfigureAwait(false);
            if (new FileInfo(fullOutputPath).Length == 0)
                throw new IOException("Tệp MIDI đầu ra rỗng.");

            return new MidiTranscriptionResult(notes.Count, pitchFrames.Count * (double)HopSize / SampleRate, fullOutputPath);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
    }

    internal static ProcessStartInfo CreateFfmpegStartInfo(string inputPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = FfmpegLocator.ResolveFfmpegPath(),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = null
        };
        foreach (var argument in new[] { "-nostdin", "-v", "error", "-i", inputPath, "-map", "0:a:0", "-vn", "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture), "-f", "f32le", "-acodec", "pcm_f32le", "pipe:1" })
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    private static async Task ReadPcmAndDetectPitchAsync(Stream stream, List<PitchFrame> frames,
        IProgress<MidiTranscriptionProgress>? progress, CancellationToken cancellationToken)
    {
        byte[] bytes = new byte[64 * 1024 + sizeof(float)];
        float[] ring = new float[WindowSize];
        float[] orderedWindow = new float[WindowSize];
        int writeIndex = 0, samplesInWindow = 0, sinceLastFrame = 0;
        int carryBytes = 0;
        long sampleCount = 0;
        while (true)
        {
            int read = await stream.ReadAsync(bytes.AsMemory(carryBytes, bytes.Length - carryBytes), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                if (carryBytes != 0) throw new InvalidDataException("FFmpeg trả về luồng PCM không hoàn chỉnh.");
                break;
            }
            int total = carryBytes + read;
            int usable = total & ~3;
            for (int offset = 0; offset < usable; offset += 4)
            {
                int bits = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, 4));
                float sample = BitConverter.Int32BitsToSingle(bits);
                if (!float.IsFinite(sample)) sample = 0;
                ring[writeIndex] = sample;
                writeIndex = (writeIndex + 1) % WindowSize;
                samplesInWindow = Math.Min(samplesInWindow + 1, WindowSize);
                sampleCount++;
                sinceLastFrame++;
                if (samplesInWindow == WindowSize && sinceLastFrame >= HopSize)
                {
                    sinceLastFrame = 0;
                    for (int i = 0; i < WindowSize; i++) orderedWindow[i] = ring[(writeIndex + i) % WindowSize];
                    int note = DetectPitchMidiNote(orderedWindow, SampleRate);
                    frames.Add(new PitchFrame(sampleCount - WindowSize / 2, note));
                }
            }
            carryBytes = total - usable;
            if (carryBytes > 0) Buffer.BlockCopy(bytes, usable, bytes, 0, carryBytes);
            progress?.Report(new MidiTranscriptionProgress(sampleCount / (double)SampleRate));
        }
    }

    public static int DetectPitchMidiNote(ReadOnlySpan<float> samples, int sampleRate)
    {
        if (samples.Length < 512 || sampleRate <= 0) return -1;
        double mean = 0;
        for (int i = 0; i < samples.Length; i++) mean += samples[i];
        mean /= samples.Length;
        double rms = 0;
        for (int i = 0; i < samples.Length; i++) { double centered = samples[i] - mean; rms += centered * centered; }
        rms = Math.Sqrt(rms / samples.Length);
        if (rms < 0.008) return -1;

        // Analyze every other source sample: pitch precision is retained for the supported
        // melody range, while halving the quadratic YIN work for each 20 ms frame.
        int analysisRate = sampleRate / 2;
        int analysisLength = samples.Length / 2;
        int minLag = Math.Max(2, analysisRate / 1000);
        int maxLag = Math.Min(analysisLength / 2, analysisRate / 65);
        if (maxLag <= minLag) return -1;
        Span<double> difference = stackalloc double[maxLag + 1];
        double cumulative = 0;
        for (int lag = 1; lag <= maxLag; lag++)
        {
            double sum = 0;
            int limit = analysisLength - lag;
            for (int i = 0; i < limit; i++)
            {
                double delta = samples[i * 2] - samples[(i + lag) * 2];
                sum += delta * delta;
            }
            difference[lag] = sum;
            cumulative += sum;
            difference[lag] = cumulative == 0 ? 1 : sum * lag / cumulative;
        }

        int bestLag = -1;
        for (int lag = minLag; lag < maxLag; lag++)
        {
            if (difference[lag] < 0.22)
            {
                while (lag + 1 <= maxLag && difference[lag + 1] < difference[lag]) lag++;
                bestLag = lag;
                break;
            }
        }
        if (bestLag < 0) return -1;
        double left = difference[Math.Max(minLag, bestLag - 1)];
        double center = difference[bestLag];
        double right = difference[Math.Min(maxLag, bestLag + 1)];
        double denominator = left - 2 * center + right;
        double refinedLag = denominator == 0 ? bestLag : bestLag + 0.5 * (left - right) / denominator;
        double frequency = analysisRate / refinedLag;
        if (!double.IsFinite(frequency) || frequency < 65 || frequency > 1000) return -1;
        return Math.Clamp((int)Math.Round(69 + 12 * Math.Log2(frequency / 440.0)), 36, 88);
    }

    public static List<MidiNote> BuildNotes(IReadOnlyList<PitchFrame> frames, int sampleRate, int hopSize)
    {
        var notes = new List<MidiNote>();
        if (frames.Count < 3) return notes;
        int[] smoothed = new int[frames.Count];
        int[] neighborhoodBuffer = new int[3];
        for (int i = 0; i < frames.Count; i++)
        {
            Span<int> neighborhood = neighborhoodBuffer;
            int n = 0;
            for (int j = Math.Max(0, i - 1); j <= Math.Min(frames.Count - 1, i + 1); j++)
                if (frames[j].MidiNote >= 0) neighborhood[n++] = frames[j].MidiNote;
            if (n == 0) smoothed[i] = -1;
            else { neighborhood[..n].Sort(); smoothed[i] = neighborhood[n / 2]; }
        }
        // Bridge brief unvoiced gaps (up to 40 ms) when the surrounding pitch agrees.
        for (int i = 1; i < smoothed.Length - 2; i++)
            if (smoothed[i] < 0 && smoothed[i + 1] < 0 && smoothed[i - 1] >= 0 && smoothed[i - 1] == smoothed[i + 2])
                smoothed[i] = smoothed[i + 1] = smoothed[i - 1];

        int start = -1, activeNote = -1;
        for (int i = 0; i <= smoothed.Length; i++)
        {
            int value = i == smoothed.Length ? -1 : smoothed[i];
            if (value == activeNote) continue;
            if (activeNote >= 0 && start >= 0)
            {
                long startSample = frames[start].SamplePosition;
                long endSample = i == smoothed.Length ? frames[^1].SamplePosition + hopSize : frames[i].SamplePosition;
                double duration = (endSample - startSample) / (double)sampleRate;
                if (duration >= 0.08) notes.Add(new MidiNote(activeNote, startSample / (double)sampleRate, duration));
            }
            activeNote = value;
            start = value >= 0 ? i : -1;
        }
        return notes;
    }

    public static byte[] BuildStandardMidiFile(IReadOnlyList<MidiNote> notes)
    {
        const int ticksPerQuarter = 480;
        const int tempoMicros = 500000;
        var events = new List<(long Tick, bool IsNoteOn, int Note)>();
        foreach (var note in notes)
        {
            long on = Math.Max(0, (long)Math.Round(note.StartSeconds * ticksPerQuarter * 1_000_000.0 / tempoMicros));
            long off = Math.Max(on + 1, (long)Math.Round((note.StartSeconds + note.DurationSeconds) * ticksPerQuarter * 1_000_000.0 / tempoMicros));
            events.Add((on, true, Math.Clamp(note.NoteNumber, 0, 127)));
            events.Add((off, false, Math.Clamp(note.NoteNumber, 0, 127)));
        }
        events.Sort((a, b) => { int time = a.Tick.CompareTo(b.Tick); return time != 0 ? time : a.IsNoteOn.CompareTo(b.IsNoteOn); });

        using var track = new MemoryStream();
        track.Write(new byte[] { 0x00, 0xFF, 0x51, 0x03, 0x07, 0xA1, 0x20 }); // 120 BPM
        long previousTick = 0;
        foreach (var midiEvent in events)
        {
            WriteVariableLength(track, midiEvent.Tick - previousTick);
            track.WriteByte(midiEvent.IsNoteOn ? (byte)0x90 : (byte)0x80);
            track.WriteByte((byte)midiEvent.Note);
            track.WriteByte(midiEvent.IsNoteOn ? (byte)90 : (byte)0);
            previousTick = midiEvent.Tick;
        }
        track.Write(new byte[] { 0x00, 0xFF, 0x2F, 0x00 });

        using var midi = new MemoryStream();
        midi.Write(Encoding.ASCII.GetBytes("MThd")); WriteInt32BigEndian(midi, 6);
        WriteInt16BigEndian(midi, 0); WriteInt16BigEndian(midi, 1); WriteInt16BigEndian(midi, ticksPerQuarter);
        midi.Write(Encoding.ASCII.GetBytes("MTrk")); WriteInt32BigEndian(midi, checked((int)track.Length));
        track.Position = 0; track.CopyTo(midi);
        return midi.ToArray();
    }

    private static void WriteVariableLength(Stream stream, long value)
    {
        value = Math.Max(0, value);
        Span<byte> buffer = stackalloc byte[5]; int index = 4;
        buffer[index] = (byte)(value & 0x7F);
        while ((value >>= 7) > 0) buffer[--index] = (byte)((value & 0x7F) | 0x80);
        stream.Write(buffer[index..]);
    }

    private static void WriteInt16BigEndian(Stream stream, int value)
    { Span<byte> bytes = stackalloc byte[2]; BinaryPrimitives.WriteInt16BigEndian(bytes, (short)value); stream.Write(bytes); }

    private static void WriteInt32BigEndian(Stream stream, int value)
    { Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteInt32BigEndian(bytes, value); stream.Write(bytes); }

    public readonly record struct PitchFrame(long SamplePosition, int MidiNote);
    public readonly record struct MidiNote(int NoteNumber, double StartSeconds, double DurationSeconds);
}

public sealed record MidiTranscriptionProgress(double ElapsedSeconds);
public sealed record MidiTranscriptionResult(int NoteCount, double AnalyzedDurationSeconds, string OutputPath);
