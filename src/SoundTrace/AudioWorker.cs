using System.Collections.Concurrent;
using SoundTrace.Audio;

namespace SoundTrace;

internal sealed record AudioReading(IReadOnlyList<AudioSource> Sources, string? Warning);

internal sealed class AudioWorker : IDisposable
{
    private sealed record MuteRequest(string Id, bool Muted, TaskCompletionSource<bool> Reply);
    private readonly BlockingCollection<MuteRequest> _requests = new();
    private readonly Thread _thread;
    private volatile AudioReading _reading = new([], null);
    public AudioReading Current => _reading;

    public AudioWorker()
    {
        _thread = new Thread(Poll) { IsBackground = true, Name = "SoundTrace Core Audio" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    /// <summary>Mutes or unmutes one session. Unmuting also restores a session set to zero volume.</summary>
    public Task<bool> SetMuteAsync(string id, bool muted)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try { _requests.Add(new(id, muted, done)); }
        catch (InvalidOperationException) { done.TrySetResult(false); }
        return done.Task;
    }

    private void Poll()
    {
        try
        {
            while (!_requests.IsCompleted)
            {
                try
                {
                    using var monitor = new AudioMonitor();
                    while (!_requests.IsCompleted)
                    {
                        _reading = new(monitor.Sample(), monitor.LastError);
                        if (_requests.TryTake(out var request, 90))
                        {
                            try { request.Reply.TrySetResult(monitor.TrySetMute(request.Id, request.Muted)); }
                            catch (Exception) { request.Reply.TrySetResult(false); }
                        }
                    }
                }
                catch (Exception)
                {
                    _reading = new([], "暂时无法读取 Windows 音频。正在重试…");
                    if (_requests.TryTake(out var request, 1000)) request.Reply.TrySetResult(false);
                }
            }
        }
        finally
        {
            while (_requests.TryTake(out var request)) request.Reply.TrySetResult(false);
        }
    }

    public void Dispose()
    {
        _requests.CompleteAdding();
        if (_thread.Join(TimeSpan.FromSeconds(2))) _requests.Dispose();
    }
}
