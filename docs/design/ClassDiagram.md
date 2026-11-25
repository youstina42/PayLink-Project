```mermaid
classDiagram
direction TB

class Money {
  <<valueobject>>
  +decimal amount
  +String currency
  +add(Money other) Money
  +subtract(Money other) Money
  +isNegative() bool
  +multiply(decimal factor) Money
}

class VerificationLevel {
  <<enumeration>>
  Basic
  Verified
}

class Role {
  <<enumeration>>
  Customer
  Agent
  SupportEmployee
  Admin
}

class User {
  <<abstract>>
  +UUID id
  +String name
  +Role role
  +hasPermission(String action) bool
}

class Customer {
  +VerificationLevel level
  +register(RegistrationDetails details) Customer
  +upgradeToVerified() void
  +requestRefund(Payment payment, String reason) RefundRequest
}

class Agent {
  +String shopName
  +payOnBehalf(Customer customer, BillInquiry inquiry) Payment
}

class SupportEmployee {
  +searchPayment(String reference) Payment
  +blockAccount(Account account, String reason) void
  +unblockAccount(Account account, String reason) void
  +approveRefund(RefundRequest request) void
}

class Admin {
  +addBiller(Biller biller) void
  +editBiller(Biller biller) void
  +setBillerStatus(Biller biller, bool enabled) void
  +editFeeRule(FeeRule rule) void
  +editLimitRule(LimitRule rule) void
  +viewDailyTotals(Date day) DailyTotalsView
}

User <|-- Customer
User <|-- Agent
User <|-- SupportEmployee
User <|-- Admin

class Account {
  +String status
  +isBlocked(DateTime now) bool
  +block(String reason, String source, DateTime expiresAt) AccountBlock
  +unblock(String reason) void
}

class AccountBlock {
  +String reason
  +String source
  +DateTime startsAt
  +DateTime expiresAt
  +isActive(DateTime now) bool
}

class Wallet {
  +String ownerType
  +long version
  +availableBalance() Money
  +heldBalance() Money
  +credit(Money amount, String reason) LedgerEntry
  +hold(Money amount, Payment payment) FundsHold
  +release(FundsHold hold) LedgerEntry
  +capture(FundsHold hold) LedgerEntry
}

class LedgerEntry {
  +String type
  +Money amount
  +DateTime createdAt
  +String reason
}

class FundsHold {
  +Money amount
  +String status
  +release() void
  +capture() void
}

class TopUp {
  +String method
  +Money amount
  +execute() LedgerEntry
}

Customer "1" o-- "1" Wallet : owns
Agent "1" o-- "1" Wallet : owns
Customer "1" *-- "1" Account : has
Account "1" *-- "0..*" AccountBlock : blocks
Wallet "1" *-- "0..*" LedgerEntry : records
Wallet "1" o-- "0..*" FundsHold : holds
TopUp "0..*" --> "1" Wallet : funds
TopUp "1" ..> "1" LedgerEntry : creates

class PaymentState {
  <<enumeration>>
  Initiated
  FundsHeld
  SentToBiller
  Completed
  Rejected
  Failed
  Refunded
  Unknown
}

class Payment {
  +String reference
  +Money amount
  +Money fee
  +Money total
  +Money commissionAmount
  +PaymentState state
  +String rejectionReason
  +bool awaitingReconciliation
  +Money minAmountSnapshot
  +Money maxAmountSnapshot
  +confirm(IdempotencyKey key) Payment
  +transitionTo(PaymentState next) void
  +canTransitionTo(PaymentState next) bool
  +markUnknown() void
  +complete() void
  +fail(String reason) void
  +refund() void
  +calculateCommission() Money
}

class IdempotencyKey {
  +String key
  +DateTime createdAt
  +findExistingPayment() Payment
}

class BillInquiry {
  +Map fieldValues
  +Money amountDue
  +Money fee
  +Money total
  +validateFields() bool
  +run() void
}

class PaymentHistoryEvent {
  +PaymentState fromState
  +PaymentState toState
  +DateTime at
  +String billerResponse
  +String errorCode
}

class RetryPolicy {
  <<valueobject>>
  +int maxRetries
  +List delays
  +nextDelay(int attemptNo) Duration
}

class RetryAttempt {
  +int attemptNo
  +DateTime at
  +String result
  +execute() void
}

class RefundRequest {
  +String status
  +String reason
  +DateTime decidedAt
  +approve(SupportEmployee approver) void
  +isEligible() bool
}

Customer "1" --> "0..*" Payment : makes
Agent "0..1" --> "0..*" Payment : pays on behalf
Payment "1" --> "1" PaymentState : has
Payment "1" *-- "0..*" PaymentHistoryEvent : history
Payment "1" *-- "0..*" RetryAttempt : retries
Payment "0..*" ..> "1" RetryPolicy : uses
Payment "1" --> "0..1" FundsHold : reserves
LedgerEntry "0..*" --> "0..1" Payment : relates to
IdempotencyKey "0..1" --> "1" Payment : identifies
Payment "0..*" --> "0..1" BillInquiry : based on
RefundRequest "0..*" --> "1" Payment : refunds
RefundRequest "0..*" --> "0..1" SupportEmployee : approved by

class Biller {
  +String code
  +String name
  +String serviceType
  +String protocol
  +String status
  +String adapterKey
  +enable() void
  +disable() void
  +resolveAdapter() BillerAdapter
}

class BillerService {
  +String name
  +Money minAmount
  +Money maxAmount
  +String status
  +isAvailable() bool
  +validateAmount(Money amount) bool
  +validateFields(Map values) bool
}

class RequiredField {
  +String label
  +String type
  +String validationRule
  +validate(String value) bool
}

class BillerAdapter {
  <<interface>>
  +inquiry(BillInquiry inquiry) BillInquiry
  +pay(Payment payment) BillerResult
  +status(Payment payment) BillerResult
}

class ElectroCoAdapter
class AquaCoAdapter
class TopUpNetAdapter
class NetCoBatchAdapter {
  +uploadBatch(BatchFile batch) void
  +readResults(BatchFile batch) void
}

class Callback {
  +String reference
  +String status
  +DateTime receivedAt
  +String outcome
  +validate() bool
  +apply() void
  +isDuplicate() bool
}

class BatchFile {
  +String fileName
  +DateTime createdAt
  +String status
  +int totalPayments
  +String resultFile
  +addPayment(Payment payment) void
  +generateCsv() String
  +applyResults() void
}

Biller "1" *-- "1..*" BillerService : offers
BillerService "1" *-- "0..*" RequiredField : requires
Biller "1" ..> "1" BillerAdapter : resolved by adapterKey
BillerAdapter <|.. ElectroCoAdapter
BillerAdapter <|.. AquaCoAdapter
BillerAdapter <|.. TopUpNetAdapter
BillerAdapter <|.. NetCoBatchAdapter
Payment "0..*" --> "1" BillerService : pays
BillInquiry "0..*" --> "1" BillerService : inquires
Callback "0..*" --> "0..1" Payment : concerns
Payment "0..*" --> "0..1" BatchFile : included in

class FeeRule {
  +String type
  +decimal value
  +List tiers
  +calculate(Money amount) Money
}

class Promotion {
  +Date startDate
  +Date endDate
  +isActive(Date day) bool
}

class LimitRule {
  +Money minPayment
  +Money maxPayment
  +Money dailyLimit
  +VerificationLevel level
  +check(Money amount, Money todayTotal) bool
}

class FraudCheck {
  <<interface>>
  +evaluate(Payment payment) FraudResult
}

class LimitCheck {
  +evaluate(Payment payment) FraudResult
}

class VelocityCheck {
  +evaluate(Payment payment) FraudResult
  +countRecentPayments(Account account) int
}

class BlockedAccountCheck {
  +evaluate(Payment payment) FraudResult
}

FeeRule "0..*" --> "1" BillerService : applies to
Promotion "0..*" --> "1" Biller : discounts
LimitRule "0..*" --> "1" VerificationLevel : for level
FraudCheck <|.. LimitCheck
FraudCheck <|.. VelocityCheck
FraudCheck <|.. BlockedAccountCheck
LimitCheck "1" ..> "1..*" LimitRule : reads
VelocityCheck "1" ..> "0..*" AccountBlock : creates
BlockedAccountCheck "1" ..> "0..*" AccountBlock : reads
FraudCheck "1" ..> "0..*" Payment : evaluates

class NotificationChannel {
  <<enumeration>>
  SMS
  Email
  Push
}

class Notification {
  +NotificationChannel channel
  +String message
  +int retryCount
  +String status
  +send() bool
  +retry() void
  +markUndelivered() void
}

class AuditLogEntry {
  +String who
  +DateTime at
  +String why
  +String oldValue
  +String newValue
  +record(User actor, String action, String why) void
}

Payment "1" *-- "0..*" Notification : notifies
Notification "0..*" --> "1" Customer : recipient
Notification "0..*" --> "1" NotificationChannel : sent via
AuditLogEntry "0..*" --> "1" User : performed by

class SettlementFile {
  +Date date
  +List rows
  +parse() void
  +findRow(String reference) SettlementRow
}

class ReconciliationReport {
  +Date date
  +bool noDifferences
  +generate(SettlementFile file) void
}

class ReconciliationDifference {
  +String settlementStatus
  +String paylinkStatus
  +resolve() void
}

SettlementFile "0..*" --> "1" Biller : from
ReconciliationReport "0..*" --> "1" SettlementFile : built from
ReconciliationReport "1" *-- "0..*" ReconciliationDifference : flags
ReconciliationDifference "0..*" --> "0..1" Payment : about
```
