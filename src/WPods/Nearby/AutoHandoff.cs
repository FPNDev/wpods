using System.Collections.Concurrent;
using System.Diagnostics;
using WPods.Audio;
using WPods.Core;
using Timer = System.Threading.Timer;

namespace WPods.Nearby;

/// <summary>
/// Mac-like automatic handoff (off by default): when this PC plays sound while the last used pair is worn on another
/// device, asks for a normal connect; when a pair it took has been unused for <see cref="ReleaseAfterMs"/>, asks for a
/// normal disconnect, and the other device can connect them again. A pair the user connected is never released.
/// Only real sound counts (<see cref="PlaybackMeter"/>), and nothing moves during a call on either device.
/// After the user disconnects the pair or switches the output away, or another device takes the pair, nothing is taken
/// until a minimum time has passed and the PC has gone quiet: the same playback never pulls the pair back.
/// All state belongs to the timer callback; other threads only queue events. The request events are raised on it too.
/// </summary>
public sealed class AutoHandoff : IDisposable
{
    private const int TickMs = 250;
    private const int SlowTickMs = 1000;
    // This much sound, with no silence of QuietMs in between: longer than a notification.
    private const int TakeAfterMs = 1500;
    private const int QuietMs = 500;
    private const int ReleaseAfterMs = 60_000;
    // A hold ends after its minimum time, once the PC has been quiet for this long.
    private const int HoldQuietMs = 3000;
    private const int UserHoldMs = 60_000;
    private const int MovedHoldMs = 10_000;
    private const int FailedHoldMs = 30_000;
    // Longer than the connect itself takes at most, both of its waits included.
    private const int TakeTimeoutMs = 25_000;
    private const int ReleaseTimeoutMs = 10_000;
    // Looking for an app that records takes about 10 ms, so a call is checked again only this often.
    private const int CallRecheckMs = 1000;
    // The timer did not run for this long: the PC slept.
    private const int SleptMs = 10_000;

    private enum EventKind
    {
        Attached,
        UserDisconnected,
        LinkDown,
    }

    private readonly ConnectionManager _connections;
    private readonly NearbyService _nearby;
    private readonly ConcurrentQueue<(EventKind Kind, ulong Address)> _events = new();
    private readonly Timer _timer;
    private volatile bool _enabled;
    private volatile bool _disposed;

    // Timer callback only.
    private long _lastTick;
    private long _audibleMs;
    private long _lastSound;
    private bool _held;
    private long _holdUntil;
    private ulong _taking;
    private long _takeDeadline;
    private ulong _taken;
    private long _nextCallCheck;
    private long _lastUse;
    private bool _wasOutput;
    private ulong _releasing;
    private long _releaseDeadline;
    // Last reason logged for not acting, so each one is logged once.
    private string? _waiting;

    public AutoHandoff(ConnectionManager connections, NearbyService nearby)
    {
        _connections = connections;
        _nearby = nearby;
        _timer = new Timer(static s => ((AutoHandoff)s!).OnTimer(), this, Timeout.Infinite, Timeout.Infinite);
        connections.Attached += session => _events.Enqueue((EventKind.Attached, session.Address));
        connections.LinkChanged += OnLinkChanged;
    }

    /// <summary>Connect this pair as if the user had asked for it.</summary>
    public event Action<ulong>? ConnectRequested;

    /// <summary>Disconnect this pair as if the user had asked for it.</summary>
    public event Action<ulong>? DisconnectRequested;

    public void SetEnabled(bool enabled)
    {
        if (_enabled == enabled || _disposed)
        {
            return;
        }
        Log.Info("handoff", enabled ? "on" : "off");
        _enabled = enabled;
        _timer.Change(0, Timeout.Infinite);
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }

    // CM notification thread. The user's disconnect is still marked while its link goes down.
    private void OnLinkChanged(ulong address, bool up)
    {
        if (!up)
        {
            bool byUser = _connections.GetDevices().Find(d => d.Address == address)?.Idle == IdleReason.UserDisconnected;
            _events.Enqueue((byUser ? EventKind.UserDisconnected : EventKind.LinkDown, address));
        }
    }

