# Use-Case Diagram: PayLink

```mermaid
flowchart LR
    NC{{New Customer}}
    C{{Customer}}
    CA{{Customer or API Client}}
    AG{{Agent}}
    SE{{Support Employee}}
    AD{{Admin}}
    SA{{System Architect}}
    DEV{{Developer}}
    FPS{{Fraud Prevention System}}
    SCB{{System<br/>TopUpNet Callback}}
    SRS{{System<br/>Retry Scheduler}}

    subgraph SYS [PayLink]
        direction TB
        UC1([Register<br/>US01, FR-1])
        UC2([Upgrade to Verified<br/>US02, FR-2])
        UC3([View Wallet Balance<br/>US03, FR-3])
        UC4([View Transaction<br/>History<br/>US04, FR-3])
        UC5([Top Up Wallet<br/>US05, FR-4])
        UC6([Trace Balance through<br/>Ledger Entries<br/>US06, FR-5])
        UC7([Hold and Release<br/>Funds<br/>US07, FR-12])
        UC8([Request Refund of<br/>Completed Payment<br/>US08, FR-27])
        UC9([Approve Refund<br/>Request<br/>US09, FR-27])
        UC10([Log Money<br/>Movements<br/>US10, FR-25])
        UC11([Log Admin<br/>Actions<br/>US11, FR-25])
        UC12([Add a New Biller<br/>US12, FR-6])
        UC13([Edit a Biller<br/>or Service<br/>US13, FR-6])
        UC14([Disable and Re-enable<br/>a Biller or Service<br/>US14, FR-6])
        UC15([View Available<br/>Billers<br/>US15, FR-7])
        UC16([View Required Input<br/>Fields of a Biller<br/>US16, FR-7])
        UC17([Validate Required<br/>Fields Before<br/>Contacting Biller<br/>US17, FR-7])
        UC18([Run a Bill Inquiry<br/>US18, FR-8])
        UC19([Pay a Bill<br/>from Wallet<br/>US19, FR-9])
        UC20([Handle Idempotent<br/>Payment Requests<br/>US20, FR-10])
        UC21([Enforce Payment<br/>State Machine<br/>US21, FR-11])
        UC22([Search Payment<br/>by Reference<br/>US22, FR-20])
        UC23([Pay ElectroCo<br/>REST, JSON<br/>US23, FR-15])
        UC24([Pay AquaCo<br/>SOAP-style XML<br/>US24, FR-15])
        UC25([Pay TopUpNet<br/>Asynchronous Top-up<br/>US25, FR-15])
        UC26([Send Payments to NetCo<br/>in Daily Batch Optional<br/>US26, FR-15])
        UC27([Process Successful<br/>Callback<br/>US27, FR-14])
        UC28([Ignore Duplicate<br/>Callbacks<br/>US28, FR-14])
        UC29([Process Failed Callback<br/>and Refund<br/>US29, FR-14])
        UC30([Reject Conflicting or<br/>Invalid Callbacks<br/>US30, FR-14])
        UC31([Mark Timed-out Payment<br/>as Unknown<br/>US31, FR-13])
        UC32([Re-query Unknown<br/>Payments on Schedule<br/>US32, FR-13])
        UC33([Resolve Unknown Payment<br/>After Retry<br/>US33, FR-13])
        UC34([Wait for Reconciliation<br/>When Retries Exhausted<br/>US34, FR-13])
        UC35([Add New Biller with<br/>Adapter and Configuration<br/>US35, FR-15])
        UC36([Resolve Adapter<br/>from Configuration<br/>US36, FR-15])
        UC37([Absorb Biller API Change<br/>in One Module<br/>US37, FR-15])
        UC38([Pay on Behalf of Customer<br/>and Earn Commission<br/>US38, FR-17])
        UC39([View Daily Totals<br/>US39, FR-28])
        UC40([Calculate Fees by<br/>Fee Rules<br/>US40, FR-16])
        UC41([Edit Fee and Limit Values<br/>Without Redeploying<br/>US41, FR-24])
        UC42([Receive Notifications<br/>on Completion<br/>US42, FR-22])
        UC43([Receive Notifications<br/>on Failure<br/>US43, FR-22])
        UC44([Retry Failed<br/>Notifications<br/>US44, FR-23])
        UC45([Reject Payments<br/>Above Limits<br/>US45, FR-18])
        UC46([Velocity Check and<br/>Temporary Block<br/>US46, FR-19])
        UC47([Block and Unblock<br/>an Account<br/>US47, FR-21])
        UC48([Produce Daily<br/>Reconciliation Report<br/>US48, FR-26])
    end

    NC --- UC1
    C --- UC2
    C --- UC3
    C --- UC4
    C --- UC5
    C --- UC7
    C --- UC8
    SE --- UC6
    SE --- UC9
    SE --- UC10
    AD --- UC11
    AD --- UC12
    AD --- UC13
    AD --- UC14
    C --- UC15
    C --- UC16
    C --- UC17
    C --- UC18
    C --- UC19
    CA --- UC20
    SA --- UC21
    SE --- UC22
    C --- UC23
    C --- UC24
    C --- UC25
    C --- UC26
    SCB --- UC27
    SCB --- UC28
    SCB --- UC29
    SCB --- UC30
    C --- UC31
    SRS --- UC32
    SRS --- UC33
    SE --- UC34
    DEV --- UC35
    DEV --- UC36
    DEV --- UC37
    AG --- UC38
    AD --- UC39
    C --- UC40
    AD --- UC41
    C --- UC42
    C --- UC43
    C --- UC44
    C --- UC45
    FPS --- UC46
    SE --- UC47
    SE --- UC48

    classDef actor fill:#e8f0fe,stroke:#3b4cca,color:#000
    classDef usecase fill:#ffffff,stroke:#3b4cca,color:#000
    class NC,C,CA,AG,SE,AD,SA,DEV,FPS,SCB,SRS actor
    class UC1,UC2,UC3,UC4,UC5,UC6,UC7,UC8,UC9,UC10,UC11,UC12,UC13,UC14,UC15,UC16,UC17,UC18,UC19,UC20,UC21,UC22,UC23,UC24 usecase
    class UC25,UC26,UC27,UC28,UC29,UC30,UC31,UC32,UC33,UC34,UC35,UC36,UC37,UC38,UC39,UC40,UC41,UC42,UC43,UC44,UC45,UC46,UC47,UC48 usecase
    style SYS fill:none,stroke:#888,stroke-width:2px
```
