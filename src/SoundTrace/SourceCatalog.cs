using SoundTrace.Audio;
using SoundTrace.Browser;
using SoundTrace.Titles;
using SoundTrace.UI;

namespace SoundTrace;

/// <param name="Media">The media session that the Pause or Play action in the row's actions controls.</param>
internal sealed record SourceItem(SourceRow Row, ProcessTarget? Process,
    string? SessionId = null, BrowserPeer? Peer = null, AudibleTab? Tab = null, MediaKey? Media = null);

internal sealed class SourceCatalog
{
    // How long a row shows the result of a request from the panel while the app, the mixer or the
    // browser have not reported it yet. Keeps the row and its button in place meanwhile.
    private const long ExpectFor = 2500;
    private readonly Dictionary<(int, long), (ProcessTarget? Target, long Checked)> _processes = new();
    private readonly Dictionary<string, int> _connectionNumbers = new();
    private readonly Dictionary<MediaKey, (bool Playing, long Until)> _expectedMedia = new();
    private readonly Dictionary<string, (bool Muted, long Until)> _expectedMute = new(StringComparer.Ordinal);
    private int _nextConnection;

    /// <summary>Called after an app accepted a play or pause request.</summary>
    public void ExpectPlayback(MediaKey media, bool playing) =>
        _expectedMedia[media] = (playing, Environment.TickCount64 + ExpectFor);

    /// <summary>Called after a session or tab was muted or unmuted.</summary>
    public void ExpectMute(string rowId, bool muted) =>
        _expectedMute[rowId] = (muted, Environment.TickCount64 + ExpectFor);

