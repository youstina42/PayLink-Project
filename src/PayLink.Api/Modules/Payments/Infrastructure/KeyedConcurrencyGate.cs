using System.Collections.Concurrent;

namespace PayLink.Api.Modules.Payments.Infrastructure;

/// <summary>
/// Reference-counted per-key async mutex. Removes and disposes a key's semaphore
/// only after the last active owner or waiter releases its reference, preventing
/// unbounded lock dictionary growth without ever removing an in-use lock.
/// </summary>
internal sealed class KeyedConcurrencyGate<TKey>(IEqualityComparer<TKey>? comparer = null)
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, Gate> _gates =
        comparer is null ? new() : new(comparer);
    private readonly object _sync = new();

    internal int ActiveCount
    {
        get
        {
            lock (_sync)
            {
                return _gates.Count;
            }
        }
    }

    public async Task<IDisposable> AcquireAsync(
        TKey key,
        CancellationToken cancellationToken)
    {
        Gate gate;
        lock (_sync)
        {
            gate = _gates.GetOrAdd(key, static _ => new Gate());
            gate.Users++;
        }

        try
        {
            await gate.Semaphore.WaitAsync(cancellationToken);
            return new GateLease(this, key, gate);
        }
        catch
        {
            ReleaseReference(key, gate);
            throw;
        }
    }

    private void ReleaseReference(TKey key, Gate gate)
    {
        lock (_sync)
        {
            gate.Users--;
            if (gate.Users == 0 &&
                _gates.TryGetValue(key, out var current) &&
                ReferenceEquals(current, gate))
            {
                _gates.TryRemove(key, out _);
                gate.Semaphore.Dispose();
            }
        }
    }

    private sealed class Gate
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int Users { get; set; }
    }

    private sealed class GateLease(KeyedConcurrencyGate<TKey> owner, TKey key, Gate gate) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            gate.Semaphore.Release();
            owner.ReleaseReference(key, gate);
            _disposed = true;
        }
    }
}
