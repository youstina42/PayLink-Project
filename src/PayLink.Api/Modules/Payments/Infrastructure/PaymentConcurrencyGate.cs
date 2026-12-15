namespace PayLink.Api.Modules.Payments.Infrastructure;

internal static class PaymentConcurrencyGate
{
    private static readonly KeyedConcurrencyGate<Guid> Gates = new();

    internal static int ActiveCount => Gates.ActiveCount;

    public static Task<IDisposable> AcquireAsync(
        Guid paymentId,
        CancellationToken cancellationToken) =>
        Gates.AcquireAsync(paymentId, cancellationToken);
}
