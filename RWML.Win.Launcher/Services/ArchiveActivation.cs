using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;

namespace Rwml.Win.Launcher.Services;

// The activation event brings the first window forward but cannot carry Explorer's paths.
internal static class ArchiveActivation
{
    private static readonly string PipeName = "RWML.Win.Archives.v1." + Process.GetCurrentProcess().SessionId;
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    internal static async Task SendAsync(string[] paths)
    {
        using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, Options);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        await client.ConnectAsync(timeout.Token);
        var bytes = Encoding.UTF8.GetBytes(string.Join('\0', paths));
        await client.WriteAsync(BitConverter.GetBytes(bytes.Length), timeout.Token);
        await client.WriteAsync(bytes, timeout.Token);
        await client.ReadExactlyAsync(new byte[1], timeout.Token);
    }

    internal static async Task ListenAsync(Action<string[]> receive, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, Options);
            await pipe.WaitForConnectionAsync(stop);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var header = new byte[4];
                await pipe.ReadExactlyAsync(header, timeout.Token);
                var length = BitConverter.ToInt32(header);
                if (length is <= 0 or > 131072) continue;
                var bytes = new byte[length];
                await pipe.ReadExactlyAsync(bytes, timeout.Token);
                var paths = Encoding.UTF8.GetString(bytes).Split('\0');
                if (!paths.All(LauncherSession.IsImportArchive)) continue;
                receive(paths);
                await pipe.WriteAsync(new byte[] { 1 }, timeout.Token);
            }
            catch (IOException) { /* Sender exited. */ }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
        }
    }
}
