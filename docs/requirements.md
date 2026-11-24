# PayLink Requirements

## 1. Project Summary

Millions of people in Egypt pay utility bills (electricity, water, mobile, internet) every month, and many still have to queue at the biller's office or rely on shops that handle payments manually. Customers want a fast, convenient way to pay, and billers want to be paid quickly and correctly. A company that sits between them is PayLink which holds customers' money in wallets, so it carries a heavy responsibility: a customer who is charged twice, or charged for a payment the biller never received, costs the company money and trust, and may bring regulator attention.

PayLink is a backend system that lets customers pay utility bills from a digital wallet, either through the mobile app or through agents who run a PayLink terminal in a shop. The system:

- **Is correct with money.** Every balance change is recorded as a ledger entry, and balances are computed from the ledger, never overwritten. Money is held before a biller is called, and released or refunded only when it is certain the biller did not receive the payment. Idempotency and concurrency control prevent double charges and negative balances.
- **Is easy to extend.** Each biller is hidden behind its own adapter, and fees, fraud checks and notifications are configurable, so a new biller, fee rule or notification channel needs only a new integration and configuration.
- **Handles failure explicitly.** Each payment follows a fixed life cycle with timeouts, retries and callbacks, and uncertain payments wait in an Unknown state until the outcome is confirmed.
- **Stays available under load.** Billers are isolated from each other, so one outage does not stop payments to the others, even on the busiest day of the month.
- **Can be audited and reconciled.** Every money movement and admin action records who, when and why, and each night PayLink's records are compared with each biller's settlement file to flag differences.


## 2. Stakeholders

| Stakeholder | Role | Interest |
|---|---|---|
| **Customers** | End users paying bills from their wallet | Correct charges, fast payments, clear status and failure reasons, money returned when a payment fails |
| **Agents** | Shop owners paying on behalf of customers and handling cash top-ups | Reliable terminal, accurate commission (40% of the service fee) credited to their wallet |
| **Billers** (ElectroCo, AquaCo, TopUpNet, NetCo) | Companies receiving payments | Being paid correctly and quickly, no duplicate payments, settlement records that match |
| **PayLink management** | Business owners | Fee revenue, low fraud and loss, easy onboarding of new billers, customer trust |
| **Admins** | Configure billers, services, fees and limits | Changing rules without redeploying, daily totals, audit trail of admin actions |
| **Support employees** | Handle complaints and disputes | Finding a payment by reference with full history, blocking and unblocking accounts, approving refunds, reviewing reconciliation differences |
| **Regulators** | External oversight of wallet providers | Safe handling of customer funds, traceable transactions, verification levels and limits enforced |


## 3. Functional Requirements / User Stories
## Accounts and Wallet

### US-01 - Customer Registration

| *Actor* | New customer |
|---|---|
| *User Story* | As a new customer, I want to register so that I can use PayLink to pay my bills. |
| *Functional Requirement* | *FR-1:* A customer can register and has a basic verification level. |
| *Acceptance Criteria* | *Scenario 1: Valid registration<br>Given* a visitor who is not yet registered<br>*When* they submit valid registration details<br>*Then* a customer account is created with the basic verification level.<br><br>*Scenario 2: Invalid details<br>Given* a visitor who submits invalid details<br>*When* they submit the registration<br>*Then* it is rejected with a clear reason. |

### US-02 - Customer Verification

| *Actor* | Basic customer |
|---|---|
| *User Story* | As a basic customer, I want to be upgraded to verified so that my daily payment limit is higher. |
| *Functional Requirement* | *FR-2:* A customer can be upgraded to verified, which raises limits. |
| *Acceptance Criteria* | *Scenario 1: Upgrade to verified<br>Given* a basic customer with a daily limit of 5,000 EGP<br>*When* they are upgraded to verified<br>*Then* their daily limit becomes 30,000 EGP. |

### US-03 - View Wallet Balance

| *Actor* | Customer |
|---|---|
| *User Story* | As a customer, I want to see my available and held balance so that I know how much I can spend. |
| *Functional Requirement* | *FR-3:* A customer can view wallet balance (available and held) and transaction history. |
| *Acceptance Criteria* | *Scenario 1: Open the wallet<br>Given* a customer with ledger entries<br>*When* they open their wallet<br>*Then* the available and held balances are shown. |

### US-04 - View Transaction History

| *Actor* | Customer |
|---|---|
| *User Story* | As a customer, I want to see my transaction history so that I can check my money movements. |
| *Functional Requirement* | *FR-3:* A customer can view wallet balance (available and held) and transaction history. |
| *Acceptance Criteria* | *Scenario 1: Request the history<br>Given* a customer<br>*When* they request their transaction history<br>*Then* their transactions are listed. |

### US-05 - Wallet Top-Up

| *Actor* | Customer |
|---|---|
| *User Story* | As a customer, I want to top up my wallet by simulated card or agent cash so that I have money to pay my bills. |
| *Functional Requirement* | *FR-4:* A customer can top up the wallet (simulated card or agent cash). |
| *Acceptance Criteria* | *Scenario 1: Successful card top-up<br>Given* a customer and a successful simulated card payment<br>*When* they top up 500.00 EGP<br>*Then* their available balance increases by 500.00 EGP. |

### US-06 - Ledger Entries

| *Actor* | Support employee |
|---|---|
| *User Story* | As a support employee, I want every balance change recorded as a ledger entry so that I can trace exactly how a customer's balance was reached when they raise a complaint. |
| *Functional Requirement* | *FR-5:* Every balance change creates a ledger entry; balances are computed from the ledger. |
| *Acceptance Criteria* | *Scenario 1: Entry for every change<br>Given* any balance change<br>*When* it happens<br>*Then* a ledger entry is created.<br><br>*Scenario 2: Balance from the ledger<br>Given* a wallet<br>*When* its balance is requested<br>*Then* it equals the sum of its ledger entries. |

### US-07 - Hold and Release of Funds

| *Actor* | Customer |
|---|---|
| *User Story* | As a customer, I want my funds held before the biller is called and released if the payment fails so that I am not charged for a payment that did not happen. |
| *Functional Requirement* | *FR-12:* Funds are held before the biller is called and released if the payment fails. |
| *Acceptance Criteria* | *Scenario 1: Funds held<br>Given* a customer with enough funds<br>*When* they pay a bill<br>*Then* the total moves from their available balance to their held balance before the biller is called.<br><br>*Scenario 2: Failed payment<br>Given* a payment that fails<br>*When* the failure is recorded<br>*Then* the held amount is released back to the customer's available balance.<br><br>*Scenario 3: Unknown payment<br>Given* a payment in Unknown<br>*When* time passes<br>*Then* the hold is not released until the payment becomes Failed (section 2.5). |

### US-08 - Request a Refund of a Completed Payment

