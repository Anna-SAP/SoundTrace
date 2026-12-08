using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace SoundTrace.Audio;

public enum AudioState
{
    /// <summary>Made sound within the last second.</summary>
    Audible,
    /// <summary>Made sound earlier in this run, or was listed as muted, and is quiet now.</summary>
    Silent,
    /// <summary>Muted, or set to zero volume, after it made sound in this run.</summary>
    Muted
}

/// <param name="LastHeard">Environment.TickCount64 when the session last made sound; 0 if never.</param>
/// <param name="ZeroVolume">Silenced by a zero session volume rather than by its mute switch.</param>
public sealed record AudioSource(string Id, int ProcessId, long ProcessStartUtcTicks,
    string ProcessName, string DisplayName, string EndpointName, float Peak, bool IsSystemSound,
    AudioState State = AudioState.Audible, long LastHeard = 0, bool ZeroVolume = false);

/// <summary>Call Sample, TryMute and Dispose serially from an MTA worker.</summary>
public sealed class AudioMonitor : IDisposable
{
    private readonly Dictionary<string, RenderEndpoint> _endpoints = new(StringComparer.Ordinal);
    private IMMDeviceEnumerator? _devices;
    private long _nextDeviceScan;
    private string? _inventoryError;
    private bool _disposed;

    public string? LastError { get; private set; }

    public IReadOnlyList<AudioSource> Sample()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long now = Environment.TickCount64;
        if (now >= _nextDeviceScan)
        {
            _nextDeviceScan = now + 1200;
            _inventoryError = null;
            try
            {
                _devices ??= (IMMDeviceEnumerator)new MMDeviceEnumerator();
                RefreshEndpoints();
            }
            catch (Exception e) when (IsAudioError(e))
            {
                _inventoryError = $"暂时无法枚举播放设备（0x{e.HResult:X8}）";
                CoreAudioInterop.Release(_devices);
                _devices = null;
            }
        }

        var sources = new List<AudioSource>();
        LastError = _inventoryError;
        foreach (var pair in _endpoints.ToArray())
        {
            try
            {
                pair.Value.Sample(now, sources);
                LastError ??= pair.Value.LastError;
            }
            catch (Exception e) when (IsAudioError(e))
            {
                _inventoryError ??= $"{pair.Value.Name} 暂时无法读取（0x{e.HResult:X8}）";
                LastError ??= _inventoryError;
                pair.Value.Dispose();
                _endpoints.Remove(pair.Key);
            }
        }
        return sources;
    }

    public bool TryMute(string sessionId) => TrySetMute(sessionId, true);

    /// <summary>Unmuting also restores a session whose volume was set to zero.</summary>
    internal bool TrySetMute(string sessionId, bool muted)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            foreach (var endpoint in _endpoints.Values)
                if (endpoint.TrySetMute(sessionId, muted)) return true;
        }
        catch (Exception e) when (IsAudioError(e)) { }
        return false;
    }

    private void RefreshEndpoints()
    {
        IMMDeviceCollection? devices = null;
        var present = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            CoreAudioInterop.Check(_devices!.EnumAudioEndpoints(0, 1, out devices)); // eRender, DEVICE_STATE_ACTIVE
            CoreAudioInterop.Check(devices.GetCount(out uint count));
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                try
                {
                    CoreAudioInterop.Check(devices.Item(i, out device));
                    CoreAudioInterop.Check(device.GetId(out string id));
                    present.Add(id);
                    if (!_endpoints.ContainsKey(id))
                        _endpoints.Add(id, new RenderEndpoint(device, id));
                }
                catch (Exception e) when (IsAudioError(e))
                {
                    _inventoryError ??= $"部分播放设备暂时无法读取（0x{e.HResult:X8}）";
                }
                finally { CoreAudioInterop.Release(device); }
            }
        }
        finally { CoreAudioInterop.Release(devices); }

        foreach (string gone in _endpoints.Keys.Where(id => !present.Contains(id)).ToArray())
        {
            _endpoints[gone].Dispose();
            _endpoints.Remove(gone);
        }
    }

    internal static bool IsAudioError(Exception e) => e is
        ExternalException or InvalidCastException or InvalidOperationException or
        ArgumentException or UnauthorizedAccessException or IOException or NotSupportedException;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var endpoint in _endpoints.Values) endpoint.Dispose();
        _endpoints.Clear();
        CoreAudioInterop.Release(_devices);
        _devices = null;
    }
}

internal sealed class RenderEndpoint : IDisposable
{
    private readonly string _deviceId;
    private readonly SessionNotifications _notifications = new();
    private readonly Dictionary<string, MeteredSession> _sessions = new(StringComparer.Ordinal);
    private IAudioSessionManager2? _manager;
    private IAudioEndpointVolume? _volume;
    private bool _registered;
    private string? _notificationWarning;
    private long _nextRescan;

