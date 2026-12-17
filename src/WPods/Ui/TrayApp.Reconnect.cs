using System.Buffers.Binary;
using WPods.Core;
using WPods.Nearby;

namespace WPods.Ui;

internal sealed partial class TrayApp
{
    // Alternative "AR" hello on the AAP pipe. Ordinary Connect never uses this path.
    private enum ReconnectResult : byte { Stopped, Armed, Encrypted, PageTimeout, LostAfterAuth, NoCreate }

    private static async Task<ReconnectResult> RequestReconnectAsync(ulong address, CancellationToken ct)
    {
        if (!Native.TryFindPairedDevice(address, out nint radio, out var info))
        {
            return ReconnectResult.Stopped;
        }
        Native.CloseHandle(radio);
        if (info.Authenticated == 0 || info.Remembered == 0 || info.Connected != 0)
        {
            return ReconnectResult.Stopped;
        }
        using var pipe = ServicePipes.Connect(ServicePipes.AapPipe, out _);
        if (pipe is null)
        {
            return ReconnectResult.Stopped;
        }
        byte[] hello = new byte[10];
        hello[0] = (byte)'A';
        hello[1] = (byte)'R';
        BinaryPrimitives.WriteUInt64LittleEndian(hello.AsSpan(2), address);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        await pipe.WriteAsync(hello, timeout.Token).ConfigureAwait(false);
        byte[] reply = new byte[1];
        if (await pipe.ReadAsync(reply, timeout.Token).ConfigureAwait(false) != 1 || reply[0] != (byte)ReconnectResult.Armed)
        {
            return ReconnectResult.Stopped;
        }
        ct.ThrowIfCancellationRequested();
        if (NearbyNative.wpn_bt_connect_audio(address) < 0)
        {
            return ReconnectResult.Stopped;
        }
        return await pipe.ReadAsync(reply, timeout.Token).ConfigureAwait(false) == 1
            ? (ReconnectResult)reply[0] : ReconnectResult.Stopped;
    }

    private async Task<bool> AssistedConnectAsync(ulong address)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        _connectCancels[address] = cancel;
        try
        {
            HashSet<ReconnectResult> seen = [];
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                var result = await Task.Run(() => RequestReconnectAsync(address, cancel.Token), cancel.Token);
                Log.Info("ui", $"assisted connect: attempt {attempt}, result {result}");
                if (result == ReconnectResult.Encrypted || _connections.Session?.Address == address)
                {
                    // Wait for Windows' link notification. Never start another page for a slow AAP attach.
                    for (int i = 0; i < 40 && Find(address) is not { LinkUp: true }; i++)
                    {
                        await Task.Delay(100, cancel.Token);
                    }
                    cancel.Token.ThrowIfCancellationRequested();
                    if (_connections.Session?.Address == address)
                    {
                        return true;
                    }
                    var attached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    lock (_linkLock)
                    {
                        _attachWaits[address] = attached;
                    }
                    if (await Task.Run(() => _connections.ConnectAsync(address), cancel.Token))
                    {
                        return true;
                    }
                    await attached.Task.WaitAsync(LinkWait, cancel.Token);
                    return _connections.Session?.Address == address;
                }
                int seconds = result switch
                {
                    ReconnectResult.PageTimeout => 3,
                    ReconnectResult.LostAfterAuth => 8,
                    ReconnectResult.NoCreate => 1,
                    _ => 0,
                };
                if (seconds == 0 || attempt == 3 || !seen.Add(result))
                {
                    return false;
                }
                await Task.Delay(TimeSpan.FromSeconds(seconds), cancel.Token);
            }
            return false;
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            Log.Info("ui", $"assisted connect ended: {e.GetType().Name}");
            return _connections.Session?.Address == address;
        }
        finally
        {
            _connectCancels.Remove(address);
            lock (_linkLock)
            {
                _attachWaits.Remove(address);
            }
        }
    }
}
