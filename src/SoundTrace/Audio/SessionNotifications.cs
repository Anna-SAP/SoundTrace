using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SoundTrace.Audio;

[ComVisible(true), Guid("641dd20b-4d41-49cc-aba3-174b9477bb08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioSessionNotification
{
    [PreserveSig] int OnSessionCreated(IntPtr newSession);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class SessionNotifications : IAudioSessionNotification
{
    private readonly Queue<IntPtr> _pending = new();
    private bool _closed;

    // Core Audio invokes this on an MTA thread. Keep one native reference until the
    // monitoring worker consumes it; no audio API calls or UI work in the callback.
    public int OnSessionCreated(IntPtr newSession)
    {
        if (newSession == IntPtr.Zero) return 0;
        lock (_pending)
        {
            if (_closed) return 0;
            Marshal.AddRef(newSession);
            _pending.Enqueue(newSession);
        }
        return 0;
    }

    internal bool TryTake(out IntPtr session)
    {
        lock (_pending) return _pending.TryDequeue(out session);
    }

    internal void Close()
    {
        lock (_pending) _closed = true;
        while (TryTake(out var session)) Marshal.Release(session);
    }
}