    internal string Name { get; }
    internal string? LastError { get; private set; }

    internal RenderEndpoint(IMMDevice device, string id)
    {
        _deviceId = id;
        Name = ReadName(device);
        try
        {
            // Some virtual render endpoints expose no endpoint-volume control.
            if (device.Activate(CoreAudioInterop.EndpointVolumeId, CoreAudioInterop.ClsctxAll,
                    IntPtr.Zero, out var volume) >= 0)
                _volume = (IAudioEndpointVolume)volume;

            CoreAudioInterop.Check(device.Activate(CoreAudioInterop.ManagerId, CoreAudioInterop.ClsctxAll,
                IntPtr.Zero, out var manager));
            _manager = (IAudioSessionManager2)manager;
            // A provider that declines notifications can still offer session snapshots.
            int subscription = _manager.RegisterSessionNotification(_notifications);
            _registered = subscription >= 0;
            if (!_registered) _notificationWarning = $"{Name} 正在轮询新会话（0x{subscription:X8}）";
            RefreshSessions(); // GetCount enables new-session notifications.
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static string ReadName(IMMDevice device)
    {
        IPropertyStore? store = null;
        PropVariant value = default;
        try
        {
            if (device.OpenPropertyStore(0, out store) >= 0 &&
                store.GetValue(CoreAudioInterop.FriendlyNameKey, out value) >= 0 && value.Type == 31 &&
                Marshal.PtrToStringUni(value.Pointer) is { Length: > 0 } name)
                return name;
            return "播放设备";
        }
        finally
        {
            CoreAudioInterop.PropVariantClear(ref value);
            CoreAudioInterop.Release(store);
        }
    }

    private void RefreshSessions()
    {
        IAudioSessionEnumerator? sessions = null;
        try
        {
            CoreAudioInterop.Check(_manager!.GetSessionEnumerator(out sessions));
            CoreAudioInterop.Check(sessions.GetCount(out int count));
            for (int i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out object control) >= 0)
                    AdoptControl(control);
            }
            _nextRescan = Environment.TickCount64 + (_registered ? 5000 : 400);
        }
        finally { CoreAudioInterop.Release(sessions); }
    }

    // Consumes exactly one RCW reference, including for duplicates, expired sessions and failures.
    private void AdoptControl(object native)
    {
        bool retained = false;
        try
        {
            var control = (IAudioSessionControl2)native;
            CoreAudioInterop.Check(control.GetState(out int state));
            if (state == 2) return; // AudioSessionStateExpired
            CoreAudioInterop.Check(control.GetSessionInstanceIdentifier(out string instance));
            string id = _deviceId + "/" + instance;
            if (_sessions.ContainsKey(id)) return;
            _sessions.Add(id, new MeteredSession(id, Name, control));
            retained = true;
        }
        catch (Exception e) when (AudioMonitor.IsAudioError(e))
        {
            LastError ??= $"{Name} 有无法读取的会话（0x{e.HResult:X8}）";
        }
        finally { if (!retained) CoreAudioInterop.Release(native); }
    }

    internal void Sample(long now, List<AudioSource> results)
    {
        if (now >= _nextRescan)
        {
            LastError = null;
            RefreshSessions();
        }
        while (_notifications.TryTake(out var pointer))
        {
            try { AdoptControl(Marshal.GetObjectForIUnknown(pointer)); }
            finally { Marshal.Release(pointer); }
        }

        LastError ??= _notificationWarning;
        if (_sessions.Count == 0) return;
        bool silent = false;
        if (_volume is not null)
        {
            CoreAudioInterop.Check(_volume.GetMute(out silent));
            if (!silent && _volume.GetMasterVolumeLevelScalar(out float level) >= 0)
                silent = level <= 0;
        }

        foreach (var (id, session) in _sessions.ToArray())
        {
            try
            {
                if (session.Sample(now, silent, results)) continue;
            }
            catch (Exception e) when (AudioMonitor.IsAudioError(e))
            {
                LastError ??= $"{Name} 有无法读取的会话（0x{e.HResult:X8}）";
            }
            session.Dispose();
            _sessions.Remove(id);
        }
    }

    internal bool TrySetMute(string id, bool muted) =>
        _sessions.TryGetValue(id, out var session) && session.TrySetMute(muted);

    public void Dispose()
    {
        _notifications.Close();
        if (_registered)
        {
            _manager!.UnregisterSessionNotification(_notifications);
            _registered = false;
        }
        foreach (var session in _sessions.Values) session.Dispose();
        _sessions.Clear();
        CoreAudioInterop.Release(_manager);
        CoreAudioInterop.Release(_volume);
        _manager = null;
        _volume = null;
    }
}

