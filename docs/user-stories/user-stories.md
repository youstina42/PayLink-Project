# PayLink User Stories and Acceptance Criteria

## 1. Bill Inquiry

### US-01: Live Bill Inquiry with Fee and Total Calculation

**Priority:** Must (FR-8, FR-16)

**As a** customer,

**I want to** inquire about my bill using my required biller input (e.g., meter number or phone number) for billers that support live inquiry,

**So that** I can see the bill amount, service fee, and total amount before paying.

**Acceptance Criteria:**

* **Given** a customer selects an active live-inquiry biller (such as ElectroCo, AquaCo, or TopUpNet; excluding batch-only billers like NetCo) and enters valid required input details (e.g., meter number or phone number),

  **When** the customer submits a bill inquiry,

  **Then** PayLink queries the biller and displays the bill amount due, the calculated service fee based on the biller's fee rule (or `0.00 EGP` during an active promotion period for that biller), and the exact total amount (`bill amount + service fee`).

* **Given** a customer submits a bill inquiry with an invalid or non-existent meter/account identifier,

  **When** the biller returns an error or not-found response,

  **Then** PayLink displays a clear error message to the customer and does not proceed to payment.

## 2. Payment from Wallet

### US-02: Pay a Live or Asynchronous Bill from Wallet Balance

**Priority:** Must (Section 2.2, Section 2.4, FR-5, FR-9, FR-12, FR-15, FR-22)

**As a** customer,

**I want to** pay my bill for live or asynchronous billers using my PayLink wallet balance,

**So that** my utility bill is settled without visiting a physical office.

**Acceptance Criteria:**

* **Standard Live & Asynchronous Payment Flow:**

  * **Given** an unblocked customer has sufficient available wallet balance to cover the total amount (`bill amount + service fee`) and passes all fraud and limit checks,

    **When** the customer confirms the bill payment for a live or asynchronous biller,

    **Then** the system moves the total amount from the customer's `available balance` to `held balance` via a ledger entry, transitions the payment to `FundsHeld`, sends the payment request with a unique reference to the biller, and transitions the payment to `SentToBiller`.

  * **Given** a live biller (e.g., ElectroCo or AquaCo) confirms the payment within the 10-second timeout,

    **When** confirmation is received,

    **Then** PayLink converts the held funds into a final charge via ledger entries, credits its service fee income, marks the payment as `Completed`, and sends an SMS and push notification receipt to the customer.

  * **Given** an asynchronous biller (e.g., TopUpNet) initially replies `"accepted"` and later invokes the callback URL with `"success"`,

    **When** the `"success"` callback is processed,

    **Then** PayLink converts the hold into a final charge, marks the payment as `Completed`, and sends an SMS and push notification to the customer.

* **Wallet Balance & Concurrency Validation:**

  * **Given** a customer attempts to pay a bill when their available wallet balance is less than the total amount,

    **When** the payment request is validated,

    **Then** the payment is immediately `Rejected` without holding any funds, and the wallet balance never goes negative.

  * **Given** two concurrent payment requests arrive at the same moment from the same wallet whose available balance covers only one,

    **When** both requests are processed,

    **Then** only one payment succeeds in holding funds and proceeding, while the other is `Rejected` due to insufficient funds, ensuring zero negative balances.

### US-03: Pay a NetCo Batch Bill from Wallet Balance

**Priority:** Should / Optional (Section 2.4, Section 2.5, Section 2.6, FR-5, FR-9, FR-12, FR-15, FR-22)

**As a** customer,

**I want to** manually enter my NetCo bill amount and pay it from my PayLink wallet through the daily batch process,

**So that** I can settle my internet bill even though NetCo does not support live bill inquiry.

**Acceptance Criteria:**

* **Manual Bill Amount & Fee Calculation:**

  * **Given** a customer selects NetCo (which does not support live bill inquiry),

    **When** the customer enters the bill amount manually,

    **Then** PayLink validates the entered amount against payment limits and catalog rules, calculates the tiered internet service fee (`2 EGP` up to `200 EGP`, `4 EGP` above `200 EGP`, or `0.00 EGP` during an active promotion), and displays the total amount (`bill amount + service fee`) before confirmation.

