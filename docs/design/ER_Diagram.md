
```mermaid

erDiagram

    USERS {
        uuid id PK
        string name
        string role "Customer, Agent, SupportEmployee, Admin, System"
        string password_hash
        datetime created_at
    }

    CUSTOMERS {
        uuid user_id PK, FK
        string verification_level "Basic, Verified"
        datetime registered_at
    }

    AGENTS {
        uuid user_id PK, FK
        string shop_name
    }

    ACCOUNTS {
        uuid id PK
        uuid customer_id FK, UK
        string status
    }

    ACCOUNT_BLOCKS {
        uuid id PK
        uuid account_id FK
        string reason
        string source "VelocityCheck or Support"
        datetime starts_at
        datetime expires_at
    }

    WALLETS {
        uuid id PK
        uuid owner_user_id FK, UK
        string owner_type "CUSTOMER, AGENT, PLATFORM"
        string currency
        binary row_version "SQL Server rowversion"
    }

    LEDGER_ENTRIES {
        uuid id PK
        uuid wallet_id FK
        uuid payment_id FK "nullable"
        uuid hold_id FK "nullable"
        string type "CREDIT, DEBIT, HOLD, RELEASE, CAPTURE, FEE, COMMISSION, REFUND"
        decimal amount
        string currency
        string reason
        datetime created_at
    }

    FUNDS_HOLDS {
        uuid id PK
        uuid wallet_id FK
        uuid payment_id FK, UK
        decimal amount
        string status "ACTIVE, RELEASED, CAPTURED"
        datetime created_at
    }

    TOP_UPS {
        uuid id PK
        uuid wallet_id FK
        uuid ledger_entry_id FK
        uuid agent_id FK "nullable"
        string method "CARD or AGENT_CASH"
        decimal amount
        datetime created_at
    }

    BILLERS {
        uuid id PK
        string code UK
        string name
        string service_type
        string protocol "REST, SOAP, ASYNC, BATCH"
        string status
        string adapter_key
    }

    BILLER_SERVICES {
        uuid id PK
        uuid biller_id FK
        string name
        decimal min_amount
        decimal max_amount
        string status
    }

    REQUIRED_FIELDS {
        uuid id PK
        uuid service_id FK
        string label
        string type
        string validation_rule
    }

    BILL_INQUIRIES {
        uuid id PK
        uuid service_id FK
        uuid customer_id FK
        json field_values
        decimal amount_due
        decimal fee
        decimal total
        datetime created_at
    }

    BATCH_FILES {
        uuid id PK
        uuid biller_id FK
        string file_name
        string status
        int total_payments
        string result_file
        datetime created_at
    }

    PAYMENTS {
        uuid id PK
        string reference UK
        uuid customer_id FK
        uuid agent_id FK "nullable"
        uuid service_id FK
        uuid inquiry_id FK "nullable"
        uuid batch_file_id FK "nullable"
        decimal amount
        decimal fee
        decimal total
        decimal commission_amount
        string state "Initiated, FundsHeld, SentToBiller, Completed, Rejected, Failed, Refunded, Unknown"
        string rejection_reason
        boolean awaiting_reconciliation
        decimal min_amount_snapshot
        decimal max_amount_snapshot
        datetime created_at
        datetime updated_at
    }

    IDEMPOTENCY_KEYS {
        string key PK
        uuid customer_id FK
        uuid payment_id FK, UK
        string request_hash
        datetime created_at
    }

    PAYMENT_HISTORY_EVENTS {
        uuid id PK
        uuid payment_id FK
        string from_state
        string to_state
        datetime at
        string biller_response
        string error_code
    }

    RETRY_ATTEMPTS {
        uuid id PK
        uuid payment_id FK
        int attempt_no
        datetime scheduled_at
        datetime executed_at
        string result
    }

    CALLBACKS {
        uuid id PK
        uuid payment_id FK "nullable"
        string provider_event_id UK "nullable if unavailable"
        string reference
        string status
        string outcome "APPLIED, DUPLICATE_IGNORED, INVALID"
        datetime received_at
    }

    REFUND_REQUESTS {
        uuid id PK
        uuid payment_id FK
        uuid requested_by FK
        uuid approved_by FK "nullable"
        string status
        string reason
        datetime decided_at
    }

    FEE_RULES {
        uuid id PK
        uuid service_id FK
        string type "FIXED, PERCENT, TIERED"
        decimal value
        decimal min_fee
        json tiers
    }

    PROMOTIONS {
        uuid id PK
        uuid biller_id FK
        date start_date
        date end_date
    }

    LIMIT_RULES {
        uuid id PK
        string verification_level UK
        decimal min_payment
        decimal max_payment
        decimal daily_limit
    }

    NOTIFICATIONS {
        uuid id PK
        uuid payment_id FK
        uuid customer_id FK
        string channel "SMS, Email, Push"
        string template_key
        string message
        int retry_count
        string status "PENDING, SENT, UNDELIVERED"
        datetime created_at
    }

    AUDIT_LOG_ENTRIES {
        uuid id PK
        uuid actor_user_id FK
        string actor_type "USER or SYSTEM"
        string action
        string entity_type
        uuid entity_id
        string why
        string old_value
        string new_value
        datetime at
    }

    SETTLEMENT_FILES {
        uuid id PK
        uuid biller_id FK
        date file_date
        datetime imported_at
    }

    SETTLEMENT_ROWS {
        uuid id PK
        uuid settlement_file_id FK
        string reference
        decimal amount
        string status
    }

    RECONCILIATION_REPORTS {
        uuid id PK
        uuid settlement_file_id FK
        date report_date
        boolean no_differences
        datetime generated_at
    }

    RECONCILIATION_DIFFERENCES {
        uuid id PK
        uuid report_id FK
        uuid payment_id FK "nullable"
        string reference
        string settlement_status
        string paylink_status
        boolean resolved
    }

    %% USER AND ACCOUNT RELATIONSHIPS

    USERS ||--o| CUSTOMERS : "is a"
    USERS ||--o| AGENTS : "is an"
    USERS ||--o{ AUDIT_LOG_ENTRIES : "performs"
    CUSTOMERS ||--|| ACCOUNTS : has
    ACCOUNTS ||--o{ ACCOUNT_BLOCKS : blocks
    USERS ||--o| WALLETS : owns

    %% WALLET AND FINANCIAL RELATIONSHIPS

    WALLETS ||--o{ LEDGER_ENTRIES : records
    WALLETS ||--o{ FUNDS_HOLDS : holds
    WALLETS ||--o{ TOP_UPS : funds
    TOP_UPS ||--|| LEDGER_ENTRIES : creates
    AGENTS |o--o{ TOP_UPS : "cash top-up by"

    %% BILLER CATALOG

    BILLERS ||--|{ BILLER_SERVICES : offers
    BILLER_SERVICES ||--o{ REQUIRED_FIELDS : requires
    BILLER_SERVICES ||--o{ FEE_RULES : "priced by"
    BILLERS ||--o{ PROMOTIONS : discounts
    BILLERS ||--o{ BATCH_FILES : receives

    %% BILL INQUIRIES AND PAYMENTS

    CUSTOMERS ||--o{ PAYMENTS : makes
    AGENTS |o--o{ PAYMENTS : "pays on behalf"
    BILLER_SERVICES ||--o{ PAYMENTS : pays
    BILLER_SERVICES ||--o{ BILL_INQUIRIES : inquires
    CUSTOMERS ||--o{ BILL_INQUIRIES : runs
    BILL_INQUIRIES |o--o{ PAYMENTS : "based on"
    BATCH_FILES |o--o{ PAYMENTS : includes

    %% PAYMENT PROCESSING

    CUSTOMERS ||--o{ IDEMPOTENCY_KEYS : owns
    PAYMENTS ||--o| IDEMPOTENCY_KEYS : identified_by
    PAYMENTS ||--o{ PAYMENT_HISTORY_EVENTS : history
    PAYMENTS ||--o{ RETRY_ATTEMPTS : retries
    PAYMENTS |o--o{ CALLBACKS : concerns
    PAYMENTS |o--o| FUNDS_HOLDS : reserves
    PAYMENTS |o--o{ LEDGER_ENTRIES : relates_to
    FUNDS_HOLDS |o--o{ LEDGER_ENTRIES : "hold movements"

    %% REFUNDS

    PAYMENTS ||--o{ REFUND_REQUESTS : refunds
    CUSTOMERS ||--o{ REFUND_REQUESTS : requests
    USERS |o--o{ REFUND_REQUESTS : approves

    %% NOTIFICATIONS AND AUDITING

    PAYMENTS ||--o{ NOTIFICATIONS : notifies
    CUSTOMERS ||--o{ NOTIFICATIONS : receives

    %% RECONCILIATION

    BILLERS ||--o{ SETTLEMENT_FILES : sends
    SETTLEMENT_FILES ||--o{ SETTLEMENT_ROWS : contains
    SETTLEMENT_FILES ||--o{ RECONCILIATION_REPORTS : produces
    RECONCILIATION_REPORTS ||--o{ RECONCILIATION_DIFFERENCES : flags
    PAYMENTS |o--o{ RECONCILIATION_DIFFERENCES : concerns
