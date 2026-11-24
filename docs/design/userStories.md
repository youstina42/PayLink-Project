# User Stories: Mermaid Diagrams

## US01 Customer Registration

```mermaid
flowchart TB
    ACT{{New Customer}}:::actor
    US(["US01 Customer Registration<br/>As a new customer, I want to register<br/>so that I can use PayLink to pay my bills."]):::story
    FR["FR-1<br/>A customer can register and<br/>has a basic verification level."]:::fr

    ACT --> US
    US -. satisfies .-> FR

    US --> G1["Given a visitor who is<br/>not yet registered"]:::given
    G1 --> W1["when they submit valid<br/>registration details"]:::when
    W1 --> T1["then a customer account is created<br/>with the basic verification level"]:::then

    US --> G2["Given a visitor who submits<br/>invalid details"]:::given
    G2 --> T2["it is rejected<br/>with a clear reason"]:::then

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef story fill:#fff4d6,stroke:#d68910,color:#000
    classDef fr fill:#f3e8fd,stroke:#8e44ad,color:#000
    classDef given fill:#e8f5e9,stroke:#2e7d32,color:#000
    classDef when fill:#fff9c4,stroke:#b7950b,color:#000
    classDef then fill:#fde8e8,stroke:#c0392b,color:#000
```

## US02 Customer Verification

```mermaid
flowchart TB
    ACT{{Basic customer}}:::actor
    US(["US02 Customer Verification<br/>As a basic customer, I want to be upgraded to verified<br/>so that my daily payment limit is higher."]):::story
    FR["FR-2<br/>A customer can be upgraded to<br/>verified, which raises limits."]:::fr

    ACT --> US
    US -. satisfies .-> FR

    US --> G1["Given a basic customer with a<br/>daily limit of 5,000 EGP"]:::given
    G1 --> W1["when they are upgraded<br/>to verified"]:::when
    W1 --> T1["then their daily limit<br/>becomes 30,000 EGP"]:::then

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef story fill:#fff4d6,stroke:#d68910,color:#000
    classDef fr fill:#f3e8fd,stroke:#8e44ad,color:#000
    classDef given fill:#e8f5e9,stroke:#2e7d32,color:#000
    classDef when fill:#fff9c4,stroke:#b7950b,color:#000
    classDef then fill:#fde8e8,stroke:#c0392b,color:#000
```

## US03 View Wallet Balance

```mermaid
flowchart TB
    ACT{{Customer}}:::actor
    US(["US03 View Wallet Balance<br/>As a customer, I want to see my available and held balance<br/>so that I know how much I can spend."]):::story
    FR["FR-3<br/>A customer can view wallet balance<br/>(available and held) and transaction history."]:::fr

    ACT --> US
    US -. satisfies .-> FR

    US --> G1["Given a customer with<br/>ledger entries"]:::given
    G1 --> W1["when they open<br/>their wallet"]:::when
    W1 --> T1["then the available and<br/>held balances are shown"]:::then

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef story fill:#fff4d6,stroke:#d68910,color:#000
    classDef fr fill:#f3e8fd,stroke:#8e44ad,color:#000
    classDef given fill:#e8f5e9,stroke:#2e7d32,color:#000
    classDef when fill:#fff9c4,stroke:#b7950b,color:#000
    classDef then fill:#fde8e8,stroke:#c0392b,color:#000
```

## US04 View Transaction History

```mermaid
flowchart TB
    ACT{{Customer}}:::actor
    US(["US04 View Transaction History<br/>As a customer, I want to see my transaction history<br/>so that I can check my money movements."]):::story
    FR["FR-3<br/>A customer can view wallet balance<br/>(available and held) and transaction history."]:::fr

    ACT --> US
    US -. satisfies .-> FR

    US --> G1["Given a customer"]:::given
    G1 --> W1["when they request their<br/>transaction history"]:::when
    W1 --> T1["then their transactions<br/>are listed"]:::then

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef story fill:#fff4d6,stroke:#d68910,color:#000
    classDef fr fill:#f3e8fd,stroke:#8e44ad,color:#000
    classDef given fill:#e8f5e9,stroke:#2e7d32,color:#000
    classDef when fill:#fff9c4,stroke:#b7950b,color:#000
    classDef then fill:#fde8e8,stroke:#c0392b,color:#000
```

## US05 Wallet Top-Up

```mermaid
flowchart TB
    ACT{{Customer}}:::actor
    US(["US05 Wallet Top-Up<br/>As a customer, I want to top up my wallet by simulated card or agent cash<br/>so that I have money to pay my bills."]):::story
    FR["FR-4<br/>A customer can top up the wallet<br/>(simulated card or agent cash)."]:::fr

    ACT --> US
    US -. satisfies .-> FR

    US --> G1["Given a customer and a successful<br/>simulated card payment"]:::given
    G1 --> W1["when they top up<br/>500.00 EGP"]:::when
    W1 --> T1["then their available balance<br/>increases by 500.00 EGP"]:::then

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef story fill:#fff4d6,stroke:#d68910,color:#000
    classDef fr fill:#f3e8fd,stroke:#8e44ad,color:#000
    classDef given fill:#e8f5e9,stroke:#2e7d32,color:#000
    classDef when fill:#fff9c4,stroke:#b7950b,color:#000
    classDef then fill:#fde8e8,stroke:#c0392b,color:#000
```

