using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using SoundTrace.Audio;
using SoundTrace.Browser;
using SoundTrace.UI;

namespace SoundTrace.Titles;

internal readonly record struct ProcessKey(int Pid, long StartTicks);

/// <summary>A media session that belongs to an app, as the panel shows and controls it.</summary>
/// <param name="RawTitle">The title as the app published it. Used to find the tab that plays it.</param>
/// <param name="Title">Short title for the row; null if the metadata says nothing about the content.</param>
internal sealed record MediaMatch(MediaKey Key, string RawTitle, ContentTitle? Title, bool Playing, bool CanToggle);

/// <summary>Content titles and media sessions found for the process of one audio session.</summary>
/// <param name="RootPid">
/// The process that owns the app's windows. A browser extension reports this process. 0 if the
/// session's process could not be inspected.
/// </param>
/// <param name="Media">The app's playing and paused media sessions, the one Windows shows first leading.</param>
internal sealed record ProcessTitles(int RootPid, long RootStartTicks, ContentTitle? Window, IReadOnlyList<MediaMatch> Media)
{
    internal static readonly ProcessTitles Unknown = new(0, 0, null, []);
}

internal sealed class TitleSnapshot(IReadOnlyDictionary<ProcessKey, ProcessTitles> titles)
{
    internal static readonly TitleSnapshot Empty = new(new Dictionary<ProcessKey, ProcessTitles>());

    /// <summary>Null until the worker has looked at the process.</summary>
    internal ProcessTitles? Find(int pid, long startTicks) => titles.GetValueOrDefault(new ProcessKey(pid, startTicks));

    /// <summary>Whether the media session was playing when the worker last read it.</summary>
    internal bool IsPlaying(MediaKey key) => titles.Values.Any(t => t.Media.Any(m => m.Playing && m.Key == key));

    /// <summary>What was found for the app whose windows this process owns, such as a browser.</summary>
    internal ProcessTitles? FindRoot(int pid, long startTicks) => pid <= 0 ? null :
        titles.Values.FirstOrDefault(t => t.RootPid == pid && t.RootStartTicks == startTicks);
}

/// <summary>
/// Finds what each listed process is playing on its own thread, so slow shell, window or media
/// calls never delay the panel, and passes play and pause requests to the media sessions it read.
/// Titles stay in memory and are never written anywhere.
/// </summary>
internal sealed class TitleWorker : IDisposable
{
    private sealed record Command(MediaKey Key, bool Play, TaskCompletionSource<bool> Reply);
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly ConcurrentQueue<Command> _commands = new();
    private ProcessKey[] _wanted = [];
    private TitleSnapshot _current = TitleSnapshot.Empty;
    private volatile bool _eager, _loud, _stopping;

    public TitleWorker()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "SoundTrace titles" };
        // The shell's Apps folder and window property stores expect an apartment-threaded caller.
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public TitleSnapshot Current => Volatile.Read(ref _current);

    /// <summary>Called on the UI thread with the latest sessions. Eager while the panel is open.</summary>
    public void Track(IReadOnlyList<AudioSource> sources, bool eager)
    {
        var keys = sources.Where(s => !s.IsSystemSound && s.ProcessId > 0 && s.ProcessStartUtcTicks > 0)
            .Select(s => new ProcessKey(s.ProcessId, s.ProcessStartUtcTicks))
            .Distinct().OrderBy(k => k.Pid).ThenBy(k => k.StartTicks).ToArray();
        bool wake = eager && !_eager;
        _eager = eager;
        // Quiet sessions are tracked only so that a paused one is listed when the panel opens.
        _loud = sources.Any(s => s.State != AudioState.Silent);
        if (!keys.SequenceEqual(Volatile.Read(ref _wanted)))
        {
            Volatile.Write(ref _wanted, keys);
            wake = true;
        }
        if (wake && !_stopping) _wake.Set();
    }

    /// <summary>
    /// Asks the app that published a media session to play or pause it. Completes with false if
    /// the app declined or the session is gone. Runs on the worker, which owns the media sessions.
    /// </summary>
    public Task<bool> ControlAsync(MediaKey key, bool play)
    {
        var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_stopping) reply.TrySetResult(false);
        else
        {
            _commands.Enqueue(new Command(key, play, reply));
            _wake.Set();
        }
        return reply.Task;
    }

    private void Run()
    {
        var resolver = new TitleResolver();
        try
        {
            while (!_stopping)
            {
                bool commanded = false;
                while (_commands.TryDequeue(out var command))
                {
                    commanded = true;
                    try { command.Reply.TrySetResult(resolver.Control(command.Key, command.Play)); }
                    catch (Exception) { command.Reply.TrySetResult(false); }
                }
                // Give the app a moment to act on a request, then read again so the panel shows it soon.
                if (commanded && (_wake.WaitOne(300) && !_commands.IsEmpty || _stopping)) continue;
                var wanted = Volatile.Read(ref _wanted);
                try { Volatile.Write(ref _current, wanted.Length == 0 ? TitleSnapshot.Empty : resolver.Resolve(wanted)); }
                catch (Exception) { } // Titles are optional. Keep the last ones and try again.
                if (!_commands.IsEmpty) continue;
                // Poll often while the panel is open, and slowly otherwise so titles are ready when it opens.
                _wake.WaitOne(wanted.Length == 0 ? Timeout.Infinite : _eager ? 1000 : _loud ? 4000 : 15000);
            }
        }
        finally { Drain(); }
    }

    private void Drain()
    {
        while (_commands.TryDequeue(out var command)) command.Reply.TrySetResult(false);
    }

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        if (_thread.Join(TimeSpan.FromSeconds(2))) _wake.Dispose();
        Drain(); // A command queued while the worker stopped.
    }
}

