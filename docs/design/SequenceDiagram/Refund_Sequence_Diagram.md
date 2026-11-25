# Sequence Diagram: Refund a Failed Payment

```mermaid
sequenceDiagram
    actor Lifeline1 as TopUpNet / Billers
    participant CallbackURL as Callback URL
    participant View
    participant DC as :DispatcherController
    participant PC as :PaymentController
    participant WD as :WalletDAO
    participant DB as Database

    Note over Lifeline1,DB: Refund a failed payment — funds stay held until the biller confirms failure

    Lifeline1->>CallbackURL: 1: send failed result(reference, status=failed, reason)
    Lifeline1->>CallbackURL: 2: submit callback
    CallbackURL->>DC: 3: send request
    DC->>PC: 4: forward()
    PC->>WD: 5: findPayment(reference)
    WD->>DB: 6: executeQuery()
    DB-->>WD: 7: return result (payment in SentToBiller / Unknown)
    WD-->>PC: 8: return payment

    alt Refund Status [invalid, duplicate or conflicting callback]
        PC->>View: 9.1: report ignored view (log for support)
        View-->>Lifeline1: 9.1.1: return acknowledgement (no money moved)
    else Refund Status [confirmed biller failure]
        PC->>WD: 9.2: fail(reason) and release(hold)
        WD->>DB: 9.2.1: executeUpdate() (Failed -> Refunded, ledger RELEASE/REFUND, audit)
        DB-->>WD: 9.2.2: return result (available balance restored)
        PC->>View: 9.3: render refunded view
        View-->>Lifeline1: 9.3.1: return html / SMS and push with reason
    end
```

The eligible failure signals are a failed TopUpNet callback, a synchronous refusal from ElectroCo/AquaCo, a NetCo result row, a retry status, or a settlement file with no matching row (US-24, US-26, US-29, US-33, US-34). Invalid, duplicate and conflicting callbacks are logged and ignored (US-28, US-30), and no refund is made while a payment is `Unknown` without confirmation (US-31, US-34).
