using Windows.Foundation;
using Windows.Media.Control;

namespace SoundTrace.Titles;

/// <summary>A media session that an app published to the Windows media controls.</summary>
internal sealed record MediaInfo(string AppId, string Title, string Artist, bool IsCurrent);

/// <summary>
/// Reads the media sessions shown in the Windows media flyout. Browsers publish the playing
/// page's media here, so this works without the browser extension. Call from one thread.
/// </summary>
internal sealed class MediaSessions
{
    private static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(2);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private long _retryAt;

    /// <summary>Sessions that report that they are playing. Empty if the service is unavailable.</summary>
    internal IReadOnlyList<MediaInfo> ReadPlaying()
    {
        long now = Environment.TickCount64;
        if (_manager is null)
        {
            if (now < _retryAt) return [];
            try { _manager = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()); }
            catch (Exception) { _manager = null; } // For example on Windows editions without media features.
            if (_manager is null)
            {
                _retryAt = now + 30_000;
                return [];
            }
        }

        try
        {
            string? current = null;
            try { current = _manager.GetCurrentSession()?.SourceAppUserModelId; }
            catch (Exception) { }
            var playing = new List<MediaInfo>();
            foreach (var session in _manager.GetSessions())
            {
                try
                {
                    // A paused session can belong to a different page or track than the one making sound.
                    if (session.GetPlaybackInfo()?.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        continue;
                    string id = session.SourceAppUserModelId ?? "";
                    if (id.Length == 0 || Wait(session.TryGetMediaPropertiesAsync()) is not { } properties) continue;
                    playing.Add(new MediaInfo(id, properties.Title ?? "", properties.Artist ?? "", id == current));
                }
                catch (Exception) { } // The session ended while it was being read.
            }
            return playing;
        }
        catch (Exception)
        {
            // The media service restarted. Ask for a new manager shortly.
            _manager = null;
            _retryAt = now + 5_000;
            return [];
        }
    }

    private static T? Wait<T>(IAsyncOperation<T> operation) where T : class
    {
        var task = operation.AsTask();
        if (task.Wait(CallLimit)) return task.Result;
        try { operation.Cancel(); }
        catch (Exception) { }
        return null;
    }
}