    public List<SourceItem> Build(IReadOnlyList<AudioSource> sessions, IReadOnlyList<BrowserPeer> peers, TitleSnapshot titles)
    {
        long now = Environment.TickCount64;
        foreach (var key in _processes.Where(kv => now - kv.Value.Checked >= 3000).Select(kv => kv.Key).ToArray())
            _processes.Remove(key);
        foreach (string id in _connectionNumbers.Keys.Where(id => peers.All(p => p.ConnectionId != id)).ToArray())
            _connectionNumbers.Remove(id);
        foreach (var key in _expectedMedia.Where(kv => now >= kv.Value.Until).Select(kv => kv.Key).ToArray())
            _expectedMedia.Remove(key);
        foreach (string id in _expectedMute.Where(kv => now >= kv.Value.Until).Select(kv => kv.Key).ToArray())
            _expectedMute.Remove(id);

        ProcessTarget? Target(int pid, long start)
        {
            if (pid <= 0 || start <= 0) return null;
            if (!_processes.TryGetValue((pid, start), out var value))
                _processes[(pid, start)] = value = (ProcessTarget.Inspect(pid, start), now);
            return value.Target;
        }

        List<SourceItem> result = [];
        foreach (var peer in peers.OrderBy(p => p.BrowserName).ThenBy(p => p.ConnectionId))
        {
            if (!_connectionNumbers.TryGetValue(peer.ConnectionId, out var number))
                _connectionNumbers[peer.ConnectionId] = number = ++_nextConnection;
            string context = peers.Count(p => p.BrowserName == peer.BrowserName) > 1
                ? $"{peer.BrowserName} · 连接 {number}" : peer.BrowserName;
            if (peer.Tabs.Count == 0) continue;
            var process = Target(peer.BrowserPid ?? 0, peer.BrowserStartUtcTicks ?? 0);
            var browserMedia = titles.FindRoot(peer.BrowserPid ?? 0, peer.BrowserStartUtcTicks ?? 0)?.Media ?? [];
            foreach (var tab in peer.Tabs.OrderBy(t => t.Id))
            {
                string id = $"tab:{peer.ConnectionId}:{tab.Id}:{tab.Token}";
                // The browser publishes the playing page's media to Windows. Find this tab's by its title.
                var media = Adjust(browserMedia).Where(m => TitleText.SameContent(m.RawTitle, tab.Title)).ToList();
                bool muted = _expectedMute.TryGetValue(id, out var mute) ? mute.Muted : tab.Muted;
                // A browser reports a tab as audible for a few seconds after its media paused.
                var state = muted ? SourceState.Muted :
                    media.Any(m => !m.Playing && m.CanToggle) && !media.Any(m => m.Playing) ? SourceState.Paused :
                    SourceState.Playing;
                var (playback, key) = Playback(state, media);
                List<SourceAction> actions = [SourceAction.FocusTab];
                if (playback is { } control) actions.Add(control);
                actions.Add(muted ? SourceAction.UnmuteTab : SourceAction.MuteTab);
                actions.Add(SourceAction.CloseTab);
                if (process != null) actions.Add(SourceAction.EndProcess);
                var content = TitleText.FromTab(tab.Title);
                var row = new SourceRow(id, content.Short, $"{context} · 标签 #{tab.Id}", "标签页", null, actions, content,
                    State: state, Quick: SourceRow.QuickFor(state, tab: true, playback));
                result.Add(new(row, process, Peer: peer, Tab: tab, Media: key));
            }
        }

        // The mixer can aggregate multiple profiles or helper processes in one session.
        // Keep its observations visible alongside extension data without inventing a mapping.
        var looks = new Dictionary<string, Look>(StringComparer.Ordinal);
        foreach (var session in sessions) looks[session.Id] = LookUp(session, titles);
        var waiting = Waiting(sessions, looks);
        foreach (var session in sessions.OrderBy(s => s.DisplayName).ThenBy(s => s.Id))
        {
            string id = $"audio:{session.Id}:{session.ProcessId}:{session.ProcessStartUtcTicks}";
            var look = looks[session.Id];
            bool? expectedMute = _expectedMute.TryGetValue(id, out var mute) ? mute.Muted : null;
            SourceState state;
            if (expectedMute ?? session.State == AudioState.Muted) state = SourceState.Muted;
            else if (session.State == AudioState.Audible)
                // Sound fades for a moment after a pause request. Audible sound wins otherwise: a
                // browser can make sound in one page while the media it shows Windows is paused.
                state = look.Media.Any(m => !m.Playing && _expectedMedia.ContainsKey(m.Key)) ? SourceState.Paused : SourceState.Playing;
            else if (waiting.Contains(session.Id))
                state = look.Media.Any(m => m.Playing) ? SourceState.Playing : SourceState.Paused;
            else if (expectedMute == false) state = SourceState.Playing; // Just unmuted; its app may be quiet now.
            else continue;

            var process = session.IsSystemSound ? null : Target(session.ProcessId, session.ProcessStartUtcTicks);
            var (playback, key) = Playback(state, look.Media);
            List<SourceAction> actions = [];
            if (playback is { } control) actions.Add(control);
            actions.Add(state == SourceState.Muted ? SourceAction.UnmuteSession : SourceAction.MuteSession);
            if (process?.HasWindow == true) actions.Add(SourceAction.CloseApp);
            if (process != null) actions.Add(SourceAction.EndProcess);
            var name = BrowserIdentity.BrandedName(session.ProcessName, session.DisplayName);
            string kind = session.IsSystemSound ? "系统" : name == null ? "应用" : "浏览器会话";
            string detail = session.EndpointName;
            if (state == SourceState.Muted && session.State == AudioState.Muted && session.ZeroVolume) detail += " · 音量为 0";
            if (session.ProcessId > 0 && !session.IsSystemSound) detail += $" · PID {session.ProcessId}";
            var (content, pending) = Content(session, look, state, peers);
            float? peak = state == SourceState.Playing && session.State == AudioState.Audible ? session.Peak : null;
            var row = new SourceRow(id, name ?? session.DisplayName, detail, kind, peak, actions, content, pending,
                state, SourceRow.QuickFor(state, tab: false, playback));
            result.Add(new(row, process, session.Id, Media: key));
        }
        return result;
    }

    /// <summary>The app behind an audio session and its media sessions. Found is null until looked at.</summary>
    private sealed record Look(ProcessTitles? Found, (int Pid, long Start)? Root, IReadOnlyList<MediaMatch> Media);

