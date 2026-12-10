using PayLink.Api.Data;
using PayLink.Api.Modules.Payments.Domain;

namespace PayLink.Tests;

/// <summary>
/// RED tests for Feature 2 / Task 2: the payment state lifecycle.
///
/// The nine state-changing transitions and the allowed Unknown -> Unknown no-op
/// are defined by the Phase 1 state diagram. Every other transition must be
/// rejected without changing the current state. The behavior belongs to the
/// <see cref="Payment"/> entity, matching the Class Diagram.
/// </summary>
public sealed class PaymentTests
{
    private const string FailureReason = "biller refused";

    // ---------------------------------------------------------------------
    // A. Allowed transitions
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData(PaymentState.Initiated, PaymentState.FundsHeld)]
    [InlineData(PaymentState.Initiated, PaymentState.Rejected)]
    [InlineData(PaymentState.FundsHeld, PaymentState.SentToBiller)]
    [InlineData(PaymentState.SentToBiller, PaymentState.Completed)]
    [InlineData(PaymentState.SentToBiller, PaymentState.Failed)]
    [InlineData(PaymentState.SentToBiller, PaymentState.Unknown)]
    [InlineData(PaymentState.Unknown, PaymentState.Completed)]
    [InlineData(PaymentState.Unknown, PaymentState.Failed)]
    [InlineData(PaymentState.Failed, PaymentState.Refunded)]
    public void Allowed_transition_moves_payment_to_the_next_state(
        PaymentState fromState,
        PaymentState toState)
    {
        // Arrange
        var payment = NewPayment(fromState);

        // Act
        var canTransition = payment.CanTransitionTo(toState);
        payment.TransitionTo(toState);

        // Assert
        Assert.True(canTransition);
        Assert.Equal(toState.ToString(), payment.State);
    }

    [Fact]
    public void Unknown_to_unknown_is_an_allowed_idempotent_no_op()
    {
        // Arrange
        var payment = NewPayment(PaymentState.Unknown);

        // Act
        var canTransition = payment.CanTransitionTo(PaymentState.Unknown);
        payment.TransitionTo(PaymentState.Unknown);

        // Assert
        Assert.True(canTransition);
        Assert.Equal(PaymentState.Unknown.ToString(), payment.State);
    }

    // ---------------------------------------------------------------------
    // C. Unknown / timeout behaviour
    // ---------------------------------------------------------------------

    [Fact]
    public void Timeout_to_unknown_keeps_the_payment_unknown_and_never_refunds()
    {
        // Arrange
        var payment = NewPayment(PaymentState.SentToBiller);

        // Act
        payment.MarkUnknown();

        // Assert: a timeout moves the payment to Unknown, never to Failed/Refunded.
        Assert.Equal(PaymentState.Unknown.ToString(), payment.State);

        // A timeout must not release the hold indirectly: there is deliberately no
        // Refunded transition out of Unknown.
        Assert.False(payment.CanTransitionTo(PaymentState.Refunded));
        Assert.Throws<InvalidPaymentStateTransitionException>(
            () => payment.TransitionTo(PaymentState.Refunded));
        Assert.Equal(PaymentState.Unknown.ToString(), payment.State);
    }

    [Fact]
    public void Unknown_retry_stays_unknown_without_refunding()
    {
        // Arrange
        var payment = NewPayment(PaymentState.Unknown);

        // Act
        var canRetry = payment.CanTransitionTo(PaymentState.Unknown);
        payment.MarkUnknown(); // retry finds no answer

        // Assert: the hold stays put while the payment keeps waiting for an answer.
        Assert.True(canRetry);
        Assert.Equal(PaymentState.Unknown.ToString(), payment.State);
        Assert.False(payment.CanTransitionTo(PaymentState.Refunded));
    }

    // ---------------------------------------------------------------------
    // B. Invalid transitions and D. state consistency
    // ---------------------------------------------------------------------

    [Theory]
    // Initiated must not skip ahead or loop.
    [InlineData(PaymentState.Initiated, PaymentState.SentToBiller)]
    [InlineData(PaymentState.Initiated, PaymentState.Completed)]
    [InlineData(PaymentState.Initiated, PaymentState.Failed)]
    [InlineData(PaymentState.Initiated, PaymentState.Unknown)]
    [InlineData(PaymentState.Initiated, PaymentState.Refunded)]
    [InlineData(PaymentState.Initiated, PaymentState.Initiated)]
    // FundsHeld must not skip ahead, move backwards or loop.
    [InlineData(PaymentState.FundsHeld, PaymentState.Completed)]
    [InlineData(PaymentState.FundsHeld, PaymentState.Rejected)]
    [InlineData(PaymentState.FundsHeld, PaymentState.Failed)]
    [InlineData(PaymentState.FundsHeld, PaymentState.Unknown)]
    [InlineData(PaymentState.FundsHeld, PaymentState.Refunded)]
    [InlineData(PaymentState.FundsHeld, PaymentState.Initiated)]
    [InlineData(PaymentState.FundsHeld, PaymentState.FundsHeld)]
    // SentToBiller -> Rejected is the stale XML-comment transition and must fail.
    [InlineData(PaymentState.SentToBiller, PaymentState.Rejected)]
    [InlineData(PaymentState.SentToBiller, PaymentState.FundsHeld)]
    [InlineData(PaymentState.SentToBiller, PaymentState.Initiated)]
    [InlineData(PaymentState.SentToBiller, PaymentState.Refunded)]
    [InlineData(PaymentState.SentToBiller, PaymentState.SentToBiller)]
    // Unknown -> Refunded is the stale XML-comment transition and must fail.
    [InlineData(PaymentState.Unknown, PaymentState.Refunded)]
    [InlineData(PaymentState.Unknown, PaymentState.Initiated)]
    [InlineData(PaymentState.Unknown, PaymentState.FundsHeld)]
    [InlineData(PaymentState.Unknown, PaymentState.SentToBiller)]
    [InlineData(PaymentState.Unknown, PaymentState.Rejected)]
    // Failed must not jump to Completed, move backwards or loop.
    [InlineData(PaymentState.Failed, PaymentState.Completed)]
    [InlineData(PaymentState.Failed, PaymentState.SentToBiller)]
    [InlineData(PaymentState.Failed, PaymentState.Unknown)]
    [InlineData(PaymentState.Failed, PaymentState.Rejected)]
    [InlineData(PaymentState.Failed, PaymentState.Initiated)]
    [InlineData(PaymentState.Failed, PaymentState.FundsHeld)]
    [InlineData(PaymentState.Failed, PaymentState.Failed)]
    public void Disallowed_transition_is_rejected_and_state_is_unchanged(
        PaymentState fromState,
        PaymentState toState)
    {
        // Arrange
        var payment = NewPayment(fromState);

        // Act: both the query and the command path must agree that this is invalid.
        var canTransition = payment.CanTransitionTo(toState);

        // Assert
        Assert.False(canTransition);
        Assert.Throws<InvalidPaymentStateTransitionException>(
            () => payment.TransitionTo(toState));
        Assert.Equal(fromState.ToString(), payment.State);
    }

    [Theory]
    // Completed is terminal. Completed -> Refunded is the stale XML-comment
    // transition and must fail; a completed payment is refunded through the
    // separate RefundRequest flow, which does not change PaymentState.
    [InlineData(PaymentState.Completed, PaymentState.Initiated)]
    [InlineData(PaymentState.Completed, PaymentState.FundsHeld)]
    [InlineData(PaymentState.Completed, PaymentState.SentToBiller)]
    [InlineData(PaymentState.Completed, PaymentState.Completed)]
    [InlineData(PaymentState.Completed, PaymentState.Rejected)]
    [InlineData(PaymentState.Completed, PaymentState.Failed)]
    [InlineData(PaymentState.Completed, PaymentState.Unknown)]
    [InlineData(PaymentState.Completed, PaymentState.Refunded)]
    // Rejected is terminal and must not revive into any other state.
    [InlineData(PaymentState.Rejected, PaymentState.Initiated)]
    [InlineData(PaymentState.Rejected, PaymentState.FundsHeld)]
    [InlineData(PaymentState.Rejected, PaymentState.SentToBiller)]
    [InlineData(PaymentState.Rejected, PaymentState.Completed)]
    [InlineData(PaymentState.Rejected, PaymentState.Rejected)]
    [InlineData(PaymentState.Rejected, PaymentState.Failed)]
    [InlineData(PaymentState.Rejected, PaymentState.Unknown)]
    [InlineData(PaymentState.Rejected, PaymentState.Refunded)]
    // Refunded is terminal and must not be re-entered or moved anywhere else.
    [InlineData(PaymentState.Refunded, PaymentState.Initiated)]
    [InlineData(PaymentState.Refunded, PaymentState.FundsHeld)]
    [InlineData(PaymentState.Refunded, PaymentState.SentToBiller)]
    [InlineData(PaymentState.Refunded, PaymentState.Completed)]
    [InlineData(PaymentState.Refunded, PaymentState.Rejected)]
    [InlineData(PaymentState.Refunded, PaymentState.Failed)]
    [InlineData(PaymentState.Refunded, PaymentState.Unknown)]
    [InlineData(PaymentState.Refunded, PaymentState.Refunded)]
    public void Terminal_state_remains_unchanged_when_a_change_is_attempted(
        PaymentState terminalState,
        PaymentState attemptedState)
    {
        // Arrange
        var payment = NewPayment(terminalState);

        // Act
        var canTransition = payment.CanTransitionTo(attemptedState);

        // Assert
        Assert.False(canTransition);
        Assert.Throws<InvalidPaymentStateTransitionException>(
            () => payment.TransitionTo(attemptedState));
        Assert.Equal(terminalState.ToString(), payment.State);
    }

    // ---------------------------------------------------------------------
    // Class Diagram operations
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData(PaymentState.Initiated)]
    [InlineData(PaymentState.FundsHeld)]
    [InlineData(PaymentState.Completed)]
    [InlineData(PaymentState.Rejected)]
    [InlineData(PaymentState.Failed)]
    [InlineData(PaymentState.Refunded)]
    public void MarkUnknown_is_rejected_from_states_without_an_unknown_transition(
        PaymentState fromState)
    {
        // Arrange
        var payment = NewPayment(fromState);

        // Assert
        Assert.False(payment.CanTransitionTo(PaymentState.Unknown));
        Assert.Throws<InvalidPaymentStateTransitionException>(() => payment.MarkUnknown());
        Assert.Equal(fromState.ToString(), payment.State);
    }

    [Theory]
    [InlineData(PaymentState.SentToBiller)]
    [InlineData(PaymentState.Unknown)]
    public void Complete_moves_allowed_source_to_completed(PaymentState fromState)
    {
        // Arrange
        var payment = NewPayment(fromState);

        // Act
        payment.Complete();

        // Assert
        Assert.Equal(PaymentState.Completed.ToString(), payment.State);
    }

    [Theory]
    [InlineData(PaymentState.Initiated)]
    [InlineData(PaymentState.FundsHeld)]
    [InlineData(PaymentState.Completed)]
    [InlineData(PaymentState.Rejected)]
    [InlineData(PaymentState.Failed)]
    [InlineData(PaymentState.Refunded)]
    public void Complete_is_rejected_from_states_without_a_completed_transition(
        PaymentState fromState)
    {
        // Arrange
        var payment = NewPayment(fromState);

        // Assert
        Assert.False(payment.CanTransitionTo(PaymentState.Completed));
        Assert.Throws<InvalidPaymentStateTransitionException>(() => payment.Complete());
        Assert.Equal(fromState.ToString(), payment.State);
    }

    [Theory]
    [InlineData(PaymentState.SentToBiller)]
    [InlineData(PaymentState.Unknown)]
    public void Fail_moves_allowed_source_to_failed_and_records_reason(PaymentState fromState)
    {
        // Arrange
        var payment = NewPayment(fromState);

        // Act
        payment.Fail(FailureReason);

        // Assert
        Assert.Equal(PaymentState.Failed.ToString(), payment.State);
        Assert.Equal(FailureReason, payment.RejectionReason);
    }

    [Theory]
    [InlineData(PaymentState.Initiated)]
    [InlineData(PaymentState.FundsHeld)]
    [InlineData(PaymentState.Completed)]
    [InlineData(PaymentState.Rejected)]
    [InlineData(PaymentState.Failed)]
    [InlineData(PaymentState.Refunded)]
    public void Fail_is_rejected_from_states_without_a_failed_transition(
        PaymentState fromState)
    {
        // Arrange
        var payment = NewPayment(fromState);

        // Assert
        Assert.False(payment.CanTransitionTo(PaymentState.Failed));
        Assert.Throws<InvalidPaymentStateTransitionException>(
            () => payment.Fail(FailureReason));
        Assert.Equal(fromState.ToString(), payment.State);
        Assert.Null(payment.RejectionReason);
    }

    [Fact]
    public void Refund_moves_failed_to_refunded()
    {
        // Arrange
        var payment = NewPayment(PaymentState.Failed);

        // Act
        payment.Refund();

        // Assert
        Assert.Equal(PaymentState.Refunded.ToString(), payment.State);
    }

    [Theory]
    [InlineData(PaymentState.Initiated)]
    [InlineData(PaymentState.FundsHeld)]
    [InlineData(PaymentState.SentToBiller)]
    [InlineData(PaymentState.Completed)]
    [InlineData(PaymentState.Rejected)]
    [InlineData(PaymentState.Unknown)]
    [InlineData(PaymentState.Refunded)]
    public void Refund_is_rejected_from_states_without_a_refunded_transition(
        PaymentState fromState)
    {
        // Arrange
        var payment = NewPayment(fromState);

        // Assert
        Assert.False(payment.CanTransitionTo(PaymentState.Refunded));
        Assert.Throws<InvalidPaymentStateTransitionException>(() => payment.Refund());
        Assert.Equal(fromState.ToString(), payment.State);
    }

    private static Payment NewPayment(PaymentState state) =>
        new() { State = state.ToString() };
}
