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
    private enum Change { Mute, Unmute, Pause, Play }

    /// <summary>A request from the panel that succeeded but that the source may not report yet.</summary>
    private sealed record Expectation(Change Change, MediaKey? Media, long Since);

    // A row shows the result of its request at least this long, so that it and keyboard focus stay
    // in place while the mixer, the browser and Windows media controls catch up.
    private const long ExpectAtLeast = 2500;
    // An app that never reports the change is shown as it is after this long.
    private const long ExpectAtMost = 8000;
    private readonly Dictionary<(int, long), (ProcessTarget? Target, long Checked)> _processes = new();
    private readonly Dictionary<string, int> _connectionNumbers = new();
    private readonly Dictionary<string, Expectation> _expected = new(StringComparer.Ordinal);
    private Dictionary<MediaKey, bool> _expectedMedia = new();
    private int _nextConnection;

    /// <summary>Called after a mute, unmute, pause or play request for a row succeeded.</summary>
    public void Expect(string rowId, SourceAction action, MediaKey? media)
    {
        Change? change = action switch
        {
            SourceAction.MuteSession or SourceAction.MuteTab => Change.Mute,
            SourceAction.UnmuteSession or SourceAction.UnmuteTab => Change.Unmute,
            SourceAction.Pause => Change.Pause,
            SourceAction.Play => Change.Play,
            _ => null
        };
        if (change is { } value) _expected[rowId] = new(value, media, Environment.TickCount64);
    }

    public List<SourceItem> Build(IReadOnlyList<AudioSource> sessions, IReadOnlyList<BrowserPeer> peers, TitleSnapshot titles)
    {
        long now = Environment.TickCount64;
        foreach (var key in _processes.Where(kv => now - kv.Value.Checked >= 3000).Select(kv => kv.Key).ToArray())
            _processes.Remove(key);
        foreach (string id in _connectionNumbers.Keys.Where(id => peers.All(p => p.ConnectionId != id)).ToArray())
            _connectionNumbers.Remove(id);
        // A pause ends once Windows no longer reports the media playing. A play ends once its row is
        // heard again, below, so that buffering does not drop the row.
        foreach (var (id, expected) in _expected.ToArray())
        {
            long age = now - expected.Since;
            if (age >= ExpectAtMost || age >= ExpectAtLeast && expected.Change switch
                {
                    Change.Pause => expected.Media is not { } media || !titles.IsPlaying(media),
                    Change.Play => false,
                    _ => true
                })
                _expected.Remove(id);
        }
        _expectedMedia = new Dictionary<MediaKey, bool>();
        foreach (var expected in _expected.Values.OrderBy(e => e.Since))
            if (expected.Media is { } media && expected.Change is Change.Pause or Change.Play)
                _expectedMedia[media] = expected.Change == Change.Play;

        ProcessTarget? Target(int pid, long start)
        {
            if (pid <= 0 || start <= 0) return null;
            if (!_processes.TryGetValue((pid, start), out var value))
                _processes[(pid, start)] = value = (ProcessTarget.Inspect(pid, start), now);
            return value.Target;
        }

        List<SourceItem> result = [];
        // Media that a tab row already shows. The browser's session row does not repeat it as paused.
        var claimed = new HashSet<MediaKey>();
        foreach (var peer in peers.OrderBy(p => p.BrowserName).ThenBy(p => p.ConnectionId))
        {
            if (!_connectionNumbers.TryGetValue(peer.ConnectionId, out var number))
                _connectionNumbers[peer.ConnectionId] = number = ++_nextConnection;
            string context = peers.Count(p => p.BrowserName == peer.BrowserName) > 1
                ? $"{peer.BrowserName} · 连接 {number}" : peer.BrowserName;
            if (peer.Tabs.Count == 0) continue;
            var process = Target(peer.BrowserPid ?? 0, peer.BrowserStartUtcTicks ?? 0);
            var browserMedia = Adjust(titles.FindRoot(peer.BrowserPid ?? 0, peer.BrowserStartUtcTicks ?? 0)?.Media ?? []);
            foreach (var tab in peer.Tabs.OrderBy(t => t.Id))
            {
                string id = $"tab:{peer.ConnectionId}:{tab.Id}:{tab.Token}";
                // The browser publishes the playing page's media to Windows. Find this tab's by its title.
                var media = browserMedia.Where(m => TitleText.SameContent(m.RawTitle, tab.Title)).ToList();
                var change = Expected(id, heard: tab.Audible, titles);
                // A browser reports a tab as audible for a few seconds after its media paused.
                bool paused = media.Any(m => !m.Playing && m.CanToggle) && !media.Any(m => m.Playing);
                // The extension keeps reporting a tab that went quiet. Show it while its media is paused.
                if (!tab.Audible && !paused && change is null) continue;
                bool muted = change == Change.Mute || tab.Muted && change != Change.Unmute;
                var state = muted ? SourceState.Muted :
                    change == Change.Pause ? SourceState.Paused :
                    change == Change.Play ? SourceState.Playing :
                    paused ? SourceState.Paused : SourceState.Playing;
                var (playback, key) = Playback(state, media);
                claimed.UnionWith(media.Select(m => m.Key));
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
        var waiting = Waiting(sessions, looks, claimed);
        foreach (var session in sessions.OrderBy(s => s.DisplayName).ThenBy(s => s.Id))
        {
            string id = RowId(session);
            var look = looks[session.Id];
            var change = Expected(id, heard: session.State == AudioState.Audible, titles);
            SourceState state;
            if (change == Change.Mute || session.State == AudioState.Muted && change != Change.Unmute)
                state = SourceState.Muted;
            else if (change == Change.Pause) state = SourceState.Paused;
            else if (change == Change.Play) state = SourceState.Playing;
            // Audible sound wins over paused media: a browser can make sound in one page while the
            // media it shows Windows is paused.
            else if (session.State == AudioState.Audible) state = SourceState.Playing;
            else if (waiting.Contains(session.Id)) state = SourceState.Paused;
            else if (change == Change.Unmute) state = SourceState.Playing; // Just unmuted; its app may be quiet now.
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
            var (content, pending) = Content(session, look, state, key, peers);
            float? peak = state == SourceState.Playing && session.State == AudioState.Audible ? session.Peak : null;
            var row = new SourceRow(id, name ?? session.DisplayName, detail, kind, peak, actions, content, pending,
                state, SourceRow.QuickFor(state, tab: false, playback));
            result.Add(new(row, process, session.Id, Media: key));
        }
        return result;
    }

    private static string RowId(AudioSource session) =>
        $"audio:{session.Id}:{session.ProcessId}:{session.ProcessStartUtcTicks}";

    /// <summary>The pending request for a row. A play request ends once the row is heard and Windows agrees.</summary>
    private Change? Expected(string rowId, bool heard, TitleSnapshot titles)
    {
        if (!_expected.TryGetValue(rowId, out var expected)) return null;
        if (expected.Change == Change.Play && heard && (expected.Media is not { } key || titles.IsPlaying(key)))
        {
            _expected.Remove(rowId);
            return null;
        }
        return expected.Change;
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
        _expectedMedia.TryGetValue(m.Key, out var playing) ? m with { Playing = playing, CanToggle = true } : m).ToList();

    /// <summary>
    /// Quiet sessions that stay listed as paused: for each app that is not making sound and whose
    /// media is paused, the session that played last. Media that a tab row shows is left to it.
    /// </summary>
    private HashSet<string> Waiting(IReadOnlyList<AudioSource> sessions, Dictionary<string, Look> looks,
        HashSet<MediaKey> claimed)
    {
        var sounding = new HashSet<(int, long)>();
        foreach (var s in sessions)
            if (s.State == AudioState.Audible && looks[s.Id].Root is { } root) sounding.Add(root);
        bool Paused(IReadOnlyList<MediaMatch> media) =>
            media.Any(m => !m.Playing && m.CanToggle && !claimed.Contains(m.Key)) && !media.Any(m => m.Playing);
        // A muted session shows as muted, unless it was just unmuted.
        bool Quiet(AudioSource s) => s.State == AudioState.Silent || s.State == AudioState.Muted &&
            _expected.TryGetValue(RowId(s), out var expected) && expected.Change == Change.Unmute;
        return sessions
            .Where(s => Quiet(s) && looks[s.Id].Root is { } root && !sounding.Contains(root) && Paused(looks[s.Id].Media))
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
    // the media its Play button resumes. Pending means the title worker has not looked at this process yet.
    private static (ContentTitle? Content, bool Pending) Content(
        AudioSource session, Look look, SourceState state, MediaKey? control, IReadOnlyList<BrowserPeer> peers)
    {
        if (session.IsSystemSound || session.ProcessId <= 0 || session.ProcessStartUtcTicks <= 0)
            return (null, false);
        if (look.Found is not { } found)
            return (null, true);
        // All profiles of a Chromium browser share one process, and each profile connects separately.
        // A muted or quiet tab is not heard through the session.
        var tabs = peers.Where(p => p.BrowserPid == found.RootPid && p.BrowserStartUtcTicks == found.RootStartTicks)
            .SelectMany(p => p.Tabs).Where(t => t.Audible && !t.Muted).OrderBy(t => t.Id).Select(t => t.Title).ToList();
        ContentTitle? Media(bool playing) =>
            look.Media.Where(m => m.Playing == playing).Select(m => m.Title).FirstOrDefault(t => t != null);
        return (state == SourceState.Paused
            ? look.Media.FirstOrDefault(m => m.Key == control)?.Title ?? Media(false) ?? TitleText.FromTabs(tabs) ?? found.Window
            : TitleText.FromTabs(tabs) ?? Media(true) ?? found.Window, false);
    }
}
