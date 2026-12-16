```mermaid
sequenceDiagram
autonumber
actor Caller as Internal caller
participant Processing as PaymentProcessingService
participant KeyStore as Idempotency key store
participant Fraud as FraudCheckChain
participant Checks as Blocked / Velocity / Daily limit
participant Pipeline as PaymentExecutionPipeline
participant Catalog as Biller Catalog
participant Fees as Fees and Commissions
participant Wallet
participant Adapter as Biller adapter
participant Retry as PaymentRetryWorker
participant Callback as TopUpNet callback processor
participant Handoff as TopUpNetCallbackHandoff

Caller->>Processing: CreatePaymentAsync(CreatePaymentRequest)
Processing->>Processing: validate, normalize key, resolve effective inputs,<br/>compute request fingerprint
Processing->>KeyStore: find normalized key
KeyStore-->>Processing: existing record or none
alt matching key and request fingerprint
    Processing-->>Caller: persisted PaymentResult (IsReplay=true)
else key belongs to a different customer or request
    Processing-->>Caller: PaymentIdempotencyConflictException
else new key
    Processing->>KeyStore: persist Initiated payment + key
    Processing->>Fraud: EvaluateAsync(payment context)
    Fraud->>Checks: evaluate in fixed order
    alt blocked, velocity, or daily check rejects
        Checks-->>Fraud: FraudCheckRejectedException
        Fraud->>Processing: persist Rejected state + history
        Processing-->>Caller: Rejected PaymentResult (IsReplay=false)
    else all fraud checks pass
        Fraud-->>Processing: accepted
        Processing->>Pipeline: ExecuteAsync(paymentId)
        Pipeline->>Catalog: resolve active service, biller, adapter
        Catalog-->>Pipeline: validated adapter details
        Pipeline->>Fees: calculate and persist fee + total
        Fees-->>Pipeline: fee quote
        Pipeline->>Wallet: hold(total = amount + fee)
        alt insufficient funds or hold rejected
            Wallet-->>Pipeline: failure
            Pipeline->>Pipeline: Initiated → Rejected
            Pipeline-->>Processing: payment outcome
            Processing-->>Caller: Rejected PaymentResult
        else hold succeeds
            Wallet-->>Pipeline: active hold
            Pipeline->>Pipeline: Initiated → FundsHeld
            Pipeline->>Pipeline: prepare inputs and dispatch request
            Pipeline->>Pipeline: FundsHeld → SentToBiller
            Pipeline->>Adapter: SendAsync(reference, service, amount, inputs)
            alt biller confirms immediately
                Adapter-->>Pipeline: Succeeded
                Pipeline->>Pipeline: SentToBiller → Completed
                Pipeline->>Wallet: capture hold
                Pipeline-->>Processing: completed result
            else biller definitively refuses
                Adapter-->>Pipeline: Failed
                Pipeline->>Pipeline: SentToBiller → Failed
                Pipeline->>Wallet: release hold
                Pipeline->>Pipeline: Failed → Refunded
                Note over Pipeline: Current synchronous/retry failure path queues an SMS.
            else accepted for later callback
                Adapter-->>Pipeline: Pending
                Note over Pipeline,Adapter: Remains SentToBiller; hold stays active.
                Adapter-->>Callback: signed success/failed callback later
                Callback->>Handoff: validated normalized callback
                Handoff->>Handoff: deduplicate event ID and check payment state
                alt callback success
                    Handoff->>Handoff: SentToBiller/Unknown → Completed
                    Handoff->>Wallet: capture hold
                else callback failure
                    Handoff->>Handoff: SentToBiller/Unknown → Failed → Refunded
                    Handoff->>Wallet: release hold
                    Note over Handoff: Callback failure persists a Failed history event. PaymentNotificationObserver persists failure notification records and attempts asynchronous RabbitMQ publication. Database polling provides recovery, but delivery is not guaranteed and notifications may become UNDELIVERED.
                end
            else timeout, exception, cancellation or ambiguous result
                Adapter-->>Pipeline: no definitive result
                Pipeline->>Pipeline: SentToBiller → Unknown
                Note over Pipeline,Wallet: Hold remains active.
                Pipeline->>Retry: persist retry due in 1 minute
                loop up to 3 unresolved retries
                    Retry->>Adapter: re-query using same payment reference
                    Adapter-->>Retry: success, refusal, or still unknown
                    Note over Retry: Further unresolved attempts are scheduled after 5, then 15 minutes.
                end
                Note over Retry: After the third unresolved retry, mark awaiting reconciliation. The Reconciliation module resolves Unknown payments only when an amount-matching settlement row is confirmed by an independent, non-resubmitting biller status query returning PAID or FAILED. Otherwise, funds remain held and a difference is recorded for review.
            end
            Processing-->>Caller: stored PaymentResult (IsReplay=false)
        end
    end
end
```

`CreatePaymentAsync` is the application-service flow invoked by
`POST /api/payments`; this sequence shows the internal service path rather than
the HTTP authorization and request-mapping layer. The caller must not interpret
an `Unknown` result as failure or release the held funds. See
[payment-processing.md](../../payment-processing.md) and the
[payment API reference](../../payment-api-reference.md) for the full state,
HTTP contract, and implementation notes.
