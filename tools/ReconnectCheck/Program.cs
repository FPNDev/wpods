namespace WPods.Service;

// Replay synthetic packets without opening a controller or starting the service.
internal static class Log
{
    public static void Info(string area, string message) { }
    public static void Warn(string area, string message) { }
    public static void Error(string area, string message, Exception ex) { }
}

internal static class TrialCheck
{
    private const ulong Address = 0x010203040506;
    private const string Create = "05040D06050403020118CC0100000001";
    private const string Up = "030B0000080605040302010100";
    private const string Closed = "050400000805";
    private const string Accepted = "0F0400010504";
    private const string Authenticated = "0603000008";
    private const string KeyRequest = "1706060504030201";
    private const string Encrypted = "080400000801";

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    public static void Main()
    {
        var hci = new HciProxy();
        HciProxy.Link? queued = null;
        int count = 0;
        hci.SetCommandSender((command, link) =>
        {
            Check(Convert.ToHexString(command) == "1104020008", "unexpected request");
            queued = link;
            count++;
        });
        void Feed(string hex) => hci.FeedEvents(Convert.FromHexString(hex), true);
        void Send(string hex) => hci.OnCommand(Convert.FromHexString(hex));
        HciProxy.Reconnect Begin()
        {
            var attempt = hci.ArmReconnect(Address) ?? throw new InvalidOperationException("arm failed");
            Send(Create);
            Feed(Accepted);
            return attempt;
        }
        HciProxy.Reconnect Link()
        {
            var attempt = Begin();
            int previous = count;
            Feed(Up);
            Check(queued is not null && count == previous + 1, "not queued");
            return attempt;
        }
        static void Result(HciProxy.Reconnect attempt, ReconnectResult expected) =>
            Check(attempt.Done.Task.IsCompletedSuccessfully && attempt.Done.Task.Result == expected, expected.ToString());

        Send(Create);
        Feed(Accepted);
        Feed(Up);
        Feed(Closed);
        var idle = hci.ArmReconnect(Address)!;
        hci.EndReconnect(idle);
        Result(idle, ReconnectResult.NoCreate);
        var missed = Begin();
        Feed("030B0400000605040302010100");
        Result(missed, ReconnectResult.PageTimeout);
        var incoming = Begin();
        Feed("040A06050403020118042401");
        Feed(Up);
        Feed(Closed);
        Result(incoming, ReconnectResult.Stopped);
        var foreign = Begin();
        Feed("030B0000080605040302020100");
        Feed(Closed);
        hci.EndReconnect(foreign);
        Check(count == 0, "ordinary, incoming, failed or foreign connection");

        var cancelled = Link();
        hci.EndReconnect(cancelled);
        Check(!hci.TryReserveAuthentication(queued!, false), "cancelled");
        Feed(Closed);
        Link();
        Feed(Closed);
        Feed(Up);
        Check(!hci.TryReserveAuthentication(queued!, false), "stale handle");
        Feed(Closed);
        Link();
        Send("1104020008");
        Feed("0F0400011104");
        Check(!hci.TryReserveAuthentication(queued!, false), "Windows already authenticating");
        Feed(Closed);
        Link();
        Feed(KeyRequest);
        Check(!hci.TryReserveAuthentication(queued!, false), "key requested");
        Feed(Closed);
        var failed = Link();
        Feed(Authenticated);
        Feed(Closed);
        Result(failed, ReconnectResult.LostAfterAuth);
        var success = Link();
        byte[] buffer = new byte[258];
        while (hci.Take(true, buffer, out _) > 0) { }
        Check(hci.TryReserveAuthentication(queued!, false), "reservation");
        Check(!hci.TryReserveAuthentication(queued!, false), "duplicate");
        Feed("0F0400011104");
        Check(!hci.OwnCommandPending && hci.Take(true, buffer, out _) == 0, "private command status");
        foreach (var hex in new[] { KeyRequest, Authenticated, Encrypted, Closed })
        {
            Feed(hex);
            int n = hci.Take(true, buffer, out _);
            Check(Convert.ToHexString(buffer.AsSpan(0, n)) == hex, "Windows event forwarding");
        }
        Result(success, ReconnectResult.Encrypted);
        Console.WriteLine("Reconnect checks passed.");
    }
}
