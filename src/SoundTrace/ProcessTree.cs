using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SoundTrace;

internal sealed record ProcessImage(int Pid, string Path, long StartUtcTicks);

/// <summary>Reads process images and parents with query-limited access only.</summary>
internal static class ProcessTree
{
    private const uint QueryLimitedInformation = 0x1000;

    internal static ProcessImage? ReadImage(int pid)
    {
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

    internal static Dictionary<int, int> GetParents()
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

    /// <summary>
    /// Multi-process apps often render audio from a helper, such as a browser's audio service.
    /// Climbs to the oldest ancestor running the same executable: it owns the app's windows.
    /// </summary>
    internal static ProcessImage? FindAppRoot(int pid, long startUtcTicks, IReadOnlyDictionary<int, int> parents)
    {
        ProcessImage? image = ReadImage(pid);
        if (image is null || image.StartUtcTicks != startUtcTicks)
            return null; // The session's process exited and its PID may have been reused.
        var visited = new HashSet<int> { pid };
        while (parents.TryGetValue(image.Pid, out int parentPid) && visited.Add(parentPid))
        {
            ProcessImage? parent = ReadImage(parentPid);
            if (parent is null || parent.StartUtcTicks > image.StartUtcTicks ||
                !string.Equals(parent.Path, image.Path, StringComparison.OrdinalIgnoreCase))
                break;
            image = parent;
        }
        return image;
    }

    /// <summary>The parent process, if it is still the one that started the child.</summary>
    internal static ProcessImage? FindParent(ProcessImage child, IReadOnlyDictionary<int, int> parents)
    {
        if (!parents.TryGetValue(child.Pid, out int parentPid) || parentPid == child.Pid)
            return null;
        ProcessImage? parent = ReadImage(parentPid);
        return parent is null || parent.StartUtcTicks > child.StartUtcTicks ? null : parent;
    }

    /// <summary>The AppUserModelID of a packaged (MSIX/Store) process, or null for a desktop app.</summary>
    internal static string? PackagedAppId(int pid)
    {
        using SafeFileHandle process = OpenProcess(QueryLimitedInformation, false, pid);
        if (process.IsInvalid)
            return null;
        var buffer = new char[256];
        uint length = (uint)buffer.Length;
        if (GetApplicationUserModelId(process, ref length, buffer) != 0)
            return null;
        int end = Array.IndexOf(buffer, '\0');
        return end > 0 ? new string(buffer, 0, end) : null;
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

    [DllImport("kernel32.dll")] private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(SafeFileHandle process, uint flags, StringBuilder buffer, ref int length);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeFileHandle process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetApplicationUserModelId(SafeFileHandle process, ref uint length, [Out] char[] buffer);
}
