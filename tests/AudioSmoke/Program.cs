using System.Diagnostics;
using System.Runtime.InteropServices;
using SoundTrace.Audio;

namespace SoundTrace.AudioSmoke;

internal static class Program
{
    [MTAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--tone") return TonePlayer.Serve(int.Parse(args[1]));
            Console.WriteLine("Testing the default playback device with two quiet tones. Keep its output unmuted.");
            Run();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("FAIL " + e.Message);
            return 1;
        }
    }

    private static void Run()
    {
        using var first = TonePlayer.Start(412);  // Existing session when the monitor starts.
        using var monitor = new AudioMonitor();
        monitor.Sample();
        using var second = TonePlayer.Start(630); // New session after subscribing.
        using var silent = TonePlayer.Start(0);   // Active stream of zero-valued samples.
        IReadOnlyList<AudioSource> both = Expect(monitor, "two audible processes and no silent stream",
            s => s.Any(x => x.ProcessId == first.Id) && s.Any(x => x.ProcessId == second.Id)
                && s.All(x => x.ProcessId != silent.Id));
        var target = both.First(x => x.ProcessId == first.Id);
        if (target.ProcessStartUtcTicks <= 0 || target.IsSystemSound)
            throw new InvalidOperationException("The first source did not return a usable process identity.");

        second.Command("pause");
        Expect(monitor, "paused process disappears and first remains audible",
            s => s.All(x => x.ProcessId != second.Id) && s.Any(x => x.ProcessId == first.Id));
        second.Command("resume");
        Expect(monitor, "resumed process returns", s => s.Any(x => x.ProcessId == second.Id));

        if (!monitor.TryMute(target.Id)) throw new InvalidOperationException("SetMute failed.");
        try
        {
            Expect(monitor, "session mute affects only the selected tone",
                s => s.All(x => x.ProcessId != first.Id && x.ProcessId != silent.Id)
                    && s.Any(x => x.ProcessId == second.Id));
        }
        finally
        {
            // Restore only the session that this test successfully muted.
            if (!monitor.TrySetMute(target.Id, false))
                throw new InvalidOperationException("Could not restore the test session's mute state.");
        }

        second.Dispose();
        Expect(monitor, "terminated process disappears and restored tone remains audible",
            s => s.All(x => x.ProcessId != second.Id) && s.Any(x => x.ProcessId == first.Id));
    }

    private static IReadOnlyList<AudioSource> Expect(AudioMonitor monitor, string description,
        Func<IReadOnlyList<AudioSource>, bool> match)
    {
        long started = Environment.TickCount64;
        IReadOnlyList<AudioSource> sources;
        do
        {
            sources = monitor.Sample();
            if (match(sources))
            {
                Console.WriteLine("PASS " + description);
                return sources;
            }
            Thread.Sleep(80);
        } while (Environment.TickCount64 - started < 6500);

        var observed = string.Join(", ", sources.Select(s => $"{s.DisplayName} (PID {s.ProcessId})"));
        throw new InvalidOperationException($"{description}. Sources: [{observed}]. {monitor.LastError}");
    }
}

internal sealed class TonePlayer : IDisposable
{
    private readonly Process _process;
    private bool _disposed;
    internal int Id { get; }

    private TonePlayer(Process process)
    {
        _process = process;
        Id = process.Id;
    }

    internal static TonePlayer Start(int frequency)
    {
        var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--tone {frequency}")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        }) ?? throw new InvalidOperationException("Could not start tone process.");
        var player = new TonePlayer(process);
        try
        {
            player.CheckReply();
            return player;
        }
        catch
        {
            player.Dispose();
            throw;
        }
    }

    internal void Command(string command)
    {
        _process.StandardInput.WriteLine(command);
        CheckReply();
    }

    private void CheckReply()
    {
        var line = _process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        if (line != "OK") throw new InvalidOperationException($"Tone process {Id} failed: {line}");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            // Closing the pipe also stops any child whose parent exits unexpectedly.
            _process.StandardInput.Close();
            if (!_process.WaitForExit(2500)) _process.Kill();
        }
        finally { _process.Dispose(); }
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound(IntPtr data, IntPtr module, uint flags);

    internal static int Serve(int frequency)
    {
        // PlaySound reads the wave asynchronously. Keep the bytes pinned until it stops.
        var pin = GCHandle.Alloc(Wave(frequency), GCHandleType.Pinned);
        const uint asyncMemoryLoop = 0x0001 | 0x0004 | 0x0008;
        try
        {
            bool playing = PlaySound(pin.AddrOfPinnedObject(), IntPtr.Zero, asyncMemoryLoop);
            for (;;)
            {
                Console.WriteLine(playing ? "OK" : "PlaySound failed");
                if (!playing) return 1;
                var command = Console.ReadLine();
                if (command == null) return 0;
                playing = command switch
                {
                    "pause" => PlaySound(IntPtr.Zero, IntPtr.Zero, 0),
                    "resume" => PlaySound(pin.AddrOfPinnedObject(), IntPtr.Zero, asyncMemoryLoop),
                    _ => false
                };
            }
        }
        finally
        {
            PlaySound(IntPtr.Zero, IntPtr.Zero, 0);
            pin.Free();
        }
    }

    private static byte[] Wave(int frequency)
    {
        const int rate = 24000, samples = rate / 2;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);           // PCM format size
        writer.Write((short)1);     // PCM
        writer.Write((short)1);     // mono
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
        for (int i = 0; i < samples; i++)
            writer.Write((short)(800 * Math.Sin(2 * Math.PI * frequency * i / rate)));
        return stream.ToArray();
    }
}