| *Actor* | Customer |
|---|---|
| *User Story* | As a customer, I want to request a refund of a completed payment so that I can recover money I paid by mistake. |
| *Functional Requirement* | *FR-27:* A customer can request a refund of a completed payment; support approves it. |
| *Acceptance Criteria* | *Scenario 1: Completed payment<br>Given* a completed payment<br>*When* the customer requests a refund<br>*Then* the request is recorded as pending and waits for support.<br><br>*Scenario 2: Payment not completed<br>Given* a payment that is not completed<br>*When* the customer requests a refund<br>*Then* the request is not accepted. |

### US-09 - Approve a Refund Request

| *Actor* | Support employee |
|---|---|
| *User Story* | As a support employee, I want to approve a customer's refund request so that refunds are controlled and only given when justified. |
| *Functional Requirement* | *FR-27:* A customer can request a refund of a completed payment; support approves it. |
| *Acceptance Criteria* | *Scenario 1: Approved request<br>Given* a pending refund request<br>*When* support approves it<br>*Then* the amount is returned to the customer's wallet.<br><br>*Scenario 2: Not yet decided<br>Given* a pending refund request<br>*When* support has not yet decided<br>*Then* the wallet is unchanged. |

### US-10 - View Wallet Balance and Simple Transaction History (Customer)

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to view my current wallet balances and a simple list of my transactions, so that I can track my spending, top-ups, and payment statuses. |
| **Priority / Requirement** | Must (FR-3) |
| **Acceptance Criteria** | **Given** an authenticated customer opens their wallet/transaction history screen,<br>**When** the history is retrieved,<br>**Then** PayLink displays the customer's current `available balance` and `held balance` (computed from the ledger) alongside a chronological list of transactions showing the `date`, `transaction type` (e.g., top-up, bill payment, hold, refund), `amount`, `reference`, and `current status`. |

### US-11  - Log Money Movements

| **Actor** | Support employee |
|---|---|
| **User Story** | As a support employee, I want every money movement written to an audit log, so that I can trace who, when and why a balance changed. |
| **Functional Requirement** | **FR-25:** Every money movement and admin action is written to an audit log |
| **Acceptance Criteria** | **Scenario 1: Money movement is logged**<br>**Given** a money movement occurs<br>**When** the movement is recorded<br>**Then** an audit log entry is written for that movement.<br><br>**Scenario 2: Audit entry details**<br>**Given** an audit log entry is written for a money movement<br>**When** the entry is stored<br>**Then** it records who performed the movement, when it occurred, and why.<br><br>**Scenario 3: Every movement is logged**<br>**Given** several money movements occur<br>**When** each movement completes<br>**Then** each movement has its own audit log entry. |

### US-12  - Log Admin Actions

| **Actor** | Administrator |
|---|---|
| **User Story** | As an administrator, I want every admin action written to an audit log, so that changes made in the system can be traced. |
| **Functional Requirement** | **FR-25:** Every money movement and admin action is written to an audit log |
| **Acceptance Criteria** | **Scenario 1: Admin action is logged**<br>**Given** an admin performs an action<br>**When** the action completes<br>**Then** an audit log entry is written for that action.<br><br>**Scenario 2: Every action is logged**<br>**Given** several admin actions are performed<br>**When** each action completes<br>**Then** each action has its own audit log entry. |

## Biller Catalog

### US-13  - Add a New Biller

| **Actor** | Admin |
|---|---|
| **User Story** | As an admin, I want to add a new biller with its services, required input fields and minimum and maximum amounts, so that customers can pay that biller's bills through PayLink. |
| **Functional Requirement** | **FR-6:** An admin can add, edit and disable billers and services |
| **Acceptance Criteria** | **Scenario 1: Valid biller**<br>**Given** I am logged in as an admin and I enter a unique biller name, a service type, a protocol and at least one service<br>**When** I submit the form<br>**Then** the biller is saved as *active*, its ID is returned, and an audit log entry records who created it, when and why.<br><br>**Scenario 2: Invalid data**<br>**Given** I submit a biller with a missing name, a duplicate name, or a minimum amount greater than the maximum<br>**When** the system validates the request<br>**Then** the request is rejected with a clear message for each invalid field and nothing is saved.<br><br>**Scenario 3: Not an admin**<br>**Given** I am logged in as a customer or support employee<br>**When** I try to add a biller<br>**Then** the request is rejected as forbidden and no biller is created. |

### US-14  - Edit an Existing Biller or Service

| **Actor** | Admin |
|---|---|
| **User Story** | As an admin, I want to edit a biller's details, required fields and amount limits, so that I can keep the catalog correct without redeploying the system. |
| **Functional Requirement** | **FR-6:** An admin can add, edit and disable billers and services |
| **Acceptance Criteria** | **Scenario 1: Successful edit**<br>**Given** an active biller exists with a minimum of 5 EGP and a maximum of 10,000 EGP<br>**When** I change its maximum to 5,000 EGP and save<br>**Then** the new limit applies to the next inquiry and payment without a redeploy, and the audit log stores the old value, the new value, who changed it and when.<br><br>**Scenario 2: Invalid edit**<br>**Given** I edit a biller<br>**When** the new minimum is greater than the maximum, or a required field is removed<br>**Then** the change is rejected with a clear reason and the saved biller stays unchanged.<br><br>**Scenario 3: Payments in progress**<br>**Given** a payment is already in progress for that biller<br>**When** I edit the biller<br>**Then** that payment continues with the values it started with. |

### US-15  - Disable and Re-enable a Biller or Service

| **Actor** | Admin |
|---|---|
| **User Story** | As an admin, I want to disable a biller or one of its services, so that customers cannot pay it when it is in maintenance or has a problem, and enable it again when it is ready. |
| **Functional Requirement** | **FR-6:** An admin can add, edit and disable billers and services |
| **Acceptance Criteria** | **Scenario 1: Disable**<br>**Given** an active biller exists<br>**When** I disable it<br>**Then** its status becomes *disabled*, it no longer appears in the customer list, and new inquiries and payments are rejected with the reason "biller unavailable".<br><br>**Scenario 2: Payments already sent**<br>**Given** a payment to that biller is already in `SentToBiller` or `Unknown`<br>**When** I disable the biller<br>**Then** the payment continues through its normal life cycle, including callbacks and retries.<br><br>**Scenario 3: Re-enable**<br>**Given** a biller is disabled<br>**When** I enable it again<br>**Then** it appears in the customer list and accepts payments again.<br><br>**Scenario 4: Audit**<br>**Given** I disable or enable a biller<br>**When** the action completes<br>**Then** an audit log entry records who did it, when and why. |

### US-16  - View the List of Available Billers

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to see the list of available billers, so that I can choose the company whose bill I want to pay. |
| **Functional Requirement** | **FR-7:** A customer can see the list of billers and the input fields each requires |
| **Acceptance Criteria** | **Scenario 1: Active billers only**<br>**Given** the catalog has active and disabled billers<br>**When** I open the biller list<br>**Then** I see only the active billers, each with its name and service type (electricity, water, mobile, internet).<br><br>**Scenario 2: Empty catalog**<br>**Given** no biller is active<br>**When** I open the biller list<br>**Then** I get an empty list with a clear message, not an error. |