* **Hold Funds:**

  * **Given** an unblocked customer has sufficient available wallet balance to cover the total amount and passes all fraud and limit checks for a NetCo payment,

    **When** the customer confirms the NetCo payment,

    **Then** PayLink moves the total amount from the customer's `available balance` to `held balance` through a ledger entry and sets the payment state to `FundsHeld`.

  * **Given** a customer's available wallet balance is less than the NetCo total amount,

    **When** the customer attempts to confirm the payment,

    **Then** the payment is immediately `Rejected` without holding any funds, and the wallet balance never goes negative.

* **Daily Batch CSV Submission:**

  * **Given** one or more NetCo payments are in the `FundsHeld` state,

    **When** PayLink generates and uploads the daily batch CSV file to NetCo,

    **Then** the confirmed NetCo payments are included in the batch, their status transitions to `SentToBiller`, and the funds remain in `held balance` while awaiting the result CSV the next morning.

* **Successful NetCo Batch Result:**

  * **Given** a NetCo payment is in the `SentToBiller` state awaiting batch settlement,

    **When** the next morning's result CSV confirms successful payment,

    **Then** PayLink converts the held funds into a final charge through ledger entries, credits its service fee income, marks the payment as `Completed`, and sends an SMS and push notification to the customer.

* **Failed NetCo Batch Result:**

  * **Given** a NetCo payment is in the `SentToBiller` state awaiting batch settlement,

    **When** the next morning's result CSV indicates payment failure,

    **Then** PayLink marks the payment as `Failed`, releases the held funds back to the customer's `available balance` through a ledger entry (transitioning to `Refunded`), and sends an SMS and push notification explaining the failure.

### US-04: Release Held Funds on Failed Live Biller Payment

**Priority:** Must (Section 2.2, Section 2.7, FR-12, FR-22)

**As a** customer,

**I want** my held wallet funds to be returned if a live biller refuses my payment,

**So that** I do not lose money for an unpaid bill.

**Acceptance Criteria:**

* **Given** a payment is in the `SentToBiller` state with funds held in the customer's wallet,

  **When** the biller refuses the payment (e.g., AquaCo returns an error code or payment exceeds the bill amount),

  **Then** the payment transitions to `Failed`, the held funds are released back to the customer's `available balance` via a ledger entry, the payment transitions to `Refunded`, and the customer receives an SMS and push notification with a clear failure reason.

### US-05: Agent Payment on Behalf of Customer and Commission Credit

**Priority:** Should (Section 2.2, Section 2.6, FR-17)

**As an** agent,

**I want to** pay a bill on behalf of a customer using a PayLink terminal and earn a commission,

**So that** I am compensated for facilitating customer bill payments.

**Acceptance Criteria:**

* **Given** an agent submits a bill payment on behalf of a customer and the biller confirms the payment as `Completed`,

  **When** the hold is converted into a final charge,

  **Then** PayLink calculates the agent commission as `40%` of the service fee (using exact decimal arithmetic) and credits it to the agent's wallet via a ledger entry.

## 3. Idempotency

### US-06: Idempotent Payment Request Handling

**Priority:** Must (Section 2.3, Section 2.7, FR-10)

**As a** customer or API client,

**I want** repeated payment requests with the same idempotency key to return the original result without charging me again,

**So that** network retries or double-taps never cause duplicate payments.

**Acceptance Criteria:**

* **Given** a payment request with a unique `idempotency key` has already been processed (or is currently being processed),

  **When** the client sends the exact same payment request again with the same `idempotency key` (e.g., due to a slow network),

  **Then** PayLink does not create a second payment, does not hold or deduct additional funds from the wallet, and returns the original payment result.

### US-07: Duplicate Asynchronous Biller Callback Handling

**Priority:** Must (Section 2.7, FR-14)

**As a** system operator,

**I want** duplicate callbacks from asynchronous billers (such as TopUpNet) to be ignored after the first is processed,

**So that** a payment is completed and settled only once.

**Acceptance Criteria:**

* **Given** TopUpNet has already sent a `"success"` callback for a payment and the payment has transitioned to `Completed`,

  **When** TopUpNet sends a duplicate `"success"` callback for the same payment reference,

  **Then** PayLink ignores the duplicate callback, logs the event, and does not alter the wallet balance, ledger, or payment state.

