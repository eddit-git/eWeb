using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using eWeb.Core;

namespace eWeb.App;

/// <summary>
/// Lets only one eWeb use a data folder at a time. Another start passes its address to the running one and ends.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const int MaxMessageLength = 32 * 1024;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex, string pipeName)
    {
        _mutex = mutex;
        _pipeName = pipeName;
    }

    /// <returns>The claim on the data folder, or null if another eWeb holds it.</returns>
    public static SingleInstance? TryClaim(AppPaths paths)
    {
        var name = GetName(paths);
        var mutex = new Mutex(initiallyOwned: true, @"Local\" + name, out var isFirst);
        if (isFirst) return new SingleInstance(mutex, name);
        mutex.Dispose();
        return null;
    }

    public static void Forward(AppPaths paths, string? address)
    {
        using var pipe = new NamedPipeClientStream(".", GetName(paths), PipeDirection.Out, PipeOptions.CurrentUserOnly);
        pipe.Connect(ConnectTimeout);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false));
        writer.Write(address ?? "");
    }

    /// <param name="received">Called on a background thread with the raw text. It comes from outside and must be validated.</param>
    public async Task ListenAsync(Action<string> received)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                // Only this Windows user can connect.
                await using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(ConnectTimeout);
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                var buffer = new char[MaxMessageLength];
                var length = await reader.ReadBlockAsync(buffer, timeout.Token);
                received(new string(buffer, 0, length));
            }
            catch (OperationCanceledException) { } // Closing, or a client that connected and said nothing.
            catch (IOException) { } // The client went away. The next one gets a new pipe.
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _mutex.Dispose();
    }

    private static string GetName(AppPaths paths) =>
        "eWeb-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(paths.Root.ToUpperInvariant())))[..24];
}