### US-17  - View the Required Input Fields of a Biller

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to see which details a biller needs (such as a meter number or phone number) and its minimum and maximum amounts, so that I can enter the right information the first time. |
| **Functional Requirement** | **FR-7:** A customer can see the list of billers and the input fields each requires |
| **Acceptance Criteria** | **Scenario 1: Fields shown**<br>**Given** I select an active service such as ElectroCo electricity<br>**When** I request its details<br>**Then** I see each required field with its label, type and validation rule (for example, meter number), plus the minimum and maximum amounts.<br><br>**Scenario 2: Unknown or disabled service**<br>**Given** I request a service that does not exist or is disabled<br>**When** the system looks it up<br>**Then** it returns a "not found or unavailable" response and no fields are shown. |

### US-18  - Validate Required Fields Before Contacting the Biller

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want the system to check that I filled in all required fields before it contacts the biller, so that I get immediate feedback and don't wait for a biller error. |
| **Functional Requirement** | **FR-7:** A customer can see the list of billers and the input fields each requires |
| **Acceptance Criteria** | **Scenario 1: Missing field**<br>**Given** a biller requires a meter number<br>**When** I submit an inquiry without it<br>**Then** the request is rejected, the missing field is named in the message, and no call is made to the biller.<br><br>**Scenario 2: Wrong format**<br>**Given** a biller requires a phone number in a specific format<br>**When** I enter a value that breaks the validation rule<br>**Then** the system rejects it with a clear message and makes no biller call.<br><br>**Scenario 3: All fields valid**<br>**Given** I fill in every required field correctly<br>**When** I submit the inquiry<br>**Then** the system forwards it to the biller's integration. |

## Payment Processing

### US-19 - Live Bill Inquiry with Fee and Total Calculation

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to inquire about my bill using my required biller input (e.g., meter number or phone number) for billers that support live inquiry, so that I can see the bill amount, service fee, and total amount before paying. |
| **Priority / Requirement** | Must (FR-8, FR-16) |
| **Acceptance Criteria** | **Scenario 1:**<br>**Given** a customer selects an active live-inquiry biller (such as ElectroCo, AquaCo, or TopUpNet; excluding batch-only billers like NetCo) and enters valid required input details (e.g., meter number or phone number),<br>**When** the customer submits a bill inquiry,<br>**Then** PayLink queries the biller and displays the bill amount due, the calculated service fee based on the biller's fee rule (or `0.00 EGP` during an active promotion period for that biller), and the exact total amount (`bill amount + service fee`).<br><br>**Scenario 2:**<br>**Given** a customer submits a bill inquiry with an invalid or non-existent meter/account identifier,<br>**When** the biller returns an error or not-found response,<br>**Then** PayLink displays a clear error message to the customer and does not proceed to payment. |

### US-20 - Pay a Live or Asynchronous Bill from Wallet Balance

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to pay my bill for live or asynchronous billers using my PayLink wallet balance, so that my utility bill is settled without visiting a physical office. |
| **Priority / Requirement** | Must (Section 2.2, Section 2.4, FR-5, FR-9, FR-12, FR-15, FR-22) |
| **Acceptance Criteria** | **Standard Live & Asynchronous Payment Flow:**<br>**Given** an unblocked customer has sufficient available wallet balance to cover the total amount (`bill amount + service fee`) and passes all fraud and limit checks,<br>**When** the customer confirms the bill payment for a live or asynchronous biller,<br>**Then** the system moves the total amount from the customer's `available balance` to `held balance` via a ledger entry, transitions the payment to `FundsHeld`, sends the payment request with a unique reference to the biller, and transitions the payment to `SentToBiller`.<br><br>**Given** a live biller (e.g., ElectroCo or AquaCo) confirms the payment within the 10-second timeout,<br>**When** confirmation is received,<br>**Then** PayLink converts the held funds into a final charge via ledger entries, credits its service fee income, marks the payment as `Completed`, and sends an SMS and push notification receipt to the customer.<br><br>**Given** an asynchronous biller (e.g., TopUpNet) initially replies `"accepted"` and later invokes the callback URL with `"success"`,<br>**When** the `"success"` callback is processed,<br>**Then** PayLink converts the hold into a final charge, marks the payment as `Completed`, and sends an SMS and push notification to the customer.<br><br>**Wallet Balance & Concurrency Validation:**<br>**Given** a customer attempts to pay a bill when their available wallet balance is less than the total amount,<br>**When** the payment request is validated,<br>**Then** the payment is immediately `Rejected` without holding any funds, and the wallet balance never goes negative.<br><br>**Given** two concurrent payment requests arrive at the same moment from the same wallet whose available balance covers only one,<br>**When** both requests are processed,<br>**Then** only one payment succeeds in holding funds and proceeding, while the other is `Rejected` due to insufficient funds, ensuring zero negative balances. |

### US-21 - Pay a NetCo Batch Bill from Wallet Balance

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to manually enter my NetCo bill amount and pay it from my PayLink wallet through the daily batch process, so that I can settle my internet bill even though NetCo does not support live bill inquiry. |
| **Priority / Requirement** | Should / Optional (Section 2.4, Section 2.5, Section 2.6, FR-5, FR-9, FR-12, FR-15, FR-22) |
| **Acceptance Criteria** | **Manual Bill Amount & Fee Calculation:**<br>**Given** a customer selects NetCo (which does not support live bill inquiry),<br>**When** the customer enters the bill amount manually,<br>**Then** PayLink validates the entered amount against payment limits and catalog rules, calculates the tiered internet service fee (`2 EGP` up to `200 EGP`, `4 EGP` above `200 EGP`, or `0.00 EGP` during an active promotion), and displays the total amount (`bill amount + service fee`) before confirmation.<br><br>**Hold Funds:**<br>**Given** an unblocked customer has sufficient available wallet balance to cover the total amount and passes all fraud and limit checks for a NetCo payment,<br>**When** the customer confirms the NetCo payment,<br>**Then** PayLink moves the total amount from the customer's `available balance` to `held balance` through a ledger entry and sets the payment state to `FundsHeld`.<br><br>**Given** a customer's available wallet balance is less than the NetCo total amount,<br>**When** the customer attempts to confirm the payment,<br>**Then** the payment is immediately `Rejected` without holding any funds, and the wallet balance never goes negative.<br><br>**Daily Batch CSV Submission:**<br>**Given** one or more NetCo payments are in the `FundsHeld` state,<br>**When** PayLink generates and uploads the daily batch CSV file to NetCo,<br>**Then** the confirmed NetCo payments are included in the batch, their status transitions to `SentToBiller`, and the funds remain in `held balance` while awaiting the result CSV the next morning.<br><br>**Successful NetCo Batch Result:**<br>**Given** a NetCo payment is in the `SentToBiller` state awaiting batch settlement,<br>**When** the next morning's result CSV confirms successful payment,<br>**Then** PayLink converts the held funds into a final charge through ledger entries, credits its service fee income, marks the payment as `Completed`, and sends an SMS and push notification to the customer.<br><br>**Failed NetCo Batch Result:**<br>**Given** a NetCo payment is in the `SentToBiller` state awaiting batch settlement,<br>**When** the next morning's result CSV indicates payment failure,<br>**Then** PayLink marks the payment as `Failed`, releases the held funds back to the customer's `available balance` through a ledger entry (transitioning to `Refunded`), and sends an SMS and push notification explaining the failure. |

