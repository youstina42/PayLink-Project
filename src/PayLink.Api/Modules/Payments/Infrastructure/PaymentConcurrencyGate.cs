using System.Collections.Concurrent;

namespace PayLink.Api.Modules.Payments.Infrastructure;

internal static class PaymentConcurrencyGate
{
    private static readonly ConcurrentDictionary<Guid, Gate> Gates = new();
    private static readonly object Sync = new();

    public static async Task<IDisposable> AcquireAsync(
        Guid paymentId,
        CancellationToken cancellationToken)
    {
        Gate gate;
        lock (Sync)
        {
            gate = Gates.GetOrAdd(paymentId, static _ => new Gate());
            gate.Users++;
        }

        try
        {
            await gate.Semaphore.WaitAsync(cancellationToken);
            return new GateLease(paymentId, gate);
        }
        catch
        {
            ReleaseReference(paymentId, gate);
            throw;
        }
    }

    private static void ReleaseReference(Guid paymentId, Gate gate)
    {
        lock (Sync)
        {
            gate.Users--;
            if (gate.Users == 0 &&
                Gates.TryGetValue(paymentId, out var current) &&
                ReferenceEquals(current, gate))
            {
                Gates.TryRemove(paymentId, out _);
                gate.Semaphore.Dispose();
            }
        }
    }

    private sealed class Gate
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int Users { get; set; }
    }

    private sealed class GateLease(Guid paymentId, Gate gate) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            gate.Semaphore.Release();
            ReleaseReference(paymentId, gate);
            _disposed = true;
        }
    }
}