## 4. Payment States and Transitions

### US-08: Enforce Strict Payment State Machine

**Priority:** Must (Section 2.5, FR-11)

**As a** system architect,

**I want** every payment to exist in exactly one valid state and follow only the defined state transitions,

**So that** money movements and payment statuses remain strictly consistent across both real-time and batch billers.

**Acceptance Criteria:**

* **Given** a newly created payment in the `Initiated` state,

  **When** fraud checks pass and the wallet has sufficient available funds,

  **Then** the payment transitions to `FundsHeld` (where money is reserved in the customer's wallet).

* **Given** a newly created payment in the `Initiated` state,

  **When** a fraud check fails or wallet funds are insufficient,

  **Then** the payment transitions to `Rejected` (a final state).

* **Given** a payment in the `FundsHeld` state,

  **When** the payment request is dispatched to a live/asynchronous biller OR included in the submitted daily batch CSV for NetCo,

  **Then** the payment transitions to `SentToBiller`.

* **Given** a payment in the `SentToBiller` state,

  **When** the live/asynchronous biller confirms the payment OR NetCo's next-morning result CSV confirms success,

  **Then** the payment transitions to `Completed` (a final state).

* **Given** a payment in the `SentToBiller` state,

  **When** the live/asynchronous biller refuses the payment OR NetCo's next-morning result CSV confirms failure,

  **Then** the payment transitions to `Failed`, and once the hold is released to the wallet, it transitions to `Refunded` (a final state).

* **Given** a payment is in any final state (`Completed`, `Rejected`, or `Refunded`) or an invalid transition is attempted (e.g., `Initiated` directly to `Completed`, or introducing non-existent states),

  **When** any component attempts an unauthorized transition,

  **Then** the system blocks the transition and keeps the payment in its current valid state.

### US-09: Timeout Handling, Retries, and Reconciliation Resolution for Unknown Payments

**Priority:** Must (Section 2.5, Section 2.6, Section 2.7, FR-13)

**As a** customer,

**I want** timed-out payments to be safely verified with the biller before any money is refunded or finalized,

**So that** I am neither double-charged nor refunded for a bill the biller actually accepted.

**Acceptance Criteria:**

* **Given** a payment is in the `SentToBiller` state for a live biller,

  **When** the biller does not respond within `10 seconds`,

  **Then** the payment transitions to `Unknown`, the funds remain in `held balance` (never refunded automatically), and the customer is informed that the payment is being processed.

* **Given** a payment is in the `Unknown` state,

  **When** the retry schedule executes,

  **Then** PayLink re-queries the biller up to `3 times` (at `1 minute`, `5 minutes`, and `15 minutes`) before waiting for nightly reconciliation.

* **Given** a payment is in the `Unknown` state and a retry, late callback, or settlement file confirms the biller received the payment,

  **When** confirmation is recorded,

  **Then** the payment transitions to `Completed` and the held funds are finalized as a charge.

* **Given** a payment is in the `Unknown` state and the biller explicitly refuses it on retry/callback,

  **When** refusal is confirmed,

  **Then** the payment transitions to `Failed` and subsequently to `Refunded` once the hold is released.

* **Given** a payment remains in the `Unknown` state after exhausting the 3 retries and is not found in the initial nightly settlement file,

  **When** nightly reconciliation runs,

  **Then** the payment stays in `Unknown` (with funds still held) and waits for additional reconciliation cycles before being marked as `Failed` and refunded.

## 5. Payment Limits and Fraud Checks

### US-10: Enforce Single-Payment and Daily Cumulative Limits

**Priority:** Must (Section 2.6, FR-1, FR-2, FR-18)

**As a** compliance and risk manager,

**I want** single-payment and daily cumulative limits enforced on the total payment amount across all active/completed payment states,

**So that** PayLink complies with account tier restrictions.

**Acceptance Criteria:**

* **Given** a customer initiates a payment where the total amount (`bill amount + service fee`) is less than `5 EGP` or greater than `10,000 EGP`,

  **When** the fraud and limit checks run,

  **Then** the payment is `Rejected` with a clear reason indicating the single-payment limit (`5 EGP` minimum / `10,000 EGP` maximum) was violated.

* **Given** a customer with a `basic` verification level initiates a payment,

  **When** the total amount of the new payment plus all of the customer's payments from the current day (across `Initiated`, `FundsHeld`, `SentToBiller`, `Unknown`, and `Completed` states) exceeds `5,000 EGP`,

  **Then** the payment is `Rejected` with a clear reason indicating the daily limit has been exceeded.

* **Given** a customer with a `verified` verification level initiates a payment,

  **When** the total amount of the new payment plus all of the customer's payments from the current day (across all non-rejected/non-refunded states) exceeds `30,000 EGP`,

  **Then** the payment is `Rejected` with a clear reason indicating the daily limit has been exceeded.

### US-11: Automated Velocity Check and Temporary Account Block

**Priority:** Should (Section 2.6, FR-19)

**As a** fraud prevention system,

**I want to** automatically block an account for 10 minutes if more than 5 payments are attempted within 60 seconds,

**So that** rapid automated abuse or compromised accounts are stopped immediately.

**Acceptance Criteria:**

* **Given** a customer account has already made `5 payments` within the last `60 seconds`,

  **When** a `6th payment` is initiated from that account within the same 60-second window,

  **Then** the payment is `Rejected` and the account is automatically blocked for `10 minutes`.

* **Given** an account is temporarily blocked due to the velocity rule,

  **When** the customer attempts another payment before the 10-minute duration expires,

  **Then** the fraud check fails and the payment is `Rejected`.

* **Given** the 10-minute velocity block duration has elapsed,

  **When** the customer initiates a new valid payment (and no support block is active),

  **Then** the velocity check passes.

### US-12: Manual Account Blocking and Unblocking by Support

**Priority:** Should (FR-21, FR-25)

**As a** support employee,

**I want to** manually block and unblock customer accounts with a mandatory reason,

**So that** suspicious or compromised accounts can be frozen indefinitely until investigated and cleared.

**Acceptance Criteria:**

* **Given** a support employee selects a customer account and provides a mandatory reason for blocking,

  **When** the support employee submits the block action,

  **Then** the account is marked as blocked indefinitely, all subsequent payment attempts from that account are `Rejected` by the fraud check chain, and the action (including who performed it, timestamp, and reason) is recorded in the audit log.

* **Given** a support employee attempts to block or unblock an account without providing a reason,

  **When** the request is submitted,

  **Then** the system rejects the action and requires a reason to be entered.

* **Given** an account is indefinitely blocked by support,

  **When** a support employee submits an unblock action with a mandatory reason,

  **Then** the block is lifted, the customer can resume making payments, and the unblock action and reason are recorded in the audit log.

## 6. Payment History

### US-13: View Wallet Balance and Simple Transaction History (Customer)

**Priority:** Must (FR-3)

**As a** customer,

**I want to** view my current wallet balances and a simple list of my transactions,

**So that** I can track my spending, top-ups, and payment statuses.

**Acceptance Criteria:**

* **Given** an authenticated customer opens their wallet/transaction history screen,

  **When** the history is retrieved,

  **Then** PayLink displays the customer's current `available balance` and `held balance` (computed from the ledger) alongside a chronological list of transactions showing the `date`, `transaction type` (e.g., top-up, bill payment, hold, refund), `amount`, `reference`, and `current status`.

### US-14: Search Payment by Reference and View Detailed Audit History (Support)

**Priority:** Must (FR-20, FR-25)

**As a** support employee,

**I want to** search for any payment by its unique reference and view its full technical and financial history,

**So that** I can investigate customer inquiries, stuck payments, and reconciliation discrepancies.

**Acceptance Criteria:**

* **Given** a support employee enters a valid payment reference into the support search tool,

  **When** the search is executed,

  **Then** PayLink displays the detailed payment timeline, including all `state transitions with exact timestamps`, `biller responses and error codes`, and all `related ledger movements` (holds, charges, fee credits, commissions, and refunds).

* **Given** a support employee searches for a payment reference that does not exist,

  **When** the search is executed,

  **Then** the system displays a clear message indicating no payment was found for that reference.