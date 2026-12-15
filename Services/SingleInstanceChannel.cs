using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace VTMediaConvert.Services;

/// <summary>
/// Named pipe that lets a second launch (Explorer "open with", context menu, drag onto the
/// exe) hand its command line to the instance that is already running. Restricted to the
/// current user and Windows session.
/// </summary>
public sealed class SingleInstanceChannel : IDisposable
{
    private const int MaxPayloadBytes = 1024 * 1024;
    private readonly CancellationTokenSource _cts = new();

    public static string PipeName => $"VTMediaConvert.Ipc.{Process.GetCurrentProcess().SessionId}";

    /// <summary>Raised on a thread-pool thread with the arguments received from another launch.</summary>
    public event Action<CommandLineOptions>? CommandReceived;

    public void StartListening() => _ = Task.Run(ListenLoopAsync);

    private async Task ListenLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token);
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                int read;
                while ((read = await server.ReadAsync(chunk, _cts.Token)) > 0 && buffer.Length < MaxPayloadBytes)
                    buffer.Write(chunk, 0, read);
                var options = CommandLineOptions.Deserialize(Encoding.UTF8.GetString(buffer.ToArray()));
                CommandReceived?.Invoke(options);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogService.Write("Ipc", "Lỗi kênh nhận lệnh từ lần mở thứ hai.", ex);
                await Task.Delay(500);
            }
        }
    }

    /// <summary>Sends the command line to the running instance. Returns false when none answered.</summary>
    public static bool TrySend(IEnumerable<string> args, string workingDirectory, TimeSpan timeout)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect((int)timeout.TotalMilliseconds);
            byte[] payload = Encoding.UTF8.GetBytes(CommandLineOptions.Serialize(args, workingDirectory));
            client.Write(payload, 0, payload.Length);
            client.Flush();
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            AppLogService.Write("Ipc", "Không gửi được lệnh tới cửa sổ đang mở.", ex);
            return false;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
