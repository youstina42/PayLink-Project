using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PayLink.Api.Modules.Payments.Application.DTOs;

namespace PayLink.Api.Modules.Payments.Domain;

/// <summary>
/// Builds the deterministic fingerprint stored in IDEMPOTENCY_KEYS.request_hash.
///
/// The fingerprint covers every field that can change the meaning of a payment:
/// customer, service, amount, agent and the effective biller inputs (meter number,
/// phone number, ...). It deliberately excludes the raw InquiryId: the inquiry's
/// content (amount and inputs) is already represented, so a second inquiry with the
/// same content correctly replays instead of conflicting.
///
/// Determinism rules:
///   * a version marker prefixes the payload so the algorithm can evolve;
///   * GUIDs use the lower-case "D" format;
///   * decimals use invariant formatting with exactly two fraction digits;
///   * biller inputs are trimmed and sorted ordinally;
///   * every segment is length-prefixed so values containing separators cannot
///     collide with a different request;
///   * the UTF-8 payload is hashed with SHA-256 (lower-case hex).
/// </summary>
public static class PaymentRequestFingerprint
{
    public const string Version = "paylink-idem-v1";

    public static string Compute(
        CreatePaymentRequest request,
        IReadOnlyDictionary<string, string> effectiveBillerInputs)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(effectiveBillerInputs);

        var payload = new StringBuilder();

        AppendSegment(payload, "version", Version);
        AppendSegment(payload, "customer", request.CustomerId.ToString("D", CultureInfo.InvariantCulture));
        AppendSegment(payload, "service", request.ServiceId.ToString("D", CultureInfo.InvariantCulture));
        AppendSegment(payload, "amount", request.Amount.ToString("0.00", CultureInfo.InvariantCulture));
        AppendSegment(
            payload,
            "agent",
            request.AgentId?.ToString("D", CultureInfo.InvariantCulture) ?? string.Empty);

        var inputs = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in effectiveBillerInputs)
        {
            var inputKey = (pair.Key ?? string.Empty).Trim();
            var inputValue = (pair.Value ?? string.Empty).Trim();
            if (inputKey.Length == 0)
            {
                throw new ArgumentException(
                    "Biller input names must not be blank.",
                    nameof(effectiveBillerInputs));
            }

            inputs[inputKey] = inputValue;
        }

        AppendSegment(payload, "input-count", inputs.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var pair in inputs)
        {
            payload
                .Append("input:")
                .Append(pair.Key.Length)
                .Append(':')
                .Append(pair.Key)
                .Append('=')
                .Append(pair.Value.Length)
                .Append(':')
                .Append(pair.Value)
                .Append('\n');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void AppendSegment(StringBuilder payload, string name, string value)
    {
        payload
            .Append(name)
            .Append(':')
            .Append(value.Length)
            .Append(':')
            .Append(value)
            .Append('\n');
    }
}
