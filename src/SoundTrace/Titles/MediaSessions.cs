using Windows.Foundation;
using Windows.Media.Control;

namespace SoundTrace.Titles;

/// <summary>Names one media session: its app's ID and the title it showed when it was read.</summary>
internal readonly record struct MediaKey(string AppId, string Title);

/// <summary>A media session that an app published to the Windows media controls.</summary>
/// <param name="Playing">Playing; otherwise paused. Stopped and closed sessions are not listed.</param>
/// <param name="CanToggle">The app accepts a pause request if playing, or a play request if paused.</param>
internal sealed record MediaInfo(string AppId, string Title, string Artist, bool IsCurrent, bool Playing, bool CanToggle)
{
    internal MediaKey Key => new(AppId, Title);
}

/// <summary>
/// Reads and controls the media sessions shown in the Windows media flyout. Browsers publish the
/// playing page's media here, so this works without the browser extension. Call from one thread.
/// </summary>
internal sealed class MediaSessions
{
    private static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(2);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private long _retryAt;

    /// <summary>Sessions that are playing or paused. Empty if the service is unavailable.</summary>
    internal IReadOnlyList<MediaInfo> Read()
    {
        long now = Environment.TickCount64;
        if (Manager(now) is not { } manager) return [];
        try
        {
            string? current = null;
            try { current = manager.GetCurrentSession()?.SourceAppUserModelId; }
            catch (Exception) { }
            var sessions = new List<MediaInfo>();
            foreach (var session in manager.GetSessions())
            {
                try
                {
                    var playback = session.GetPlaybackInfo();
                    bool playing = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    if (!playing && playback?.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                        continue;
                    string id = session.SourceAppUserModelId ?? "";
                    if (id.Length == 0 || Wait(session.TryGetMediaPropertiesAsync()) is not { } properties) continue;
                    var controls = playback!.Controls;
                    bool canToggle = controls is not null &&
                        (controls.IsPlayPauseToggleEnabled || (playing ? controls.IsPauseEnabled : controls.IsPlayEnabled));
                    sessions.Add(new MediaInfo(id, properties.Title ?? "", properties.Artist ?? "", id == current, playing, canToggle));
                }
                catch (Exception) { } // The session ended while it was being read.
            }
            return sessions;
        }
        catch (Exception)
        {
            Reset(now);
            return [];
        }
    }

    /// <summary>
    /// Asks the app that owns a session to play or pause. True if the app accepted the request or
    /// is already in that state. The app changes its state shortly after.
    /// </summary>
    internal bool Control(MediaKey key, bool play)
    {
        long now = Environment.TickCount64;
        if (Manager(now) is not { } manager) return false;
        var wanted = play ? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
            : GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused;
        var from = play ? GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused
            : GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        try
        {
            var candidates = manager.GetSessions().Where(s => s.SourceAppUserModelId == key.AppId)
                .Select(s => (Session: s, Playback: s.GetPlaybackInfo())).Where(c => c.Playback is not null).ToList();
            // An app can publish several sessions under one ID. Prefer the one showing the same title.
            var chosen = candidates.Count == 1 ? candidates[0] :
                candidates.FirstOrDefault(c => Wait(c.Session.TryGetMediaPropertiesAsync())?.Title == key.Title);
            if (chosen.Session is null) chosen = candidates.FirstOrDefault(c => c.Playback.PlaybackStatus == from);
            if (chosen.Session is null) return false;
            var status = chosen.Playback.PlaybackStatus;
            if (status == wanted) return true;
            var controls = chosen.Playback.Controls;
            IAsyncOperation<bool>? request =
                play && controls.IsPlayEnabled ? chosen.Session.TryPlayAsync() :
                !play && controls.IsPauseEnabled ? chosen.Session.TryPauseAsync() :
                // A toggle would do the opposite of what was asked in any other state.
                status == from && controls.IsPlayPauseToggleEnabled ? chosen.Session.TryTogglePlayPauseAsync() : null;
            return request is not null && Accepted(request);
        }
        catch (Exception)
        {
            Reset(now);
            return false;
        }
    }

    private GlobalSystemMediaTransportControlsSessionManager? Manager(long now)
    {
        if (_manager is null && now >= _retryAt)
        {
            try { _manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()); }
            catch (Exception) { _manager = null; } // For example on Windows editions without media features.
            if (_manager is null) _retryAt = now + 30_000;
        }
        return _manager;
    }

    // The media service restarted. Ask for a new manager shortly.
    private void Reset(long now)
    {
        _manager = null;
        _retryAt = now + 5_000;
    }

    private static T? Wait<T>(IAsyncOperation<T> operation) where T : class
    {
        var task = operation.AsTask();
        if (task.Wait(CallLimit)) return task.Result;
        try { operation.Cancel(); }
        catch (Exception) { }
        return null;
    }

    private static bool Accepted(IAsyncOperation<bool> operation)
    {
        var task = operation.AsTask();
        if (task.Wait(CallLimit)) return task.Result;
        try { operation.Cancel(); }
        catch (Exception) { }
        return false;
    }
}
