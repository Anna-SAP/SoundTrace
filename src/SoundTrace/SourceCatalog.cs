using SoundTrace.Audio;
using SoundTrace.Browser;
using SoundTrace.Titles;
using SoundTrace.UI;

namespace SoundTrace;

internal sealed record SourceItem(SourceRow Row, ProcessTarget? Process,
    string? SessionId = null, BrowserPeer? Peer = null, AudibleTab? Tab = null);

internal sealed class SourceCatalog
{
    private readonly Dictionary<(int, long), (ProcessTarget? Target, long Checked)> _processes = new();
    private readonly Dictionary<string, int> _connectionNumbers = new();
    private int _nextConnection;

    public List<SourceItem> Build(IReadOnlyList<AudioSource> sessions, IReadOnlyList<BrowserPeer> peers, TitleSnapshot titles)
    {
        long now = Environment.TickCount64;
        foreach (var key in _processes.Where(kv => now - kv.Value.Checked >= 3000).Select(kv => kv.Key).ToArray())
            _processes.Remove(key);
        foreach (string id in _connectionNumbers.Keys.Where(id => peers.All(p => p.ConnectionId != id)).ToArray())
            _connectionNumbers.Remove(id);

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
            foreach (var tab in peer.Tabs.OrderBy(t => t.Id))
            {
                List<SourceAction> actions = [SourceAction.FocusTab, SourceAction.MuteTab, SourceAction.CloseTab];
                if (process != null) actions.Add(SourceAction.EndProcess);
                var content = TitleText.FromTab(tab.Title);
                var row = new SourceRow($"tab:{peer.ConnectionId}:{tab.Id}:{tab.Token}", content.Short,
                    $"{context} · 标签 #{tab.Id}", "标签页", null, actions, content);
                result.Add(new(row, process, Peer: peer, Tab: tab));
            }
        }

        // The mixer can aggregate multiple profiles or helper processes in one session.
        // Keep its observations visible alongside extension data without inventing a mapping.
        foreach (var session in sessions.OrderBy(s => s.DisplayName).ThenBy(s => s.Id))
        {
            var process = session.IsSystemSound ? null : Target(session.ProcessId, session.ProcessStartUtcTicks);
            List<SourceAction> actions = [SourceAction.MuteSession];
            if (process?.HasWindow == true) actions.Add(SourceAction.CloseApp);
            if (process != null) actions.Add(SourceAction.EndProcess);
            var name = BrowserIdentity.BrandedName(session.ProcessName, session.DisplayName);
            string kind = session.IsSystemSound ? "系统" : name == null ? "应用" : "浏览器会话";
            string detail = session.EndpointName;
            if (session.ProcessId > 0 && !session.IsSystemSound) detail += $" · PID {session.ProcessId}";
            var (content, pending) = Content(session, peers, titles);
            var row = new SourceRow($"audio:{session.Id}:{session.ProcessId}:{session.ProcessStartUtcTicks}",
                name ?? session.DisplayName, detail, kind, session.Peak, actions, content, pending);
            result.Add(new(row, process, session.Id));
        }
        return result;
    }

    // Prefer the most certain source: tabs the extension reports for this browser process, then the
    // media the app published to Windows, then the caption of its front window.
    // Pending means the title worker has not looked at this process yet.
    private static (ContentTitle? Content, bool Pending) Content(
        AudioSource session, IReadOnlyList<BrowserPeer> peers, TitleSnapshot titles)
    {
        if (session.IsSystemSound || session.ProcessId <= 0 || session.ProcessStartUtcTicks <= 0)
            return (null, false);
        if (titles.Find(session.ProcessId, session.ProcessStartUtcTicks) is not { } found)
            return (null, true);
        // All profiles of a Chromium browser share one process, and each profile connects separately.
        var tabs = peers.Where(p => p.BrowserPid == found.RootPid && p.BrowserStartUtcTicks == found.RootStartTicks)
            .SelectMany(p => p.Tabs).OrderBy(t => t.Id).Select(t => t.Title).ToList();
        return (TitleText.FromTabs(tabs) ?? found.Media ?? found.Window, false);
    }
}
