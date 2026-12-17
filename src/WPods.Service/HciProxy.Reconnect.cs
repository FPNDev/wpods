using System.Buffers.Binary;

namespace WPods.Service;

internal enum ReconnectResult : byte { Stopped, Armed, Encrypted, PageTimeout, LostAfterAuth, NoCreate }

internal sealed partial class HciProxy
{
    // A single, short-lived request tied to the client's pipe. Windows still owns
    // paging, link key replies, pairing and the decision to enable encryption.
    internal sealed class Reconnect(ulong address)
    {
        public readonly ulong Address = address;
        public readonly TaskCompletionSource<ReconnectResult> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Paging;
        public Link? Link;
        public bool Authenticated;
        public bool Skip;
        public long QueuedAt;
    }

    private Reconnect? _reconnect;
    private bool _commandCredit;
    private long _authSent;

    internal Reconnect? ArmReconnect(ulong address)
    {
        lock (_gate)
        {
            if (_reconnect is not null || _sendCommand is null || FindLinkLocked(address) is not null)
            {
                return null;
            }
            return _reconnect = new Reconnect(address);
        }
    }

    internal void EndReconnect(Reconnect attempt)
    {
        lock (_gate)
        {
            if (_reconnect == attempt)
            {
                FinishReconnectLocked(attempt.Paging ? ReconnectResult.Stopped : ReconnectResult.NoCreate);
            }
        }
    }

    private void FinishReconnectLocked(ReconnectResult result)
    {
        _reconnect?.Done.TrySetResult(result);
        _reconnect = null;
    }

    private void ObserveReconnectCommand(ushort opcode, ReadOnlySpan<byte> command)
    {
        if (opcode is not (0x0405 or 0x0406 or 0x0408 or 0x0409 or 0x040B or 0x040C or 0x0411 or 0x0413))
        {
            return;
        }
        lock (_gate)
        {
            if (_reconnect is not { } r)
            {
                return;
            }
            if (opcode == 0x0405 && command.Length == 16 && ReadAddress(command[3..]) == r.Address && !r.Paging)
            {
                r.Paging = true;
            }
            else if (opcode is 0x0405 or 0x0408 or 0x0409)
            {
                FinishReconnectLocked(ReconnectResult.Stopped);
            }
            else
            {
                r.Skip = true; // Windows is already acting on the link.
            }
        }
    }

    private void ObserveReconnectEventLocked(byte[] e)
    {
        if (e[0] == 0x0F && e.Length >= 6)
        {
            _commandCredit = e[3] != 0;
            if (e[2] != 0 && BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(4)) == 0x0405)
            {
                FinishReconnectLocked(ReconnectResult.Stopped);
            }
        }
        else if (e[0] == 0x0E && e.Length >= 5)
        {
            _commandCredit = e[2] != 0;
        }
        if (_reconnect is not { Paging: true } r)
        {
            return;
        }
        if (e[0] == 0x03 && e.Length >= 13 && e[11] == 1 && ReadAddress(e.AsSpan(5)) == r.Address)
        {
            if (e[2] != 0 || e[12] != 0)
            {
                FinishReconnectLocked(e[2] == 0x04 ? ReconnectResult.PageTimeout :
                    e[2] == 0 ? ReconnectResult.Encrypted : ReconnectResult.Stopped);
            }
        }
        else if (e[0] is 0x04 or 0x10 or 0x16 or 0x17 or 0x18 or 0x30 or 0x36)
        {
            r.Skip = true;
        }
        else if (e.Length >= 5 && r.Link is { } link &&
            (BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(3)) & 0xFFF) == link.Handle)
        {
            switch (e[0])
            {
                case 0x06:
                    r.Skip = true;
                    r.Authenticated = e[2] == 0;
                    break;
                case 0x08 or 0x59 when e.Length >= 6:
                    r.Skip = true;
                    if (e[2] == 0 && e[5] != 0)
                    {
                        FinishReconnectLocked(ReconnectResult.Encrypted);
                    }
                    break;
                case 0x05 when e.Length >= 6 && e[2] == 0:
                    FinishReconnectLocked(r.Authenticated && e[5] == 0x05
                        ? ReconnectResult.LostAfterAuth : ReconnectResult.Stopped);
                    break;
            }
        }
    }

    private void QueueAuthenticationLocked(Link link)
    {
        if (_reconnect is not { Paging: true, Link: null } r || r.Address != link.Address)
        {
            return;
        }
        r.Link = link;
        if (r.Skip || link.Le || link.Handle > 0xEFF || _sendCommand is null || !_commandCredit || OwnCommandPending)
        {
            return;
        }
        r.QueuedAt = Environment.TickCount64;
        byte[] command = [0x11, 0x04, 0x02, 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(command.AsSpan(3), (ushort)link.Handle);
        _sendCommand(command, link);
    }

    // Recheck by reference at the USB worker. A new ACL can reuse the same numeric handle.
    public bool TryReserveAuthentication(Link link, bool windowsQueuedBehind)
    {
        lock (_gate)
        {
            if (_reconnect is not { Skip: false } r || r.Link != link || Environment.TickCount64 - r.QueuedAt > 100 ||
                !_links.TryGetValue(link.Handle, out Link? current) || current != link || link.Encrypted || link.CallAudio ||
                !_commandCredit || OwnCommandPending || (!windowsQueuedBehind && Volatile.Read(ref _commandSentAt) != 0))
            {
                return false;
            }
            r.Skip = true;
            Volatile.Write(ref _authSent, Environment.TickCount64);
            OwnCommandSent(0x0411);
            Log.Info("hci", $"requesting authentication on ACL 0x{link.Handle:X3}");
            return true;
        }
    }

    public void ExpireUnansweredAuthentication()
    {
        if (Volatile.Read(ref _ownOpcode) == 0x0411 && Environment.TickCount64 - Volatile.Read(ref _authSent) >= 1900)
        {
            Interlocked.CompareExchange(ref _ownOpcode, 0, 0x0411);
        }
    }
}
