using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using SoundTrace.Audio;

namespace SoundTrace.Titles;

internal sealed record TopWindow(IntPtr Handle, int ProcessId, string Title);

/// <summary>Reads window captions and app identities. Call from one STA thread.</summary>
internal static class DesktopApps
{
    private static readonly PropertyKey AppIdKey = new(new Guid("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3"), 5);
    private static readonly PropertyKey DisplayNameKey = new(new Guid("b725f130-47ef-101a-a5f1-02608c9eebac"), 10);
    private static readonly PropertyKey LinkTargetKey = new(new Guid("b9b4b3fc-2b51-4a42-b5d8-324146afcf25"), 2);
    private static readonly Guid PropertyStoreId = typeof(IPropertyStore).GUID;

    /// <summary>Visible, unowned top-level windows of the given processes, front to back.</summary>
    internal static List<TopWindow> Windows(IReadOnlySet<int> owners)
    {
        var found = new List<TopWindow>();
        var buffer = new char[512];
        EnumWindowsProc visit = (window, _) =>
        {
            // GetWindowText reads a caption the system stores, so a hung app cannot block it.
            if (IsWindowVisible(window) && GetWindow(window, 4) == IntPtr.Zero && // GW_OWNER
                GetWindowThreadProcessId(window, out uint pid) != 0 && owners.Contains((int)pid) &&
                (ExtendedStyle(window) & 0x80) == 0) // WS_EX_TOOLWINDOW
            {
                int length = GetWindowTextW(window, buffer, buffer.Length);
                if (length > 0) found.Add(new TopWindow(window, (int)pid, new string(buffer, 0, length)));
            }
            return true;
        };
        EnumWindows(visit, IntPtr.Zero);
        GC.KeepAlive(visit);
        return found;
    }

    /// <summary>An AppUserModelID set on a window, which overrides its process's ID.</summary>
    internal static string? WindowAppId(IntPtr window)
    {
        Guid id = PropertyStoreId;
        if (SHGetPropertyStoreForWindow(window, ref id, out var store) < 0 || store is null) return null;
        try { return ReadString(store, AppIdKey); }
        finally { CoreAudioInterop.Release(store); }
    }

    /// <summary>
    /// Resolves an AppUserModelID through the shell's Apps folder, the way the Windows media flyout
    /// names an app. A desktop app's entry is its Start menu shortcut.
    /// </summary>
    internal static ShellApp? ResolveAppId(string appId)
    {
        if (appId.Length is 0 or > 256 || appId.IndexOfAny(['\\', '/', ':']) >= 0 || appId.Any(char.IsControl))
            return null;
        Guid id = PropertyStoreId;
        if (SHGetPropertyStoreFromParsingName(@"shell:AppsFolder\" + appId, IntPtr.Zero, 0, ref id, out var store) < 0 ||
            store is null)
            return null;
        try
        {
            var app = new ShellApp(ReadString(store, DisplayNameKey), ReadString(store, LinkTargetKey));
            return app.DisplayName is null && app.TargetPath is null ? null : app;
        }
        finally { CoreAudioInterop.Release(store); }
    }

    /// <summary>
    /// Mozilla browsers derive their AppUserModelID from the install folder and record it under
    /// Software\Mozilla\&lt;product&gt;\TaskBarIDs, keyed by that folder.
    /// </summary>
    internal static IReadOnlyList<string> MozillaAppIds(string imagePath)
    {
        string? folder = Path.GetDirectoryName(imagePath)?.TrimEnd('\\');
        if (string.IsNullOrEmpty(folder)) return [];
        var ids = new List<string>();
        foreach (var (hive, view) in new[]
                 {
                     (RegistryHive.CurrentUser, RegistryView.Default),
                     (RegistryHive.LocalMachine, RegistryView.Registry64),
                     (RegistryHive.LocalMachine, RegistryView.Registry32)
                 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var vendor = root.OpenSubKey(@"Software\Mozilla");
                if (vendor is null) continue;
                foreach (string product in vendor.GetSubKeyNames())
                {
                    using var taskbar = vendor.OpenSubKey(product + @"\TaskBarIDs");
                    if (taskbar is null) continue;
                    foreach (string name in taskbar.GetValueNames())
                        if (string.Equals(name.TrimEnd('\\'), folder, StringComparison.OrdinalIgnoreCase) &&
                            taskbar.GetValue(name) is string id && id.Length > 0 && !ids.Contains(id))
                            ids.Add(id);
                }
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return ids;
    }

    private static string? ReadString(IPropertyStore store, PropertyKey key)
    {
        PropVariant value = default;
        try
        {
            // VT_LPWSTR, or VT_BSTR from some providers. Both point at UTF-16 text.
            return store.GetValue(key, out value) >= 0 && (value.Type == 31 || value.Type == 8) &&
                   value.Pointer != IntPtr.Zero && Marshal.PtrToStringUni(value.Pointer) is { Length: > 0 } text
                ? text
                : null;
        }
        finally { CoreAudioInterop.PropVariantClear(ref value); }
    }

    private static long ExtendedStyle(IntPtr window) =>
        IntPtr.Size == 8 ? GetWindowLongPtrW(window, -20).ToInt64() : GetWindowLongW(window, -20); // GWL_EXSTYLE

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr window, [Out] char[] text, int capacity);
    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtrW(IntPtr window, int index);
    [DllImport("user32.dll")]
    private static extern int GetWindowLongW(IntPtr window, int index);
    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindContext, int flags, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
}
