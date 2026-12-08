using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SoundTrace.Browser;

internal sealed record BrowserIdentity(string? Name, int? Pid, long? StartUtcTicks)
{
    private sealed record ProcessImage(int Pid, string Path, long StartUtcTicks);

    internal static bool IsTrayServer(NamedPipeClientStream pipe) =>
        GetNamedPipeServerProcessId(pipe.SafePipeHandle, out int pid) && IsThisExecutable(ReadImage(pid));

    // Treat both ends of the pipe as untrusted until Windows identifies the peer executable.
    // Only a native host started from our installation can supply tab snapshots.
    internal static BrowserIdentity? FromNativeHost(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid))
            return null;
        ProcessImage? host = ReadImage(pid);
        if (host is null || !IsThisExecutable(host))
            return null;

        var parents = GetParents();
        var visited = new HashSet<int> { pid };
        ProcessImage child = host;
        ProcessImage? browser = null;
        string? browserName = null;
        // Windows browsers may launch the native host via cmd.exe or another launcher.
        while (parents.TryGetValue(child.Pid, out int parentPid) && visited.Add(parentPid))
        {
            ProcessImage? parent = ReadImage(parentPid);
            if (parent is null || parent.StartUtcTicks > child.StartUtcTicks)
                break; // The original parent exited and Windows may have recycled its PID.
            if (browser is not null && !string.Equals(parent.Path, browser.Path, StringComparison.OrdinalIgnoreCase))
                break;
            string? name = browserName ?? BrowserNameFor(parent.Path);
            if (name is not null)
            {
                browser = parent;
                browserName = name;
            }
            child = parent;
        }
        return new BrowserIdentity(browserName, browser?.Pid, browser?.StartUtcTicks);
    }

    private static bool IsThisExecutable(ProcessImage? image) =>
        image is not null && string.Equals(image.Path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

    private static string? BrowserNameFor(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        string? metadata = null;
        if (name.Equals("chrome", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var version = FileVersionInfo.GetVersionInfo(path);
                metadata = $"{version.ProductName} {version.FileDescription} {version.CompanyName}";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { }
        }
        return BrandedName(name, metadata, path);
    }

    internal static string? BrandedName(string processName, string? productOrDescription, string? imagePath = null)
    {
        string lower = processName.ToLowerInvariant();
        if (lower.EndsWith(".exe", StringComparison.Ordinal))
            lower = lower[..^4];
        if (lower != "chrome")
            return lower switch
            {
                "msedge" => "Edge",
                "comet" => "Comet",
                "firefox" => "Firefox",
                "chromium" => "Chromium",
                "brave" => "Brave",
                "vivaldi" => "Vivaldi",
                "opera" => "Opera",
                _ => null
            };

        bool Product(string brand) => productOrDescription?.Contains(brand, StringComparison.OrdinalIgnoreCase) == true;
        string? path = imagePath?.Replace('/', '\\');
        bool Under(string vendorAndProduct) => path?.Contains(vendorAndProduct, StringComparison.OrdinalIgnoreCase) == true;

        // Forks sometimes retain chrome.exe and upstream version strings. Prefer
        // a derivative's own branding or conventional vendor/product path.
        if (Product("Perplexity") || Product("Comet") || Under(@"\Perplexity\Comet\") || Under(@"\Comet\Application\")) return "Comet";
        if (Product("Microsoft Edge") || Under(@"\Microsoft\Edge\")) return "Edge";
        if (Product("Brave") || Under(@"\BraveSoftware\Brave-Browser\")) return "Brave";
        if (Product("Vivaldi") || Under(@"\Vivaldi\Application\")) return "Vivaldi";
        if (Product("Opera") || Under(@"\Opera Software\Opera Stable\")) return "Opera";
        if (Product("Google Chrome") || Under(@"\Google\Chrome\") || Under(@"\Google\Chrome SxS\")) return "Chrome";
        return "Chromium";
    }

    private static ProcessImage? ReadImage(int pid)
    {
        const uint QueryLimitedInformation = 0x1000;
        using SafeFileHandle process = OpenProcess(QueryLimitedInformation, false, pid);
        if (process.IsInvalid)
            return null;
        var buffer = new StringBuilder(32768);
        int length = buffer.Capacity;
        if (!QueryFullProcessImageName(process, 0, buffer, ref length) ||
            !GetProcessTimes(process, out long creation, out _, out _, out _))
            return null;
        return new ProcessImage(pid, buffer.ToString(), DateTime.FromFileTimeUtc(creation).Ticks);
    }

    private static Dictionary<int, int> GetParents()
    {
        const uint SnapshotProcesses = 0x00000002;
        var parents = new Dictionary<int, int>();
        using SafeFileHandle snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot.IsInvalid)
            return parents;
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (Process32First(snapshot, ref entry))
        {
            do { parents[(int)entry.ProcessId] = (int)entry.ParentProcessId; }
            while (Process32Next(snapshot, ref entry));
        }
        return parents;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public UIntPtr HeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string? Executable;
    }

    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")] private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(SafeFileHandle process, uint flags, StringBuilder buffer, ref int length);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeFileHandle process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
}
