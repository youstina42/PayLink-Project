```mermaid
sequenceDiagram
autonumber
actor Requester as Customer / Agent
participant Payment
participant IdempotencyKey
participant BillerService
participant FraudCheck
participant Wallet
participant BillerAdapter

Requester->>Payment: confirm(idempotencyKey)
Payment->>IdempotencyKey: findExistingPayment()
IdempotencyKey-->>Payment: existing payment or none
alt key already used
    Payment-->>Requester: original payment result, no second hold
else new request
    Payment->>Payment: transitionTo(Initiated)
    Payment->>BillerService: isAvailable()
    BillerService-->>Payment: available or disabled
    Payment->>BillerService: validateAmount(amount)
    BillerService-->>Payment: valid or invalid
    alt biller disabled or amount invalid
        Payment->>Payment: transitionTo(Rejected)
        Payment-->>Requester: rejected with reason, no money held
    else validation passed
        Payment->>FraudCheck: evaluate(payment)
        FraudCheck-->>Payment: FraudResult
        alt fraud check failed
            Payment->>Payment: transitionTo(Rejected)
            Payment-->>Requester: rejected with reason (limit or block)
        else fraud checks passed
            Payment->>Wallet: availableBalance()
            Wallet-->>Payment: Money
            alt balance less than total
                Payment->>Payment: transitionTo(Rejected)
                Payment-->>Requester: rejected, insufficient balance
            else balance covers total
                Payment->>Wallet: hold(total, payment)
                Wallet-->>Payment: FundsHold
                Payment->>Payment: transitionTo(FundsHeld)
                Payment->>Payment: transitionTo(SentToBiller)
                Note over Payment,BillerAdapter: adapter resolved earlier by Biller.resolveAdapter()
                Payment->>BillerAdapter: pay(payment)
                BillerAdapter-->>Payment: BillerResult
                alt biller confirms
                    Payment->>Payment: complete()
                    Payment->>Wallet: capture(hold)
                    Wallet-->>Payment: LedgerEntry
                    Payment-->>Requester: Completed
                else biller refuses
                    Payment->>Payment: fail(reason)
                    Payment->>Wallet: release(hold)
                    Wallet-->>Payment: LedgerEntry
                    Payment->>Payment: refund()
                    Payment-->>Requester: Failed with clear reason
                end
            end
        end
    end
end
```