/// <summary>Matches audio sessions to media sessions and windows. Used by one thread only.</summary>
internal sealed class TitleResolver
{
    private sealed record Root(ProcessImage Image, AppIdentity Identity);
    private sealed record ImageInfo(string[] Names, IReadOnlyList<string> MozillaIds);

    private readonly MediaSessions _media = new();
    private readonly Dictionary<ProcessKey, Root?> _roots = new();
    private readonly Dictionary<string, ImageInfo> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (ShellApp? App, long At)> _shell = new(StringComparer.OrdinalIgnoreCase);

    // Shell processes that can host WebView2 but whose windows say nothing about the audio.
    private static readonly HashSet<string> ShellHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "svchost", "sihost", "dllhost", "RuntimeBroker", "SearchHost", "StartMenuExperienceHost",
        "ShellExperienceHost", "ShellHost", "TextInputHost"
    };

    internal TitleSnapshot Resolve(IReadOnlyList<ProcessKey> wanted)
    {
        Dictionary<int, int>? parents = null;
        var targets = new List<(ProcessKey Key, Root Root)>();
        var titles = new Dictionary<ProcessKey, ProcessTitles>();
        foreach (var key in wanted)
        {
            if (!_roots.TryGetValue(key, out var root))
            {
                parents ??= ProcessTree.GetParents();
                _roots[key] = root = Describe(key, parents);
            }
            if (root != null) targets.Add((key, root));
            else titles[key] = ProcessTitles.Unknown; // Looked, and there is nothing to read.
        }
        foreach (var gone in _roots.Keys.Except(wanted).ToArray()) _roots.Remove(gone);
        if (targets.Count == 0) return new TitleSnapshot(titles);

        var windows = DesktopApps.Windows(targets.Select(t => t.Root.Image.Pid).ToHashSet());
        var media = _media.Read().OrderByDescending(m => m.IsCurrent).ToList();
        var windowIds = new Dictionary<IntPtr, string?>();
        foreach (var (key, root) in targets)
        {
            var own = windows.Where(w => w.ProcessId == root.Image.Pid).ToList();
            var names = root.Identity.Names;
            var matches = media.Where(m => Owns(root.Identity, m.AppId, own, windowIds))
                .Select(m => new MediaMatch(m.Key, m.Title, TitleText.FromMedia(m.Title, m.Artist, names), m.Playing, m.CanToggle))
                .ToList();
            // Windows are in z-order, so the first is the one the user last brought forward.
            ContentTitle? window = own.Select(w => TitleText.FromWindow(w.Title, names)).FirstOrDefault(t => t != null);
            titles[key] = new ProcessTitles(root.Image.Pid, root.Image.StartUtcTicks, window, matches);
        }
        return new TitleSnapshot(titles);
    }

    internal bool Control(MediaKey key, bool play) => _media.Control(key, play);

    private bool Owns(AppIdentity app, string appId, List<TopWindow> windows, Dictionary<IntPtr, string?> windowIds)
    {
        if (TitleText.MatchesAppId(appId, app)) return true;
        // Some apps give each window its own ID, for example one per browser profile.
        foreach (var window in windows)
        {
            if (!windowIds.TryGetValue(window.Handle, out var id))
                windowIds[window.Handle] = id = DesktopApps.WindowAppId(window.Handle);
            if (TitleText.SameAppId(id, appId)) return true;
        }
        long now = Environment.TickCount64;
        if (!_shell.TryGetValue(appId, out var cached) || now - cached.At > 600_000)
            _shell[appId] = cached = (DesktopApps.ResolveAppId(appId), now);
        return cached.App != null && TitleText.MatchesShellApp(cached.App, app);
    }

    private Root? Describe(ProcessKey key, IReadOnlyDictionary<int, int> parents)
    {
        var image = ProcessTree.FindAppRoot(key.Pid, key.StartTicks, parents);
        if (image is null) return null;
        // WebView2 plays audio for a host app, such as Teams or Outlook, that owns the windows and media ID.
        if (Path.GetFileNameWithoutExtension(image.Path).Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase) &&
            ProcessTree.FindParent(image, parents) is { } host &&
            !ShellHosts.Contains(Path.GetFileNameWithoutExtension(host.Path)) &&
            !Path.GetFileNameWithoutExtension(host.Path).Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase))
            image = ProcessTree.FindAppRoot(host.Pid, host.StartUtcTicks, parents) ?? host;
        string exe = Path.GetFileNameWithoutExtension(image.Path);
        if (!_images.TryGetValue(image.Path, out var info))
        {
            string? description = null, product = null;
            try
            {
                var version = FileVersionInfo.GetVersionInfo(image.Path);
                description = version.FileDescription;
                product = version.ProductName;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception) { }
            string? brand = BrowserIdentity.BrandedName(exe, $"{product} {description}", image.Path);
            // Chromium forks can keep chrome.exe. Its name would then match Google Chrome's media ID.
            bool ambiguous = exe.Equals("chrome", StringComparison.OrdinalIgnoreCase) && brand != "Chrome";
            string[] names = new[] { brand, description, product, ambiguous ? null : exe }
                .Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            _images[image.Path] = info = new ImageInfo(names, DesktopApps.MozillaAppIds(image.Path));
        }
        var ids = info.MozillaIds.ToList();
        if (ProcessTree.PackagedAppId(image.Pid) is { } packaged) ids.Add(packaged);
        return new Root(image, new AppIdentity(image.Path, exe, info.Names, ids));
    }
}
