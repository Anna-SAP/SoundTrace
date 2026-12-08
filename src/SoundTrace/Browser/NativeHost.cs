using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;

namespace SoundTrace.Browser;

/// <summary>Relays a single browser profile's native-messaging port to the signed-in user's tray.</summary>
public static class NativeHost
{
    private const string ChromiumOrigin = "chrome-extension://deijcjkkdeembbbcifbngpeapglmchdc";
    private const string FirefoxExtension = "soundtrace@local.invalid";

    internal static string PipeName
    {
        get
        {
            using var process = Process.GetCurrentProcess();
            return $"SoundTrace.Browser.v1.{process.SessionId}";
        }
    }

    // Chromium passes the calling origin. Firefox passes the manifest path and add-on ID.
    public static bool IsInvocation(string[] args) => Array.Exists(args, arg =>
        string.Equals(arg, ChromiumOrigin, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(arg, ChromiumOrigin + "/", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(arg, FirefoxExtension, StringComparison.Ordinal));

    public static async Task<int> RunAsync()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(1800).ConfigureAwait(false);
            if (!BrowserIdentity.IsTrayServer(pipe))
                return 1;

            // Native messaging owns stdout. A browser can close stdin, or the tray can exit,
            // independently. End this short-lived host as soon as either end disappears.
            Stream input = Console.OpenStandardInput();
            Stream output = Console.OpenStandardOutput();
            Task fromBrowser = Task.Run(() => CopyFramesAsync(input, pipe));
            Task toBrowser = Task.Run(() => CopyFramesAsync(pipe, output));
            await (await Task.WhenAny(fromBrowser, toBrowser).ConfigureAwait(false)).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException
            or OperationCanceledException or ObjectDisposedException or InvalidDataException)
        {
            return 1;
        }
    }

    private static async Task CopyFramesAsync(Stream from, Stream to)
    {
        while (await NativeFrame.ReadAsync(from, CancellationToken.None).ConfigureAwait(false) is { } payload)
            await NativeFrame.WriteAsync(to, payload, CancellationToken.None).ConfigureAwait(false);
    }
}

internal static class NativeFrame
{
    private const int MaxPayload = 1024 * 1024;

    public static async Task<byte[]?> ReadAsync(Stream stream, CancellationToken cancellation)
    {
        byte[] prefix = new byte[sizeof(int)];
        int read = await stream.ReadAsync(prefix, cancellation).ConfigureAwait(false);
        if (read == 0)
            return null;
        await stream.ReadExactlyAsync(prefix.AsMemory(read), cancellation).ConfigureAwait(false);

        int length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (length <= 0 || length > MaxPayload)
            throw new InvalidDataException("Invalid native-messaging frame length.");
        byte[] payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellation).ConfigureAwait(false);
        return payload;
    }

    public static async Task WriteAsync(Stream stream, byte[] payload, CancellationToken cancellation)
    {
        if (payload.Length == 0 || payload.Length > MaxPayload)
            throw new InvalidDataException("Invalid native-messaging frame length.");
        byte[] prefix = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, payload.Length);
        await stream.WriteAsync(prefix, cancellation).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellation).ConfigureAwait(false);
        await stream.FlushAsync(cancellation).ConfigureAwait(false);
    }
}