### US-22 - Release Held Funds on Failed Live Biller Payment

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want my held wallet funds to be returned if a live biller refuses my payment, so that I do not lose money for an unpaid bill. |
| **Priority / Requirement** | Must (Section 2.2, Section 2.7, FR-12, FR-22) |
| **Acceptance Criteria** | **Given** a payment is in the `SentToBiller` state with funds held in the customer's wallet,<br>**When** the biller refuses the payment (e.g., AquaCo returns an error code or payment exceeds the bill amount),<br>**Then** the payment transitions to `Failed`, the held funds are released back to the customer's `available balance` via a ledger entry, the payment transitions to `Refunded`, and the customer receives an SMS and push notification with a clear failure reason. |

### US-23 - Idempotent Payment Request Handling

| **Actor** | Customer or API client |
|---|---|
| **User Story** | As a customer or API client, I want repeated payment requests with the same idempotency key to return the original result without charging me again, so that network retries or double-taps never cause duplicate payments. |
| **Priority / Requirement** | Must (Section 2.3, Section 2.7, FR-10) |
| **Acceptance Criteria** | **Given** a payment request with a unique `idempotency key` has already been processed (or is currently being processed),<br>**When** the client sends the exact same payment request again with the same `idempotency key` (e.g., due to a slow network),<br>**Then** PayLink does not create a second payment, does not hold or deduct additional funds from the wallet, and returns the original payment result. |

### US-24 - Enforce Strict Payment State Machine

