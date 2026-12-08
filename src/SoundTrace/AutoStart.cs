using Microsoft.Win32;

namespace SoundTrace;

internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "SoundTrace";
    private static string Command => $"\"{Environment.ProcessPath}\"";
    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
        var previous = key.GetValue(Name);
        if (previous != null && !string.Equals(previous as string, Command, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("已有其他程序占用了 SoundTrace 启动项。请从已安装的 SoundTrace 更改此设置。");
        if (enabled) key.SetValue(Name, Command);
        else key.DeleteValue(Name, false);
    }
}