internal sealed class MeteredSession : IDisposable
{
    private readonly string _id, _endpointName;
    private readonly IAudioSessionControl2 _control;
    private readonly IAudioMeterInformation _meter;
    private readonly ISimpleAudioVolume? _volume;
    private AudioSource? _source;
    private long _lastSignal, _lastHeard, _lastMutedSignal, _nextVolumeCheck;
    private bool _muted, _zeroVolume;

    internal MeteredSession(string id, string endpointName, IAudioSessionControl2 control)
    {
        _id = id;
        _endpointName = endpointName;
        _control = control;
        _meter = (IAudioMeterInformation)control;
        _volume = control as ISimpleAudioVolume;
    }

    internal bool Sample(long now, bool endpointSilent, List<AudioSource> results)
    {
        CoreAudioInterop.Check(_control.GetState(out int state));
        if (state == 2) return false;
        if (endpointSilent)
        {
            _lastSignal = 0;
            return true;
        }
        bool active = state == 1;
        float peak = 0;
        if (active) CoreAudioInterop.Check(_meter.GetPeakValue(out peak));
        bool sounding = peak > 0 && float.IsFinite(peak);
        // An idle stream or a session seen before can be muted at any time. Check those twice a
        // second, and a sounding one on every sample so that a mute hides its level at once.
        if (_volume is not null && (active || _source is not null) && (sounding || now >= _nextVolumeCheck))
        {
            CoreAudioInterop.Check(_volume.GetMute(out _muted));
            CoreAudioInterop.Check(_volume.GetMasterVolume(out float volume));
            _zeroVolume = volume <= 0;
            _nextVolumeCheck = now + 500;
        }
        if (_volume is not null && (_muted || _zeroVolume))
        {
            _lastSignal = 0;
            if (sounding) _lastMutedSignal = now;
            // Keep listing a session that was heard in this run and then muted, so that it can be
            // unmuted from the panel. One muted from the start, such as system sounds set to zero,
            // is listed only while Windows reports a level for it, so it does not stay forever.
            if (_lastHeard != 0 || _lastMutedSignal != 0 && now - _lastMutedSignal <= 950)
            {
                _source ??= Describe();
                results.Add(_source with
                {
                    Peak = 0, State = AudioState.Muted, LastHeard = _lastHeard, ZeroVolume = !_muted
                });
            }
            return true;
        }
        if (sounding)
        {
            _source ??= Describe();
            _lastSignal = _lastHeard = now;
        }
        // Keep short pauses between words from making the row disappear.
        if (_source is not null && _lastSignal != 0 && now - _lastSignal <= 950)
            results.Add(_source with { Peak = Math.Clamp(peak, 0f, 1f), LastHeard = _lastHeard });
        else
        {
            _lastSignal = 0;
            // The panel lists a quiet session only while its app's media is paused.
            if (_source is not null)
                results.Add(_source with { Peak = 0, State = AudioState.Silent, LastHeard = _lastHeard });
        }
        return true;
    }

    private AudioSource Describe()
    {
        bool system = _control.IsSystemSoundsSession() == 0; // S_FALSE means a regular application.
        int hr = _control.GetProcessId(out uint nativePid);
        // AUDCLNT_S_NO_SINGLE_PROCESS returns the creator's PID for a cross-process session.
        // That PID is not a unique owner and must never be used for a destructive action.
        int pid = !system && hr == 0 && nativePid <= int.MaxValue ? (int)nativePid : 0;
        string name = "", description = "";
        long started = 0;
        if (pid > 0)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                name = process.ProcessName;
                started = process.StartTime.ToUniversalTime().Ticks;
                description = process.MainModule?.FileVersionInfo.FileDescription ?? "";
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or
                ArgumentException or UnauthorizedAccessException or IOException or NotSupportedException) { }
        }

        if (system) description = "Windows 系统声音";
        else if (string.IsNullOrWhiteSpace(description))
        {
            if (_control.GetDisplayName(out string displayName) == 0 &&
                !string.IsNullOrWhiteSpace(displayName) && !displayName.StartsWith('@'))
                description = displayName;
            else if (!string.IsNullOrWhiteSpace(name)) description = name;
            else description = pid > 0 ? $"应用（PID {pid}）" : "共享或未知音频会话";
        }
        return new AudioSource(_id, pid, started, name, description, _endpointName, 0, system);
    }

    internal bool TrySetMute(bool muted)
    {
        if (_volume is null || _volume.SetMute(muted, IntPtr.Zero) < 0) return false;
        // The mixer shows a session at zero volume as silent as a muted one. Unmuting restores
        // the default level, which follows the device volume.
        if (!muted && _volume.GetMasterVolume(out float level) >= 0 && level <= 0 &&
            _volume.SetMasterVolume(1f, IntPtr.Zero) < 0)
            return false;
        _lastSignal = 0;
        _nextVolumeCheck = 0; // Report the new state on the next sample.
        return true;
    }

    // Control, meter and volume are interfaces on the *same* session RCW.
    public void Dispose() => CoreAudioInterop.Release(_control);
}
