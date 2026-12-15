using PayLink.Api.Data;

namespace PayLink.Api.Modules.Payments.Domain;

/// <summary>
/// Orders persisted <see cref="PaymentHistoryEvent"/> records chronologically.
/// Post-migration rows carry a monotonic database <see cref="PaymentHistoryEvent.SequenceNumber"/>
/// and order directly by <c>(At, SequenceNumber)</c>. Pre-migration historical rows have
/// <see cref="PaymentHistoryEvent.SequenceNumber"/> = <see langword="null"/> so migration
/// never fabricates fake sequence numbers from random GUID clustering; when pre-migration
/// rows share an identical timestamp, their persisted <c>FromState -&gt; ToState</c> links
/// reconstruct the exact transition sequence.
/// </summary>
public static class PaymentHistoryOrdering
{
    public static IReadOnlyList<PaymentHistoryEvent> Order(
        IEnumerable<PaymentHistoryEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);

        var ordered = new List<PaymentHistoryEvent>();
        var currentState = string.Empty;

        foreach (var group in events.GroupBy(item => item.At).OrderBy(g => g.Key))
        {
            var items = group.ToList();
            if (items.Count == 1)
            {
                ordered.Add(items[0]);
                currentState = items[0].ToState;
                continue;
            }

            if (items.All(item => item.SequenceNumber.HasValue))
            {
                items.Sort((left, right) => left.SequenceNumber!.Value.CompareTo(right.SequenceNumber!.Value));
                ordered.AddRange(items);
                currentState = items[^1].ToState;
                continue;
            }

            var orderedTie = OrderTieByTransitionLinks(items, currentState);
            ordered.AddRange(orderedTie);
            currentState = orderedTie[^1].ToState;
        }

        return ordered;
    }

    private static List<PaymentHistoryEvent> OrderTieByTransitionLinks(
        List<PaymentHistoryEvent> tieGroup,
        string initialState)
    {
        var remaining = new List<PaymentHistoryEvent>(tieGroup);
        var result = new List<PaymentHistoryEvent>(tieGroup.Count);
        var expectedFrom = initialState;

        while (remaining.Count > 0)
        {
            // Prefer a self-transition (e.g. Unknown -> Unknown) while still in expectedFrom,
            // because once the state machine leaves expectedFrom it cannot execute another
            // self-transition on expectedFrom; then take the state-advancing link.
            var nextIndex = FindMatchingTransitionIndex(remaining, expectedFrom, preferSelfTransition: true);
            if (nextIndex < 0)
            {
                nextIndex = FindMatchingTransitionIndex(remaining, expectedFrom, preferSelfTransition: false);
            }

            if (nextIndex < 0)
            {
                // Fallback for any disconnected/malformed legacy event: preserve all rows
                // deterministically without dropping or fabricating transitions.
                remaining.Sort((left, right) =>
                {
                    var seqCompare = Nullable.Compare(left.SequenceNumber, right.SequenceNumber);
                    return seqCompare != 0 ? seqCompare : left.Id.CompareTo(right.Id);
                });
                result.AddRange(remaining);
                break;
            }

            var next = remaining[nextIndex];
            remaining.RemoveAt(nextIndex);
            result.Add(next);
            expectedFrom = next.ToState;
        }

        return result;
    }

    private static int FindMatchingTransitionIndex(
        List<PaymentHistoryEvent> remaining,
        string expectedFrom,
        bool preferSelfTransition)
    {
        var bestIndex = -1;
        for (var i = 0; i < remaining.Count; i++)
        {
            var candidate = remaining[i];
            if (!string.Equals(candidate.FromState, expectedFrom, StringComparison.Ordinal))
            {
                continue;
            }

            var isSelfTransition = string.Equals(candidate.FromState, candidate.ToState, StringComparison.Ordinal);
            if (preferSelfTransition && !isSelfTransition)
            {
                continue;
            }

            if (bestIndex < 0 || CompareTieFallback(candidate, remaining[bestIndex]) < 0)
            {
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    private static int CompareTieFallback(PaymentHistoryEvent left, PaymentHistoryEvent right)
    {
        var seqCompare = Nullable.Compare(left.SequenceNumber, right.SequenceNumber);
        return seqCompare != 0 ? seqCompare : left.Id.CompareTo(right.Id);
    }
}