    private void OnTimer()
    {
        int next = SlowTickMs;
        try
        {
            next = Tick(Environment.TickCount64);
        }
        catch (Exception e)
        {
            // An unhandled exception in a timer callback ends the process.
            Log.Error("handoff", "check failed", e);
        }
        if (_enabled && !_disposed)
        {
            try
            {
                _timer.Change(next, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                // Disposed meanwhile.
            }
        }
    }

    // Returns the time to the next tick.
    private int Tick(long now)
    {
        if (!_enabled)
        {
            _events.Clear();
            _taking = _taken = _releasing = 0;
            _held = false;
            _audibleMs = 0;
            _lastTick = 0;
            return SlowTickMs;
        }
        long elapsed = now - _lastTick;
        if (elapsed > SleptMs)
        {
            // First tick or awake again: older sound and idle time say nothing about now.
            _audibleMs = 0;
            _lastSound = _lastUse = now;
            elapsed = 0;
        }
        _lastTick = now;
        while (_events.TryDequeue(out (EventKind Kind, ulong Address) e))
        {
            Apply(e.Kind, e.Address, now);
        }
        if (_connections.Session is { } session)
        {
            _audibleMs = 0;
            if (session.Address == _taken)
            {
                CheckRelease(session, now);
            }
            return SlowTickMs;
        }
        ulong address = _connections.LastUsed;
        bool nearby = address != 0 && _nearby.IsNearby(address);
        if (!nearby && !_held && _taking == 0)
        {
            // Nothing to take: Windows audio is not read at all.
            _audibleMs = 0;
            _lastSound = now;
            return SlowTickMs;
        }
        uint process = PlaybackMeter.AudibleProcess();
        MeasureSound(process, elapsed, now);
        if (_held && now >= _holdUntil && now - _lastSound >= HoldQuietMs)
        {
            _held = false;
            Log.Info("handoff", "ready again: the PC went quiet");
        }
        if (_taking != 0)
        {
            if (now >= _takeDeadline)
            {
                Log.Info("handoff", $"{Mac.Format(_taking)} did not connect");
                _taking = 0;
                Hold(now, FailedHoldMs, "the connect failed");
            }
        }
        else if (nearby && process != 0 && _audibleMs >= TakeAfterMs)
        {
            TryTake(address, process, now);
        }
        return TickMs;
    }

    private void Apply(EventKind kind, ulong address, long now)
    {
        if (kind == EventKind.Attached)
        {
            // An automatic re-attach of a taken pair keeps it taken.
            if (_taking == address)
            {
                Log.Info("handoff", $"{Mac.Format(address)} taken");
                _taken = address;
                _lastUse = now;
                _wasOutput = false;
            }
            else if (_taken != address)
            {
                _taken = 0;
            }
            _taking = 0;
            _held = false;
            _waiting = null;
            return;
        }
        // The link may come and go while a connect is under way; its deadline decides.
        if (address != _connections.LastUsed || _taking == address)
        {
            return;
        }
        bool released = _releasing == address;
        _releasing = 0;
        _taken = 0;
        if (released)
        {
            Log.Info("handoff", $"{Mac.Format(address)} released");
        }
        else if (kind == EventKind.UserDisconnected)
        {
            Hold(now, UserHoldMs, "disconnected by the user");
        }
        else
        {
            Hold(now, MovedHoldMs, "the pair left this PC");
        }
    }

    private void MeasureSound(uint process, long elapsed, long now)
    {
        if (process != 0)
        {
            if (_audibleMs == 0)
            {
                Log.Info("handoff", $"sound started ({Describe(process)})");
                _waiting = null;
            }
            _audibleMs += Math.Max(1, elapsed);
            _lastSound = now;
        }
        else if (_audibleMs != 0 && now - _lastSound >= QuietMs)
        {
            Log.Info("handoff", $"sound stopped after {_audibleMs} ms");
            _audibleMs = 0;
        }
    }

    private void TryTake(ulong address, uint process, long now)
    {
        if (_held)
        {
            Wait("held back until the PC goes quiet");
        }
        else if (!_nearby.TryGetWear(address, out bool inEar, out bool onCall))
        {
            Wait("no recent advert from the pair");
        }
        else if (!inEar)
        {
            Wait("no bud in ear");
        }
        else if (onCall)
        {
            Wait("the other device is on a call");
        }
        else if (now < _nextCallCheck)
        {
            // Recording at the last check.
        }
        else if (PlaybackMeter.RecordingProcess() is not 0 and var recorder)
        {
            _nextCallCheck = now + CallRecheckMs;
            Wait($"an app uses a mic ({Describe(recorder)})");
        }
        else
        {
            Log.Info("handoff", $"taking {Mac.Format(address)}: {Describe(process)} plays, {_audibleMs} ms of sound");
            _taking = address;
            _takeDeadline = now + TakeTimeoutMs;
            ConnectRequested?.Invoke(address);
        }
    }

    private void CheckRelease(AapSession session, long now)
    {
        ulong address = session.Address;
        if (_releasing != 0)
        {
            if (now < _releaseDeadline)
            {
                return;
            }
            Log.Info("handoff", $"{Mac.Format(address)} is still connected; trying again later");
            _releasing = 0;
            _lastUse = now;
        }
        bool isOutput = DefaultOutputWatcher.wpn_audio_is_default_output(address) == 1;
        if (isOutput)
        {
            _wasOutput = true;
            if (PlaybackMeter.AudibleProcess() != 0)
            {
                _lastUse = now;
                _waiting = null;
            }
        }
        else if (_wasOutput)
        {
            // Playback on the new output must not pull the pair back once it is released.
            _wasOutput = false;
            Hold(now, UserHoldMs, "the output was switched away");
        }
        if (now - _lastUse < ReleaseAfterMs)
        {
            return;
        }
        if (session.CallAudio || PlaybackMeter.RecordingProcess() != 0)
        {
            Wait("not released during a call");
            return;
        }
        Log.Info("handoff", $"releasing {Mac.Format(address)}: unused for {(now - _lastUse) / 1000} s");
        _releasing = address;
        _releaseDeadline = now + ReleaseTimeoutMs;
        DisconnectRequested?.Invoke(address);
    }

    private void Hold(long now, int minimumMs, string why)
    {
        _held = true;
        _holdUntil = now + minimumMs;
        _lastSound = now;
        _waiting = null;
        Log.Info("handoff", $"holding back for at least {minimumMs / 1000} s: {why}");
    }

    private void Wait(string why)
    {
        if (_waiting != why)
        {
            _waiting = why;
            Log.Info("handoff", $"waiting: {why}");
        }
    }

    private static string Describe(uint process)
    {
        try
        {
            using Process p = Process.GetProcessById((int)process);
            return p.ProcessName;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return $"process {process}";
        }
    }
}
