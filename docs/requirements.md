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


## 4. Non-Functional Requirements


## 5. Priorities
- Must
- Should
- Could

## 6. Questions and Ambiguities

| Question / Ambiguity | Decision | Reason |
|---|---|---|
| | | |

## 7. Technology Stack
- Backend: .NET
- Database: SQL Server
- Architecture: [Chosen architecture]
- Containerization: Docker
- CI: GitHub Actions