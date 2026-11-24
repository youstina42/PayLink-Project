# Use-Case Diagram: Wallet and Money Management

```mermaid
flowchart LR
    NC{{New Customer}}
    C{{Customer}}
    SE{{Support Employee}}

    subgraph SYS [PayLink Wallet and Money Management]
        direction TB
        UC1([Register<br/>US01, FR-1])
        UC2([Upgrade to Verified<br/>US02, FR-2])
        UC3([View Wallet Balance<br/>US03, FR-3])
        UC4([View Transaction<br/>History<br/>US04, FR-3])
        UC7([Hold and Release<br/>Funds<br/>US07, FR-12])
        UC8([Request Refund of<br/>Completed Payment<br/>US08, FR-27])
        UC5([Top Up Wallet<br/>US05, FR-4])
        UC9([Approve Refund<br/>Request<br/>US09, FR-27])
        UC6([Trace Balance through<br/>Ledger Entries<br/>US06, FR-5])
    end

    NC --- UC1
    C --- UC2
    C --- UC3
    C --- UC4
    C --- UC7
    C --- UC8
    C --- UC5
    UC9 --- SE
    UC6 --- SE

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef usecase fill:#ffffff,stroke:#3b4cca,color:#000
    class NC,C,SE actor
    class UC1,UC2,UC3,UC4,UC5,UC6,UC7,UC8,UC9 usecase
    style SYS fill:none,stroke:#888,stroke-width:2px
```