| **Actor** | System architect |
|---|---|
| **User Story** | As a system architect, I want every payment to exist in exactly one valid state and follow only the defined state transitions, so that money movements and payment statuses remain strictly consistent across both real-time and batch billers. |
| **Priority / Requirement** | Must (Section 2.5, FR-11) |
| **Acceptance Criteria** | **Scenario 1:**<br>**Given** a newly created payment in the `Initiated` state,<br>**When** fraud checks pass and the wallet has sufficient available funds,<br>**Then** the payment transitions to `FundsHeld` (where money is reserved in the customer's wallet).<br><br>**Scenario 2:**<br>**Given** a newly created payment in the `Initiated` state,<br>**When** a fraud check fails or wallet funds are insufficient,<br>**Then** the payment transitions to `Rejected` (a final state).<br><br>**Scenario 3:**<br>**Given** a payment in the `FundsHeld` state,<br>**When** the payment request is dispatched to a live/asynchronous biller OR included in the submitted daily batch CSV for NetCo,<br>**Then** the payment transitions to `SentToBiller`.<br><br>**Scenario 4:**<br>**Given** a payment in the `SentToBiller` state,<br>**When** the live/asynchronous biller confirms the payment OR NetCo's next-morning result CSV confirms success,<br>**Then** the payment transitions to `Completed` (a final state).<br><br>**Scenario 5:**<br>**Given** a payment in the `SentToBiller` state,<br>**When** the live/asynchronous biller refuses the payment OR NetCo's next-morning result CSV confirms failure,<br>**Then** the payment transitions to `Failed`, and once the hold is released to the wallet, it transitions to `Refunded` (a final state).<br><br>**Scenario 6:**<br>**Given** a payment is in any final state (`Completed`, `Rejected`, or `Refunded`) or an invalid transition is attempted (e.g., `Initiated` directly to `Completed`, or introducing non-existent states),<br>**When** any component attempts an unauthorized transition,<br>**Then** the system blocks the transition and keeps the payment in its current valid state. |

### US-25 - Timeout Handling, Retries, and Reconciliation Resolution for Unknown Payments

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want timed-out payments to be safely verified with the biller before any money is refunded or finalized, so that I am neither double-charged nor refunded for a bill the biller actually accepted. |
| **Priority / Requirement** | Must (Section 2.5, Section 2.6, Section 2.7, FR-13) |
| **Acceptance Criteria** | **Scenario 1:**<br>**Given** a payment is in the `SentToBiller` state for a live biller,<br>**When** the biller does not respond within `10 seconds`,<br>**Then** the payment transitions to `Unknown`, the funds remain in `held balance` (never refunded automatically), and the customer is informed that the payment is being processed.<br><br>**Scenario 2:**<br>**Given** a payment is in the `Unknown` state,<br>**When** the retry schedule executes,<br>**Then** PayLink re-queries the biller up to `3 times` (at `1 minute`, `5 minutes`, and `15 minutes`) before waiting for nightly reconciliation.<br><br>**Scenario 3:**<br>**Given** a payment is in the `Unknown` state and a retry, late callback, or settlement file confirms the biller received the payment,<br>**When** confirmation is recorded,<br>**Then** the payment transitions to `Completed` and the held funds are finalized as a charge.<br><br>**Scenario 4:**<br>**Given** a payment is in the `Unknown` state and the biller explicitly refuses it on retry/callback,<br>**When** refusal is confirmed,<br>**Then** the payment transitions to `Failed` and subsequently to `Refunded` once the hold is released.<br><br>**Scenario 5:**<br>**Given** a payment remains in the `Unknown` state after exhausting the 3 retries and is not found in the initial nightly settlement file,<br>**When** nightly reconciliation runs,<br>**Then** the payment stays in `Unknown` (with funds still held) and waits for additional reconciliation cycles before being marked as `Failed` and refunded. |

### US-26 - Search Payment by Reference and View Detailed Audit History (Support)

| **Actor** | Support employee |
|---|---|
| **User Story** | As a support employee, I want to search for any payment by its unique reference and view its full technical and financial history, so that I can investigate customer inquiries, stuck payments, and reconciliation discrepancies. |
| **Priority / Requirement** | Must (FR-20, FR-25) |
| **Acceptance Criteria** | **Scenario 1:**<br>**Given** a support employee enters a valid payment reference into the support search tool,<br>**When** the search is executed,<br>**Then** PayLink displays the detailed payment timeline, including all `state transitions with exact timestamps`, `biller responses and error codes`, and all `related ledger movements` (holds, charges, fee credits, commissions, and refunds).<br><br>**Scenario 2:**<br>**Given** a support employee searches for a payment reference that does not exist,<br>**When** the search is executed,<br>**Then** the system displays a clear message indicating no payment was found for that reference. |

## Biller Integration

### US-27 - Duplicate Asynchronous Biller Callback Handling

| **Actor** | System operator |
|---|---|
| **User Story** | As a system operator, I want duplicate callbacks from asynchronous billers (such as TopUpNet) to be ignored after the first is processed, so that a payment is completed and settled only once. |
| **Priority / Requirement** | Must (Section 2.7, FR-14) |
| **Acceptance Criteria** | **Given** TopUpNet has already sent a `"success"` callback for a payment and the payment has transitioned to `Completed`,<br>**When** TopUpNet sends a duplicate `"success"` callback for the same payment reference,<br>**Then** PayLink ignores the duplicate callback, logs the event, and does not alter the wallet balance, ledger, or payment state. |

### US-28  - Pay ElectroCo (REST, JSON)

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to inquire about and pay my electricity bill, so that I can pay without queuing at the electricity office. |
| **Functional Requirement** | **FR-15:** The system supports at least 3 billers with different formats (ElectroCo, AquaCo, TopUpNet); NetCo batch is optional |
| **Acceptance Criteria** | **Scenario 1: Inquiry**<br>**Given** I enter a valid meter number<br>**When** the system sends the inquiry to ElectroCo in JSON over REST<br>**Then** it receives the bill within 1 second and shows me the amount due, the fee and the total.<br><br>**Scenario 2: Payment**<br>**Given** my funds are held and the request is sent to ElectroCo with a unique reference<br>**When** ElectroCo confirms immediately<br>**Then** the payment moves to `Completed`.<br><br>**Scenario 3: Internal model**<br>**Given** ElectroCo returns its own field names and amount format<br>**When** the adapter reads the response<br>**Then** it converts it to PayLink's internal model with exact decimal amounts in EGP, so no other module sees ElectroCo's format. |

### US-29  - Pay AquaCo (SOAP-style XML)

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to pay my water bill, so that I can settle it from my wallet even though the water company uses a different, slower system. |
| **Functional Requirement** | **FR-15:** The system supports at least 3 billers with different formats (ElectroCo, AquaCo, TopUpNet); NetCo batch is optional |
| **Acceptance Criteria** | **Scenario 1: XML translation**<br>**Given** I submit a valid water bill inquiry or payment<br>**When** the adapter calls AquaCo with XML over HTTP<br>**Then** it converts AquaCo's field names and response into PayLink's internal model.<br><br>**Scenario 2: Slow but within timeout**<br>**Given** AquaCo takes 2 to 4 seconds to answer<br>**When** the answer arrives before the 10-second timeout<br>**Then** the payment continues normally and does not become `Unknown`.<br><br>**Scenario 3: Refusal**<br>**Given** AquaCo refuses with an error code, for example because the amount is above the bill<br>**When** the adapter receives the code<br>**Then** the code is mapped to a PayLink reason, the payment becomes `Failed`, the hold is released, and I receive an SMS with a clear reason. |

### US-30  - Pay TopUpNet (Asynchronous Mobile Top-up)

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to top up my mobile balance and be told that it is being processed, so that I am not left confused while TopUpNet confirms later. |
| **Functional Requirement** | **FR-15:** The system supports at least 3 billers with different formats (ElectroCo, AquaCo, TopUpNet); NetCo batch is optional |
| **Acceptance Criteria** | **Scenario 1: Accepted first**<br>**Given** my funds are held and the request is sent to TopUpNet with a unique reference<br>**When** TopUpNet replies "accepted"<br>**Then** the payment stays in `SentToBiller`, my money stays held, and I am told the payment is being processed.<br><br>**Scenario 2: Final result later**<br>**Given** the payment is waiting for TopUpNet<br>**When** TopUpNet calls my callback URL with "success" or "failed"<br>**Then** the payment is completed or failed according to the life cycle in section 2.5.<br><br>**Scenario 3: Fee**<br>**Given** the top-up amount is 100 EGP<br>**When** the total is calculated<br>**Then** the fee is 1.5% with a minimum of 1 EGP (1.50 EGP in this case). |

### US-31  - Send Payments to NetCo in a Daily Batch (Optional)

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to pay my internet bill even though NetCo has no live system, so that my payment is still included in its next daily batch. |
| **Functional Requirement** | **FR-15:** The system supports at least 3 billers with different formats (ElectroCo, AquaCo, TopUpNet); NetCo batch is optional |
| **Acceptance Criteria** | **Scenario 1: Queued, not sent live**<br>**Given** NetCo has no live inquiry or payment API<br>**When** I pay an internet bill with funds held<br>**Then** the payment is queued for the next batch and I am told it will be processed later.<br><br>**Scenario 2: Daily upload**<br>**Given** payments are queued<br>**When** the daily batch runs<br>**Then** the system uploads one CSV file with all queued payments.<br><br>**Scenario 3: Result file**<br>**Given** NetCo returns a result file the next morning<br>**When** the system reads it<br>**Then** each payment is completed or failed according to its row, and failures release the hold. |

### US-32  - Process a Successful Callback

| **Actor** | System (TopUpNet callback) |
|---|---|
| **User Story** | As the system, I want to accept TopUpNet's callback and complete the payment, so that the customer's money is charged only when TopUpNet confirms the top-up. |
| **Functional Requirement** | **FR-14:** The system accepts asynchronous callbacks from TopUpNet and ignores duplicates |
| **Acceptance Criteria** | **Scenario 1: Success callback**<br>**Given** a payment is in `SentToBiller` or `Unknown` and TopUpNet calls my callback URL with a matching reference and "success"<br>**When** the system processes the callback<br>**Then** the payment becomes `Completed`, the hold becomes a final charge, PayLink's fee income is credited, and the agent commission is recorded if an agent was involved.<br><br>**Scenario 2: Notification**<br>**Given** the payment has just completed<br>**When** the callback is processed<br>**Then** the customer receives an SMS and a push notification.<br><br>**Scenario 3: Unknown reference**<br>**Given** a callback arrives with a reference that matches no payment<br>**When** the system looks it up<br>**Then** no payment changes and the callback is logged for support. |

### US-33  - Ignore Duplicate Callbacks

| **Actor** | System (TopUpNet callback) |
|---|---|
| **User Story** | As the system, I want to ignore a repeated callback for the same payment, so that a customer is never charged twice or credited twice. |
| **Functional Requirement** | **FR-14:** The system accepts asynchronous callbacks from TopUpNet and ignores duplicates |
| **Acceptance Criteria** | **Scenario 1: Duplicate success (hard case 6)**<br>**Given** a payment is already `Completed` after a "success" callback<br>**When** TopUpNet sends the same "success" callback again<br>**Then** the payment completes once, no second ledger entry is created, the duplicate is logged, and the callback is acknowledged without error.<br><br>**Scenario 2: Simultaneous duplicates**<br>**Given** two identical callbacks arrive at the same moment<br>**When** the system processes them<br>**Then** only one is applied and the other is ignored. |

### US-34  - Process a Failed Callback and Refund

| **Actor** | System (TopUpNet callback) |
|---|---|
| **User Story** | As a customer, I want my money back when TopUpNet reports that the top-up failed, so that I don't pay for something I did not receive. |
| **Functional Requirement** | **FR-14:** The system accepts asynchronous callbacks from TopUpNet and ignores duplicates |
| **Acceptance Criteria** | **Scenario 1: Failed callback**<br>**Given** a payment is in `SentToBiller` or `Unknown` and TopUpNet calls back with "failed"<br>**When** the system processes the callback<br>**Then** the payment becomes `Failed`, the held amount is released to my wallet, the payment becomes `Refunded`, and a ledger entry records the release.<br><br>**Scenario 2: Notification**<br>**Given** the payment has failed<br>**When** the refund is done<br>**Then** I receive an SMS with a clear reason.<br><br>**Scenario 3: Duplicate failure**<br>**Given** the payment is already `Refunded`<br>**When** the same "failed" callback arrives again<br>**Then** it is ignored and logged, and my balance is not credited twice. |

### US-35  - Reject Conflicting or Invalid Callbacks

| **Actor** | System (TopUpNet callback) |
|---|---|
| **User Story** | As a support employee, I want conflicting or malformed callbacks to be rejected and logged, so that final payment states are never changed illegally. |
| **Functional Requirement** | **FR-14:** The system accepts asynchronous callbacks from TopUpNet and ignores duplicates |
| **Acceptance Criteria** | **Scenario 1: Conflicting callback**<br>**Given** a payment is already `Completed` (a final state)<br>**When** a "failed" callback arrives for it<br>**Then** the state does not change, no money moves, and the conflict is logged for support to review.<br><br>**Scenario 2: Malformed callback**<br>**Given** a callback with a missing reference or an unknown status value<br>**When** the system receives it<br>**Then** it is rejected with a clear error, the payment stays unchanged, and the callback is logged. |

### US-36  - Mark a Timed-out Payment as Unknown

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want my payment to be treated as "being processed" when the biller does not answer in time, so that I am not charged for a payment that may have failed and my money stays safe. |
| **Functional Requirement** | **FR-13:** A payment that times out becomes Unknown and is re-queried by the retry rules |
| **Acceptance Criteria** | **Scenario 1: Timeout (hard case 2)**<br>**Given** a payment is in `SentToBiller` for a live biller<br>**When** ElectroCo takes 12 seconds to answer, which is longer than the 10-second timeout<br>**Then** the payment becomes `Unknown`, I am told it is being processed, and my money stays held.<br><br>**Scenario 2: No automatic refund**<br>**Given** a payment is `Unknown`<br>**When** the system has not yet confirmed that the biller did not receive it<br>**Then** the hold is not released and no refund is made.<br><br>**Scenario 3: Isolation**<br>**Given** one biller is timing out<br>**When** I pay a different biller<br>**Then** that payment is processed normally. |

### US-37  - Re-query Unknown Payments on a Schedule

| **Actor** | System (retry scheduler) |
|---|---|
| **User Story** | As the system, I want to re-query unknown payments after 1, 5 and 15 minutes, so that most uncertain payments are resolved automatically without manual work. |
| **Functional Requirement** | **FR-13:** A payment that times out becomes Unknown and is re-queried by the retry rules |
| **Acceptance Criteria** | **Scenario 1: Retry schedule**<br>**Given** a payment became `Unknown`<br>**When** 1 minute passes, then 5 minutes, then 15 minutes<br>**Then** the system re-queries the biller at each of those times, up to 3 times in total, and logs each attempt with its time and result.<br><br>**Scenario 2: Configuration**<br>**Given** the retry count and delays are set in configuration<br>**When** an admin changes them<br>**Then** later payments use the new values with no code change.<br><br>**Scenario 3: Stop at the limit**<br>**Given** 3 retries have been made<br>**When** the next retry time arrives<br>**Then** no further re-query is made. |

### US-38  - Resolve an Unknown Payment After a Retry

| **Actor** | System (retry scheduler) |
|---|---|
| **User Story** | As a customer, I want an unknown payment to be completed or refunded as soon as the biller gives a clear answer, so that I get the right final result without contacting support. |
| **Functional Requirement** | **FR-13:** A payment that times out becomes Unknown and is re-queried by the retry rules |
| **Acceptance Criteria** | **Scenario 1: Biller confirms**<br>**Given** a payment is `Unknown`<br>**When** a retry shows the biller received and confirmed it<br>**Then** the payment becomes `Completed`, the hold becomes a final charge, and I receive an SMS and a push notification.<br><br>**Scenario 2: Biller refuses**<br>**Given** a payment is `Unknown`<br>**When** a retry shows the biller refused it<br>**Then** the payment becomes `Failed`, the hold is released, the payment becomes `Refunded`, and I receive an SMS with a reason.<br><br>**Scenario 3: Still no answer**<br>**Given** a retry gets no answer<br>**When** retries remain<br>**Then** the payment stays `Unknown` and the next retry is scheduled. |

### US-39  - Wait for Reconciliation When Retries Are Exhausted

| **Actor** | Support employee |
|---|---|
| **User Story** | As a support employee, I want payments that are still unknown after all retries to wait for reconciliation instead of being refunded automatically, so that PayLink never refunds money the biller actually received. |
| **Functional Requirement** | **FR-13:** A payment that times out becomes Unknown and is re-queried by the retry rules |
| **Acceptance Criteria** | **Scenario 1: Retries exhausted**<br>**Given** a payment is still `Unknown` after 3 retries<br>**When** the last retry gets no answer<br>**Then** the payment stays `Unknown`, the money stays held, and it is marked as waiting for reconciliation.<br><br>**Scenario 2: Settlement confirms**<br>**Given** the settlement file lists the payment<br>**When** reconciliation runs<br>**Then** the payment becomes `Completed`.<br><br>**Scenario 3: Settlement finds nothing**<br>**Given** the settlement file does not list the payment<br>**When** reconciliation runs<br>**Then** the payment becomes `Failed`, the hold is released, and the payment becomes `Refunded`.<br><br>**Scenario 4: History**<br>**Given** I search for the payment by reference<br>**When** I open it<br>**Then** I see every timeout, retry and state change in its history. |

### US-40  - Add a New Biller with Only an Adapter and Configuration

| **Actor** | Developer |
|---|---|
| **User Story** | As a developer, I want to add a new biller by writing one adapter and adding configuration, so that existing modules stay unchanged and the risk of breaking working features is low. |
| **Functional Requirement** | **FR-15:** The system supports at least 3 billers with different formats (ElectroCo, AquaCo, TopUpNet); NetCo batch is optional<br>(related: **FR-6**, hard case 8) |
| **Acceptance Criteria** | **Scenario 1: Only integration and configuration change**<br>**Given** a new biller needs to be supported<br>**When** I add a new adapter in the Biller Integration module and a new configuration entry<br>**Then** the biller appears in the catalog and can be inquired about and paid, and the diff shows no changes to Accounts and Wallet, Payment Processing, Fees and Commissions or Notifications.<br><br>**Scenario 2: Existing tests**<br>**Given** the new biller is added<br>**When** the full test suite runs<br>**Then** all existing tests pass without modification.<br><br>**Scenario 3: Tests for the new adapter**<br>**Given** the new adapter is complete<br>**When** its own tests run<br>**Then** they cover inquiry, success, refusal and timeout. |

### US-41  - Resolve the Right Adapter from Configuration

| **Actor** | Developer |
|---|---|
| **User Story** | As a developer, I want the system to pick the correct adapter by biller code, so that Payment Processing never needs to know which biller or protocol it is talking to. |
| **Functional Requirement** | **FR-15:** The system supports at least 3 billers with different formats (ElectroCo, AquaCo, TopUpNet); NetCo batch is optional<br>(related: **FR-6**, hard case 8) |
| **Acceptance Criteria** | **Scenario 1: Adapter found**<br>**Given** a biller code is registered in configuration with its adapter<br>**When** Payment Processing asks for that biller's integration<br>**Then** it receives an object that follows the common biller interface (inquiry, payment, status) and nothing about the protocol is exposed.<br><br>**Scenario 2: Adapter missing**<br>**Given** a biller is active in the catalog but has no registered adapter<br>**When** a payment is requested<br>**Then** it is rejected with a clear error, no money is held, and the problem is logged. |

### US-42  - Absorb a Biller API Change in One Module

| **Actor** | Developer |
|---|---|
| **User Story** | As a developer, I want a change to a biller's API (such as ElectroCo v2 with new field names, amounts in piasters and signed requests) to affect only that biller's integration, so that the rest of the system keeps working as before. |
| **Functional Requirement** | **FR-15:** The system supports at least 3 billers with different formats (ElectroCo, AquaCo, TopUpNet); NetCo batch is optional<br>(related: section 2.4 change request, Modifiability target) |
| **Acceptance Criteria** | **Scenario 1: Change limited to the adapter**<br>**Given** ElectroCo announces API v2<br>**When** I update only the ElectroCo adapter and its configuration<br>**Then** the list of changed files contains only ElectroCo integration files and configuration.<br><br>**Scenario 2: Same internal behavior**<br>**Given** ElectroCo now uses piasters and signed requests<br>**When** the adapter converts amounts and signs requests<br>**Then** the rest of the system still sees exact decimal EGP amounts, and the customer's total is unchanged (for example 350.00 + 2.50 = 352.50 EGP).<br><br>**Scenario 3: Other billers unaffected**<br>**Given** the v2 change is deployed<br>**When** I run the tests for AquaCo and TopUpNet<br>**Then** they pass without any change. |

## Fees and Commissions

### US-43 - Agent Payment on Behalf of Customer and Commission Credit

| **Actor** | Agent |
|---|---|
| **User Story** | As an agent, I want to pay a bill on behalf of a customer using a PayLink terminal and earn a commission, so that I am compensated for facilitating customer bill payments. |
| **Priority / Requirement** | Should (Section 2.2, Section 2.6, FR-17) |
| **Acceptance Criteria** | **Given** an agent submits a bill payment on behalf of a customer and the biller confirms the payment as `Completed`,<br>**When** the hold is converted into a final charge,<br>**Then** PayLink calculates the agent commission as `40%` of the service fee (using exact decimal arithmetic) and credits it to the agent's wallet via a ledger entry. |

### US-44  - View Daily Totals

| **Actor** | Admin |
|---|---|
| **User Story** | As an admin, I want to view daily totals for payments, fees earned, commissions paid, and failures per biller, so that I can see the system's daily activity at a glance. |
| **Functional Requirement** | **FR-28:** An admin can view daily totals: payments, fees earned, commissions paid, failures per biller |
| **Acceptance Criteria** | **Scenario 1: Payments total**<br>**Given** an admin views the daily totals for a day<br>**When** the totals are displayed<br>**Then** the number of payments for that day is shown.<br><br>**Scenario 2: Fees earned total**<br>**Given** an admin views the daily totals for a day<br>**When** the totals are displayed<br>**Then** the total fees earned for that day is shown.<br><br>**Scenario 3: Commissions paid total**<br>**Given** an admin views the daily totals for a day<br>**When** the totals are displayed<br>**Then** the total commissions paid for that day is shown.<br><br>**Scenario 4: Failures per biller**<br>**Given** an admin views the daily totals for a day<br>**When** the totals are displayed<br>**Then** the number of failures for each biller is shown. |

## Notifications

### US-45  - Receive SMS and Push Notifications on Completion

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to receive an SMS and a push message on completion of my payment, so that I know my payment has completed. |
| **Functional Requirement** | **FR-22:** A customer receives an SMS and a push message on completion and on failure |
| **Acceptance Criteria** | **Scenario 1: Completion SMS**<br>**Given** a customer's payment attempt has completed<br>**When** the completion occurs<br>**Then** the system sends an SMS to the customer.<br><br>**Scenario 2: Completion push message**<br>**Given** a customer's payment attempt has completed<br>**When** the completion occurs<br>**Then** the system sends a push message to the customer.<br><br>**Scenario 3: Same completion event**<br>**Given** the completion event<br>**When** both notifications are sent<br>**Then** the SMS and the push message relate to the same payment. |

### US-46  - Receive SMS and Push Notifications on Failure

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want to receive an SMS and a push message on failure of my payment, so that I know my payment has failed. |
| **Functional Requirement** | **FR-22:** A customer receives an SMS and a push message on completion and on failure |
| **Acceptance Criteria** | **Scenario 1: Failure SMS**<br>**Given** a customer's payment attempt has failed<br>**When** the failure occurs<br>**Then** the system sends an SMS to the customer.<br><br>**Scenario 2: Failure push message**<br>**Given** a customer's payment attempt has failed<br>**When** the failure occurs<br>**Then** the system sends a push message to the customer.<br><br>**Scenario 3: Same failure event**<br>**Given** the failure event<br>**When** both notifications are sent<br>**Then** the SMS and the push message relate to the same payment. |

### US-47  - Retry Failed Notifications

| **Actor** | Customer |
|---|---|
| **User Story** | As a customer, I want a failed notification to be retried 3 times and then marked undelivered, so that I still receive the message if the delivery failure is temporary. |
| **Functional Requirement** | **FR-23:** Failed notifications are retried 3 times then marked undelivered |
| **Acceptance Criteria** | **Scenario 1: Failed notification is retried**<br>**Given** an SMS, email, or push notification has failed on its initial delivery attempt<br>**When** the failure occurs<br>**Then** the system retries delivery 3 times.<br><br>**Scenario 2: Retry succeeds**<br>**Given** a failed notification whose first, second, or third retry succeeds<br>**When** that retry succeeds<br>**Then** the notification is delivered and is not marked undelivered.<br><br>**Scenario 3: All retries fail**<br>**Given** a failed notification whose 3 retries have all failed<br>**When** the last retry fails<br>**Then** the system marks the notification as undelivered.<br><br>**Scenario 4: Initial delivery succeeds**<br>**Given** a notification that is delivered on the initial attempt<br>**When** delivery succeeds<br>**Then** the system performs no retries and does not mark it undelivered. |

## Fraud Checks

### US-48 - Enforce Single-Payment and Daily Cumulative Limits

| **Actor** | Compliance and risk manager |
|---|---|
| **User Story** | As a compliance and risk manager, I want single-payment and daily cumulative limits enforced on the total payment amount across all active/completed payment states, so that PayLink complies with account tier restrictions. |
| **Priority / Requirement** | Must (Section 2.6, FR-1, FR-2, FR-18) |
| **Acceptance Criteria** | **Scenario 1:**<br>**Given** a customer initiates a payment where the total amount (`bill amount + service fee`) is less than `5 EGP` or greater than `10,000 EGP`,<br>**When** the fraud and limit checks run,<br>**Then** the payment is `Rejected` with a clear reason indicating the single-payment limit (`5 EGP` minimum / `10,000 EGP` maximum) was violated.<br><br>**Scenario 2:**<br>**Given** a customer with a `basic` verification level initiates a payment,<br>**When** the total amount of the new payment plus all of the customer's payments from the current day (across `Initiated`, `FundsHeld`, `SentToBiller`, `Unknown`, and `Completed` states) exceeds `5,000 EGP`,<br>**Then** the payment is `Rejected` with a clear reason indicating the daily limit has been exceeded.<br><br>**Scenario 3:**<br>**Given** a customer with a `verified` verification level initiates a payment,<br>**When** the total amount of the new payment plus all of the customer's payments from the current day (across all non-rejected/non-refunded states) exceeds `30,000 EGP`,<br>**Then** the payment is `Rejected` with a clear reason indicating the daily limit has been exceeded. |

### US-49 - Automated Velocity Check and Temporary Account Block

| **Actor** | Fraud prevention system |
|---|---|
| **User Story** | As a fraud prevention system, I want to automatically block an account for 10 minutes if more than 5 payments are attempted within 60 seconds, so that rapid automated abuse or compromised accounts are stopped immediately. |
| **Priority / Requirement** | Should (Section 2.6, FR-19) |
| **Acceptance Criteria** | **Scenario 1:**<br>**Given** a customer account has already made `5 payments` within the last `60 seconds`,<br>**When** a `6th payment` is initiated from that account within the same 60-second window,<br>**Then** the payment is `Rejected` and the account is automatically blocked for `10 minutes`.<br><br>**Scenario 2:**<br>**Given** an account is temporarily blocked due to the velocity rule,<br>**When** the customer attempts another payment before the 10-minute duration expires,<br>**Then** the fraud check fails and the payment is `Rejected`.<br><br>**Scenario 3:**<br>**Given** the 10-minute velocity block duration has elapsed,<br>**When** the customer initiates a new valid payment (and no support block is active),<br>**Then** the velocity check passes. |

### US-50 - Manual Account Blocking and Unblocking by Support

| **Actor** | Support employee |
|---|---|
| **User Story** | As a support employee, I want to manually block and unblock customer accounts with a mandatory reason, so that suspicious or compromised accounts can be frozen indefinitely until investigated and cleared. |
| **Priority / Requirement** | Should (FR-21, FR-25) |
| **Acceptance Criteria** | **Scenario 1:**<br>**Given** a support employee selects a customer account and provides a mandatory reason for blocking,<br>**When** the support employee submits the block action,<br>**Then** the account is marked as blocked indefinitely, all subsequent payment attempts from that account are `Rejected` by the fraud check chain, and the action (including who performed it, timestamp, and reason) is recorded in the audit log.<br><br>**Scenario 2:**<br>**Given** a support employee attempts to block or unblock an account without providing a reason,<br>**When** the request is submitted,<br>**Then** the system rejects the action and requires a reason to be entered.<br><br>**Scenario 3:**<br>**Given** an account is indefinitely blocked by support,<br>**When** a support employee submits an unblock action with a mandatory reason,<br>**Then** the block is lifted, the customer can resume making payments, and the unblock action and reason are recorded in the audit log. |

## Reconciliation

### US-51  - Produce Daily Reconciliation Report

| **Actor** | Support employee |
|---|---|
| **User Story** | As a support employee, I want the system to produce a daily reconciliation report from a settlement file, so that I can review differences between the biller's records and PayLink's records. |
| **Functional Requirement** | **FR-26:** The system produces a daily reconciliation report from a settlement file |
| **Acceptance Criteria** | **Scenario 1: Daily report is produced**<br>**Given** a biller's settlement file for a day is available<br>**When** the daily reconciliation runs<br>**Then** the system produces a reconciliation report for that day.<br><br>**Scenario 2: Difference is flagged**<br>**Given** the settlement file lists a payment that PayLink records as Failed<br>**When** the report is produced<br>**Then** that payment is flagged as a difference in the report.<br><br>**Scenario 3: Matching payment is not flagged**<br>**Given** the settlement file and PayLink records agree on a payment<br>**When** the report is produced<br>**Then** that payment is not flagged as a difference.<br><br>**Scenario 4: No differences**<br>**Given** no differences are found<br>**When** the report is produced<br>**Then** the report states that there are no differences. |



## 4. Non-Functional Requirements
| ID | Quality | Requirement | Measurable Target |
|---|---|---|---|
| NFR-01 | Correctness | The system must prevent double charges and negative wallet balances, even during concurrent payments. | Zero double charges and zero negative balances in concurrency and duplicate tests. |
| NFR-02 | Performance | The system must support processing payments at the required rate. | 100 payments per second sustained for 1 minute against mock billers. |
| NFR-03 | Resilience | An outage of one biller must not stop payments to other billers. | Payments to other billers continue during an individual biller outage. |
| NFR-04 | Modifiability | Adding a new biller must not require changes to existing modules. | Only the Biller Integration module and configuration are modified. |
| NFR-05 | Auditability | Every money movement must have an audit record containing who, when, and why. | 100% of money movements have an audit record. |
| NFR-06 | Testability | The system's domain logic must achieve the required test coverage. | At least 70% line coverage, measured in CI. |
| NFR-07 | Timeout Handling | The system must handle biller responses that exceed the allowed timeout without waiting indefinitely. | Live biller requests time out after 10 seconds and the payment becomes Unknown. |
| NFR-08 | Retry Management | The system must handle payments with an Unknown status using the specified retry schedule. | Up to 3 retries, after 1, 5, and 15 minutes. |
| NFR-09 | Notification Reliability | Failed SMS and email notifications must be retried according to the project rules. | 3 retries before the notification is marked undelivered. |
| NFR-10 | Financial Precision | The system must maintain accurate monetary calculations without floating-point errors. | All monetary values use exact decimal types, never floating-point types. |


## 5. Technology Stack
- Backend: .NET
- Database: SQL Server
- Architecture: [Chosen architecture]
- Containerization: Docker
- CI: GitHub Actions
