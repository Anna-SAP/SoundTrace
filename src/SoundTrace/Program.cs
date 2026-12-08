using SoundTrace.Browser;

namespace SoundTrace;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (NativeHost.IsInvocation(args))
            return NativeHost.RunAsync().GetAwaiter().GetResult();

        ApplicationConfiguration.Initialize();
        // Keep the signal alive while both launches negotiate the single-instance mutex.
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SoundTrace.Show.1");
        using var instance = new Mutex(true, @"Local\SoundTrace.Desktop.1", out var first);
        if (!first)
        {
            show.Set();
            return 0;
        }

        try
        {
            using var tray = new TrayApplication(show);
            Application.Run(tray);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"无法启动 SoundTrace。\n\n{ex.Message}", "SoundTrace",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        finally { instance.ReleaseMutex(); }
    }
}
