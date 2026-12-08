using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace SoundTrace;

internal sealed record ProcessTarget(int Id, long StartTicks, string Name, bool HasWindow)
{
    private const uint Query = 0x1000, Terminate = 0x0001, Synchronize = 0x00100000;
    private static readonly HashSet<string> SystemHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "winlogon", "csrss", "wininit", "lsass", "svchost", "services",
        "audiodg", "sihost", "taskhostw", "ShellExperienceHost", "StartMenuExperienceHost",
        "RuntimeBroker", "ApplicationFrameHost", "SoundTrace"
    };

    public static ProcessTarget? Inspect(int pid, long startTicks)
    {
        if (pid <= 4 || pid == Environment.ProcessId || startTicks <= 0) return null;
        try
        {
            using var handle = OpenProcess(Query | Synchronize, false, pid);
            if (!Eligible(handle, startTicks)) return null;
            using var process = Process.GetProcessById(pid);
            var name = process.ProcessName;
            if (SystemHosts.Contains(name)) return null;
            return new(pid, startTicks, name, process.MainWindowHandle != IntPtr.Zero);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or UnauthorizedAccessException or System.Security.SecurityException)
        { return null; }
    }

    public string? Act(bool terminate)
    {
        using var handle = OpenProcess(Query | Synchronize | (terminate ? Terminate : 0), false, Id);
        if (handle.IsInvalid) return "进程已退出，或 Windows 拒绝了操作。";
        if (!Eligible(handle, StartTicks)) return "进程身份或权限已改变，请刷新后重试。";
        if (terminate)
            return TerminateProcess(handle, 1) ? null : "Windows 未能结束此进程。";

        using var process = Process.GetProcessById(Id);
        var window = process.MainWindowHandle;
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out var owner) == 0 || owner != Id)
            return "这个进程当前没有可以关闭的主窗口。";
        return PostMessageW(window, 0x0010, IntPtr.Zero, IntPtr.Zero) ? null : "无法向此窗口发送关闭请求。";
    }

    private static bool Eligible(SafeProcessHandle handle, long expectedStart)
    {
        if (handle.IsInvalid || WaitForSingleObject(handle, 0) != 258 ||
            !GetProcessTimes(handle, out long created, out _, out _, out _) ||
            DateTime.FromFileTimeUtc(created).Ticks != expectedStart ||
            !IsProcessCritical(handle, out var critical) || critical ||
            !OpenProcessToken(handle, 8, out var token)) return false;

        using (token)
        using (var owner = new WindowsIdentity(token.DangerousGetHandle()))
        using (var current = WindowsIdentity.GetCurrent())
            return owner.User is { } ownerSid && current.User is { } currentSid && currentSid.Equals(ownerSid);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle p, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle p, uint milliseconds);
    [DllImport("kernel32.dll")]
    private static extern bool IsProcessCritical(SafeProcessHandle p, out bool critical);
    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(SafeProcessHandle p, uint exitCode);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(SafeProcessHandle p, uint access, out SafeAccessTokenHandle token);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
