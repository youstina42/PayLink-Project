namespace PayLink.Api.Modules.Payments.Domain;

/// <summary>
/// Normalisation rules for client supplied idempotency keys.
///
/// SQL Server is authoritative for uniqueness. Its default collation is
/// case-insensitive and ignores trailing spaces when comparing strings, while the
/// EF Core InMemory provider compares ordinally. Normalising the key once, before
/// it is stored or looked up, keeps the two providers consistent:
///
///   * trim leading and trailing whitespace (SQL ignores trailing spaces);
///   * lower-case with the invariant culture (SQL collation is case-insensitive);
///   * reject blank keys and keys longer than the IDEMPOTENCY_KEYS.key column.
/// </summary>
public static class IdempotencyKeyRules
{
    /// <summary>IDEMPOTENCY_KEYS.key is nvarchar(450).</summary>
    public const int MaxLength = 450;

    public static string Normalize(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException(
                "An idempotency key is required.",
                nameof(key));
        }

        var normalized = key.Trim().ToLowerInvariant();
        if (normalized.Length > MaxLength)
        {
            throw new ArgumentException(
                $"The idempotency key must be at most {MaxLength} characters long.",
                nameof(key));
        }

        return normalized;
    }
}