    private Look LookUp(AudioSource session, TitleSnapshot titles)
    {
        if (session.IsSystemSound || session.ProcessId <= 0 || session.ProcessStartUtcTicks <= 0) return new(null, null, []);
        var found = titles.Find(session.ProcessId, session.ProcessStartUtcTicks);
        return found is { RootPid: > 0 }
            ? new(found, (found.RootPid, found.RootStartTicks), Adjust(found.Media))
            : new(found, null, []);
    }

    // Shows the state that a play or pause request asked for until the app reports it.
    private List<MediaMatch> Adjust(IReadOnlyList<MediaMatch> media) => media.Select(m =>
        _expectedMedia.TryGetValue(m.Key, out var expected) ? m with { Playing = expected.Playing, CanToggle = true } : m).ToList();

    /// <summary>
    /// Quiet sessions that stay listed: for each app that is not making sound, the session that
    /// played last while the app's media is paused, or while a play request waits for sound.
    /// </summary>
    private HashSet<string> Waiting(IReadOnlyList<AudioSource> sessions, Dictionary<string, Look> looks)
    {
        var sounding = new HashSet<(int, long)>();
        foreach (var s in sessions)
            if (s.State == AudioState.Audible && looks[s.Id].Root is { } root) sounding.Add(root);
        bool Quiet(AudioSource s) => s.State == AudioState.Silent || s.State == AudioState.Muted &&
            _expectedMute.TryGetValue($"audio:{s.Id}:{s.ProcessId}:{s.ProcessStartUtcTicks}", out var mute) && !mute.Muted;
        bool Resumable(IReadOnlyList<MediaMatch> media) =>
            media.Any(m => !m.Playing && m.CanToggle) && !media.Any(m => m.Playing) ||
            media.Any(m => m.Playing && _expectedMedia.ContainsKey(m.Key));
        return sessions
            .Where(s => Quiet(s) && looks[s.Id].Root is { } root && !sounding.Contains(root) && Resumable(looks[s.Id].Media))
            .GroupBy(s => looks[s.Id].Root)
            .Select(group => group.MaxBy(s => s.LastHeard)!.Id)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The Play or Pause action a row offers, and the media session that it controls.</summary>
    private static (SourceAction? Action, MediaKey? Key) Playback(SourceState state, IReadOnlyList<MediaMatch> media)
    {
        var playing = media.FirstOrDefault(m => m.Playing && m.CanToggle);
        var paused = media.FirstOrDefault(m => !m.Playing && m.CanToggle);
        if (state == SourceState.Paused) return paused is null ? (null, null) : (SourceAction.Play, paused.Key);
        if (playing is not null) return (SourceAction.Pause, playing.Key);
        // A muted source can still be resumed; it is heard once it is unmuted.
        return state == SourceState.Muted && paused is not null ? (SourceAction.Play, paused.Key) : (null, null);
    }

    // Prefer the most certain source: tabs the extension reports for this browser process, then the
    // media the app published to Windows, then the caption of its front window. A paused row shows
    // the paused media. Pending means the title worker has not looked at this process yet.
    private static (ContentTitle? Content, bool Pending) Content(
        AudioSource session, Look look, SourceState state, IReadOnlyList<BrowserPeer> peers)
    {
        if (session.IsSystemSound || session.ProcessId <= 0 || session.ProcessStartUtcTicks <= 0)
            return (null, false);
        if (look.Found is not { } found)
            return (null, true);
        // All profiles of a Chromium browser share one process, and each profile connects separately.
        // A muted tab is not heard through the session.
        var tabs = peers.Where(p => p.BrowserPid == found.RootPid && p.BrowserStartUtcTicks == found.RootStartTicks)
            .SelectMany(p => p.Tabs).Where(t => !t.Muted).OrderBy(t => t.Id).Select(t => t.Title).ToList();
        ContentTitle? Media(bool playing) =>
            look.Media.Where(m => m.Playing == playing).Select(m => m.Title).FirstOrDefault(t => t != null);
        return (state == SourceState.Paused
            ? Media(false) ?? TitleText.FromTabs(tabs) ?? found.Window
            : TitleText.FromTabs(tabs) ?? Media(true) ?? found.Window, false);
    }
}
