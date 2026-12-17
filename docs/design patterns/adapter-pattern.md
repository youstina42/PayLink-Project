# Adapter Pattern: Biller Integration and Payments

This document describes the Adapter Pattern as implemented in the BillerIntegration and Payments modules. It is based on the checked-in source, the pattern inventory, and the recorded project history. It does not claim that the original AI prompt or response is available where the prompt log does not preserve it.

## 1. Problem

PayLink integrates with billers that expose different protocols and payload formats. ElectroCo uses REST/JSON and request signatures, AquaCo uses SOAP/XML, and TopUpNet uses REST/JSON with an asynchronous callback flow. Their request fields, response formats, status values, and error behavior are different.

Putting provider-specific serialization, HTTP transport, status mapping, and timeout handling directly into Payment Processing would couple the payment workflow to every biller's protocol. A provider change could then affect payment orchestration and increase the risk of incorrectly treating an uncertain provider response as a confirmed failure.

The Adapter Pattern gives each provider a common interface while translating its protocol and result semantics into PayLink's internal DTOs. A second adapter boundary translates the BillerIntegration contract into the Payments contract.

## 2. Original code and TDD RED

The checked-in archive contains the current implementation and the pattern inventory, but it does not contain the parent source tree for the initial adapter commit or a preserved RED-stage diff. Therefore, an exact pre-Adapter implementation cannot be quoted from this archive.

The documented historical evidence is that commit `0f2c948` introduced the biller catalog and provider integration, and commit `32a67c7` later changed ElectroCo's protocol behind the existing adapter boundary. The checked-in pattern inventory explicitly says the original exact AI prompt and response for the initial adapter work are not preserved.

No old switch-based payment-provider implementation or RED-stage `NotImplementedException` is asserted here because that evidence is not present in the archive.


## 3. AI response and implementation history

The pattern inventory records:

- Commit `0f2c948` introduced the biller catalog and provider integration.
- Commit `32a67c7` later changed ElectroCo's protocol behind the existing adapter boundary.

The final implementation is split across:

- `BillerIntegration/Application/Interfaces/IBillerProviderAdapter.cs`
- `BillerIntegration/Infrastructure/Adapters/ElectroCoAdapter.cs`
- `BillerIntegration/Infrastructure/Adapters/AquaCoAdapter.cs`
- `BillerIntegration/Infrastructure/Adapters/TopUpNetAdapter.cs`
- `BillerIntegration/Infrastructure/Adapters/PaymentBillerAdapter.cs`
- `Payments/Application/Interfaces/IPaymentBillerAdapter.cs`

The provider adapters return common BillerIntegration DTOs. `PaymentBillerAdapter` selects the provider adapter and maps its result into the Payments `BillerDispatchResult` contract.

## 4. Critique and corrections

### Provider result safety

- **Observed decision:** ambiguous provider outcomes map to `Unknown`, not to a confirmed `Failed` payment. This is important because a timeout or malformed response does not prove that the provider did not process the payment.
- **Observed behavior:** ElectroCo converts EGP to whole piasters for its provider payload and uses signed REST requests. It maps only documented confirmed rejection codes to `Failed`; ambiguous responses, connection failures, timeouts, and invalid responses become `Unknown`.
- **Observed behavior:** AquaCo builds SOAP/XML requests and parses SOAP responses. It treats known account/bill/amount rejection codes as confirmed failures, while SOAP faults, server errors, timeouts, and unexpected responses remain `Unknown`.
- **Observed behavior:** TopUpNet submits a REST request and expects an accepted response with matching client reference and a provider reference. It supports status queries and maps succeeded, failed, pending/accepted, and ambiguous outcomes separately.
- **Observed behavior:** the default `QueryPaymentStatusAsync` implementation returns `Unknown` with `STATUS_QUERY_NOT_SUPPORTED`. A provider that does not implement authoritative status lookup therefore cannot automatically resolve an uncertain payment through that default.
- **Human critique:** provider semantics must remain conservative. A generic HTTP error must not be interpreted as proof of payment failure, because the provider may have processed a request before the response was lost.

### Boundary and maintainability

- `IBillerProviderAdapter` belongs to BillerIntegration and exposes inquiry, payment submission, and payment-status query operations.
- `IPaymentBillerAdapter` belongs to Payments and exposes the payment pipeline's stable dispatch contract.
- `PaymentBillerAdapter` translates between these module contracts. This keeps the payment pipeline independent of provider DTOs.
- Each provider still needs explicit registration, configuration, mock behavior, and contract tests. The Adapter Pattern does not automatically validate an external provider's undocumented behavior.

## 5. Final implementation

### Responsibilities

- **`IBillerProviderAdapter`** defines `AdapterKey`, `InquireAsync`, `SubmitPaymentAsync`, and `QueryPaymentStatusAsync`.
- **`ElectroCoAdapter`** handles ElectroCo REST/JSON requests, request signing, piaster conversion, provider response parsing, and conservative outcome mapping.
- **`AquaCoAdapter`** handles AquaCo SOAP/XML envelopes, SOAP faults, response parsing, and outcome mapping.
- **`TopUpNetAdapter`** handles TopUpNet REST/JSON submission and status queries. It treats accepted asynchronous requests separately from confirmed completion.
- **`IPaymentBillerAdapter`** defines the contract consumed by Payments without exposing provider-specific DTOs.
- **`PaymentBillerAdapter`** resolves the provider adapter, translates request DTOs, invokes the provider, and maps `Succeeded`, `Failed`, `Accepted`, and `Unknown` into the corresponding payment dispatch outcomes.

```mermaid
classDiagram
    class IBillerProviderAdapter {
        <<interface>>
        +AdapterKey string
        +InquireAsync(request)
        +SubmitPaymentAsync(request)
        +QueryPaymentStatusAsync(request)
    }
    class ElectroCoAdapter
    class AquaCoAdapter
    class TopUpNetAdapter
    class IPaymentBillerAdapter {
        <<interface>>
        +CanHandle(adapterKey) bool
        +SendAsync(request)
        +QueryStatusAsync(request)
    }
    class PaymentBillerAdapter
    class IBillerAdapterFactory {
        <<interface>>
        +GetAdapter(adapterKey)
        +TryGetAdapter(adapterKey)
    }
    IBillerProviderAdapter <|.. ElectroCoAdapter
    IBillerProviderAdapter <|.. AquaCoAdapter
    IBillerProviderAdapter <|.. TopUpNetAdapter
    IPaymentBillerAdapter <|.. PaymentBillerAdapter
    PaymentBillerAdapter --> IBillerAdapterFactory : resolves provider
    IBillerAdapterFactory --> IBillerProviderAdapter : returns
