namespace WPods.Core;

// Approval lasts for one physical link. User requests must be registered before
// asking Windows to page, since LinkChanged can arrive before that call returns.
internal sealed class ConnectionAccess
{
    private readonly Lock _lock = new();
    private readonly HashSet<ulong> _joined = [];
    private readonly Dictionary<ulong, int> _requests = [];

    public bool Allows(ulong address, bool automatic)
    {
        lock (_lock)
        {
            return automatic || _joined.Contains(address) || _requests.ContainsKey(address);
        }
    }

    public IDisposable Request(ulong address)
    {
        lock (_lock)
        {
            _requests[address] = _requests.GetValueOrDefault(address) + 1;
        }
        return new RequestScope(this, address);
    }

    public void Joined(ulong address)
    {
        lock (_lock)
        {
            _joined.Add(address);
        }
    }

    public void LinkDown(ulong address)
    {
        lock (_lock)
        {
            _joined.Remove(address);
        }
    }

    private sealed class RequestScope(ConnectionAccess owner, ulong address) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            lock (owner._lock)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                if (--owner._requests[address] == 0)
                {
                    owner._requests.Remove(address);
                }
            }
        }
    }
}
