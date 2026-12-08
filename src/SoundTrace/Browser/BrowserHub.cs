using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace SoundTrace.Browser;

/// <param name="Muted">Muted in the browser. Older extensions never report it.</param>
/// <param name="Audible">
/// Playing, even if muted. Otherwise the tab played earlier on the same page and went quiet, for
/// example because its media is paused. Older extensions report audible tabs only.
/// </param>
public sealed record AudibleTab(int Id, string Token, string Title, bool Muted = false, bool Audible = true);
public sealed record BrowserPeer(string ConnectionId, string BrowserName, int? BrowserPid,
    long? BrowserStartUtcTicks, IReadOnlyList<AudibleTab> Tabs);

/// <summary>One connection per extension port. Tab IDs have meaning only inside their own port.</summary>
public sealed class BrowserHub : IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentDictionary<string, Peer> peers = new();
    private readonly Task listener;
    private int disposed;

    public BrowserHub() => listener = Task.Run(AcceptLoopAsync);

    public IReadOnlyList<BrowserPeer> GetPeers() => peers.Values
        .Select(peer => peer.Snapshot)
        .OfType<BrowserPeer>()
        .ToArray();

    /// <param name="audible">Whether the row the user acted on showed the tab as playing.</param>
    public Task<string?> ExecuteAsync(string connectionId, int tabId, string token, string action, bool audible = true)
    {
        if (action is not ("close" or "mute" or "unmute" or "focus"))
            return Task.FromResult<string?>("无法识别这项操作。");
        return peers.TryGetValue(connectionId, out var peer)
            ? peer.ExecuteAsync(tabId, token, action, audible)
            : Task.FromResult<string?>("浏览器连接已断开，请重新选择来源。");
    }

    private async Task AcceptLoopAsync()
    {
        var cancellation = lifetime.Token;
        string name = NativeHost.PipeName;
        while (!cancellation.IsCancellationRequested)
        {
            NamedPipeServerStream? waiting = null;
            try
            {
                waiting = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await waiting.WaitForConnectionAsync(cancellation).ConfigureAwait(false);
                var connected = waiting;
                waiting = null;
                _ = Task.Run(() => ServeAsync(connected, cancellation));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                try { await Task.Delay(750, cancellation).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            finally { waiting?.Dispose(); }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken cancellation)
    {
        using (pipe)
        {
            BrowserIdentity? identity = BrowserIdentity.FromNativeHost(pipe);
            if (identity is null || cancellation.IsCancellationRequested)
                return;
            var peer = new Peer(pipe, identity);
            using var stopPeer = cancellation.Register(peer.Disconnect);
            peers[peer.Id] = peer;
            try { await peer.ReadLoopAsync().ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException
                or InvalidDataException or JsonException or ObjectDisposedException) { }
            finally
            {
                peers.TryRemove(peer.Id, out _);
                peer.Disconnect();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
        {
            lifetime.Cancel();
            _ = listener.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
        }
    }

    private sealed class Peer(NamedPipeServerStream pipe, BrowserIdentity identity)
    {
        internal string Id { get; } = Guid.NewGuid().ToString("N");
        private readonly CancellationTokenSource disconnected = new();
        private readonly SemaphoreSlim writeGate = new(1);
        private readonly ConcurrentDictionary<string, TaskCompletionSource<string?>> pending = new();
        private BrowserPeer? snapshot;

        internal BrowserPeer? Snapshot => Volatile.Read(ref snapshot);

        internal async Task ReadLoopAsync()
        {
            while (await NativeFrame.ReadAsync(pipe, disconnected.Token).ConfigureAwait(false) is { } message)
            {
                using var json = JsonDocument.Parse(message);
                var root = json.RootElement;
                switch (ReadString(root, "type"))
                {
                    case "snapshot":
                        AcceptSnapshot(root);
                        break;
                    case "result":
                        if (ReadString(root, "requestId") is { } id && pending.TryGetValue(id, out var completion))
                        {
                            bool ok = root.TryGetProperty("ok", out var value) && value.ValueKind == JsonValueKind.True;
                            completion.TrySetResult(ok ? null : DisplayText(ReadString(root, "error"), "浏览器未能完成这项操作。"));
                        }
                        break;
                }
            }
        }

        private void AcceptSnapshot(JsonElement root)
        {
            if (!root.TryGetProperty("tabs", out var tabs) || tabs.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Missing tabs array.");
            var list = new List<AudibleTab>();
            var ids = new HashSet<int>();
            foreach (var tab in tabs.EnumerateArray())
            {
                string? token = ReadString(tab, "token");
                if (token is not { Length: > 0 and <= 128 } || !tab.TryGetProperty("id", out var idJson)
                    || idJson.ValueKind != JsonValueKind.Number || !idJson.TryGetInt32(out int id)
                    || id < 0 || !ids.Add(id))
                    continue;
                bool muted = tab.TryGetProperty("muted", out var mutedJson) && mutedJson.ValueKind == JsonValueKind.True;
                bool audible = !tab.TryGetProperty("audible", out var audibleJson) || audibleJson.ValueKind != JsonValueKind.False;
                list.Add(new AudibleTab(id, token, DisplayText(ReadString(tab, "title"), "未命名标签页"), muted, audible));
            }
            string? claimed = ReadString(root, "browser");
            // Many derivatives include Chrome in their user agent. Use the generic
            // engine name when neither the executable nor the browser identifies a brand.
            string browserName = identity.Name switch
            {
                null or "Chromium" when claimed is "Edge" or "Comet" => claimed,
                null when claimed == "Firefox" => "Firefox",
                null when claimed is "Chrome" or "Chromium" => "Chromium",
                _ => identity.Name ?? "浏览器"
            };
            Volatile.Write(ref snapshot, new BrowserPeer(Id, browserName, identity.Pid,
                identity.StartUtcTicks, list.AsReadOnly()));
        }

        internal async Task<string?> ExecuteAsync(int tabId, string token, string action, bool audible)
        {
            if (Snapshot?.Tabs.Any(tab => tab.Id == tabId && tab.Token == token) != true)
                return "标签页已停止发声或发生变化，请重新选择。";
            string requestId = Guid.NewGuid().ToString("N");
            var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending[requestId] = completion;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(disconnected.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                // The extension refuses to close or mute a tab whose playing state changed since then.
                byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new { type = "command", requestId, tabId, token, action, audible });
                await writeGate.WaitAsync(timeout.Token).ConfigureAwait(false);
                try
                {
                    await NativeFrame.WriteAsync(pipe, payload, timeout.Token).ConfigureAwait(false);
                }
                catch
                {
                    // A partially written frame cannot be reused safely.
                    pipe.Dispose();
                    throw;
                }
                finally { writeGate.Release(); }
                return await completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return disconnected.IsCancellationRequested ? "浏览器连接已断开。" : "浏览器尚未确认结果，请查看最新来源。";
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                return "浏览器连接已断开。";
            }
            finally { pending.TryRemove(requestId, out _); }
        }

        internal void Disconnect()
        {
            // Cancel any action that raced with removal from the outer dictionary.
            disconnected.Cancel();
        }

        private static string? ReadString(JsonElement element, string property)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value)
                || value.ValueKind != JsonValueKind.String)
                return null;
            // A title can contain an unmatched surrogate, for example when truncated by the browser.
            try { return value.GetString(); }
            catch (InvalidOperationException) { return null; }
        }

        private static string DisplayText(string? text, string fallback)
        {
            if (string.IsNullOrWhiteSpace(text))
                return fallback;
            string cleaned = new string(text.Take(512).Where(ch => !char.IsControl(ch)).ToArray()).Trim();
            if (cleaned.Length > 0 && char.IsHighSurrogate(cleaned[^1]))
                cleaned = cleaned[..^1];
            return cleaned.Length > 0 ? cleaned : fallback;
        }
    }
}
