using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;

namespace DriftTorrent;

// Only the current Windows user and interactive session can send open requests.
internal static class LaunchChannel
{
    internal static readonly string Name = $"Drift.Torrent.{WindowsIdentity.GetCurrent().User!.Value}.{Process.GetCurrentProcess().SessionId}";
    const int MaxBytes = 256 * 1024;

    public static void Forward(string? source, string? channel = null)
    {
        var data = Encoding.UTF8.GetBytes(source ?? "");
        if (data.Length > MaxBytes) throw new ArgumentException("Слишком длинный путь или ссылка.");
        using var pipe = new NamedPipeClientStream(".", channel ?? Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
        pipe.Connect(5000);
        pipe.Write(BitConverter.GetBytes(data.Length));
        pipe.Write(data);
    }

    public static async Task ListenAsync(Action<string> receive, CancellationToken stop, string? channel = null)
    {
        using var pipe = new NamedPipeServerStream(channel ?? Name, PipeDirection.In, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        while (!stop.IsCancellationRequested) {
            try {
                await pipe.WaitForConnectionAsync(stop);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                var header = new byte[sizeof(int)];
                await pipe.ReadExactlyAsync(header, timeout.Token);
                var length = BitConverter.ToInt32(header);
                if (length is < 0 or > MaxBytes) continue;
                var data = new byte[length];
                if (length != 0) await pipe.ReadExactlyAsync(data, timeout.Token);
                if (!stop.IsCancellationRequested) receive(Encoding.UTF8.GetString(data));
            } catch (OperationCanceledException) {
                // Shutdown or a client that did not finish its request.
            } catch (IOException) {
                // A secondary process may exit before writing all bytes.
            } finally {
                if (pipe.IsConnected) pipe.Disconnect();
            }
        }
    }
}