## US06 Ledger Entries

```mermaid
flowchart TB
    ACT{{Support Employee}}:::actor
    US(["US06 Ledger Entries<br/>As a support employee, I want every balance change recorded as a ledger entry<br/>so that I can trace exactly how a customer's balance was reached<br/>when they raise a complaint."]):::story
    FR["FR-5<br/>Every balance change creates a ledger entry;<br/>balances are computed from the ledger."]:::fr

    ACT --> US
    US -. satisfies .-> FR

    US --> G1["Given any balance change"]:::given
    G1 --> W1["when it happens"]:::when
    W1 --> T1["then a ledger entry<br/>is created"]:::then

    US --> G2["Given a wallet"]:::given
    G2 --> W2["when its balance<br/>is requested"]:::when
    W2 --> T2["then it equals the sum<br/>of its ledger entries"]:::then

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef story fill:#fff4d6,stroke:#d68910,color:#000
    classDef fr fill:#f3e8fd,stroke:#8e44ad,color:#000
    classDef given fill:#e8f5e9,stroke:#2e7d32,color:#000
    classDef when fill:#fff9c4,stroke:#b7950b,color:#000
    classDef then fill:#fde8e8,stroke:#c0392b,color:#000
```

## US07 Hold and Release of Funds

```mermaid
flowchart TB
    ACT{{Customer}}:::actor
    US(["US07 Hold and Release of Funds<br/>As a customer, I want my funds held before the biller is called<br/>and released if the payment fails<br/>so that I am not charged for a payment that did not happen."]):::story
    FR["FR-12<br/>Funds are held before the biller is called<br/>and released if the payment fails."]:::fr

    ACT --> US
    US -. satisfies .-> FR

    US --> G1["Given a customer with<br/>enough funds"]:::given
    G1 --> W1["when they pay a bill"]:::when
    W1 --> T1["then the total moves from their available balance<br/>to their held balance before the biller is called"]:::then

    US --> G2["Given a payment<br/>that fails"]:::given
    G2 --> W2["when the failure<br/>is recorded"]:::when
    W2 --> T2["then the held amount is released back to<br/>the customer's available balance"]:::then

    US --> G3["Given a payment<br/>in Unknown"]:::given
    G3 --> W3["when time passes"]:::when
    W3 --> T3["then the hold is not released until<br/>the payment becomes Failed (section 2.5)"]:::then

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef story fill:#fff4d6,stroke:#d68910,color:#000
    classDef fr fill:#f3e8fd,stroke:#8e44ad,color:#000
    classDef given fill:#e8f5e9,stroke:#2e7d32,color:#000
    classDef when fill:#fff9c4,stroke:#b7950b,color:#000
    classDef then fill:#fde8e8,stroke:#c0392b,color:#000
```

## US08 Request a Refund of a Completed Payment

```mermaid
flowchart TB
    ACT{{Customer}}:::actor
    US(["US08 Request a Refund of a Completed Payment<br/>As a customer, I want to request a refund of a completed payment<br/>so that I can recover money I paid by mistake."]):::story
    FR["FR-27<br/>A customer can request a refund of a<br/>completed payment; support approves it."]:::fr

    ACT --> US
    US -. satisfies .-> FR

    US --> G1["Given a completed<br/>payment"]:::given
    G1 --> W1["when the customer<br/>requests a refund"]:::when
    W1 --> T1["then the request is recorded as<br/>pending and waits for support"]:::then

    US --> G2["Given a payment that<br/>is not completed"]:::given
    G2 --> W2["when the customer<br/>requests a refund"]:::when
    W2 --> T2["then the request<br/>is not accepted"]:::then

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef story fill:#fff4d6,stroke:#d68910,color:#000
    classDef fr fill:#f3e8fd,stroke:#8e44ad,color:#000
    classDef given fill:#e8f5e9,stroke:#2e7d32,color:#000
    classDef when fill:#fff9c4,stroke:#b7950b,color:#000
    classDef then fill:#fde8e8,stroke:#c0392b,color:#000
```

## US09 Approve a Refund Request

```mermaid
flowchart TB
    ACT{{Support Employee}}:::actor
    US(["US09 Approve a Refund Request<br/>As a support employee, I want to approve a customer's refund request<br/>so that refunds are controlled and only given when justified."]):::story
    FR["FR-27<br/>A customer can request a refund of a<br/>completed payment; support approves it."]:::fr

    ACT --> US
    US -. satisfies .-> FR

    US --> G1["Given a pending<br/>refund request"]:::given
    G1 --> W1["when support<br/>approves it"]:::when
    W1 --> T1["then the amount is returned<br/>to the customer's wallet"]:::then

    US --> G2["Given a pending<br/>refund request"]:::given
    G2 --> W2["when support has<br/>not yet decided"]:::when
    W2 --> T2["then the wallet<br/>is unchanged"]:::then

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef story fill:#fff4d6,stroke:#d68910,color:#000
    classDef fr fill:#f3e8fd,stroke:#8e44ad,color:#000
    classDef given fill:#e8f5e9,stroke:#2e7d32,color:#000
    classDef when fill:#fff9c4,stroke:#b7950b,color:#000
    classDef then fill:#fde8e8,stroke:#c0392b,color:#000
```