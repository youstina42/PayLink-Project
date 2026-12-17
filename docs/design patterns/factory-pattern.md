# Factory Pattern: Biller Integration

This document describes the Factory Pattern as implemented by `BillerAdapterFactory` in the BillerIntegration module. It is based on the checked-in source, tests, and pattern inventory. It does not invent a historical AI prompt or response that is not preserved in the project records.

## 1. Problem

Payment Processing must select the correct provider adapter using the persisted biller's `AdapterKey`. The system supports multiple billers, and the provider implementation should not be selected through a provider-specific conditional or switch inside the payment pipeline.

If payment orchestration knows every concrete adapter, each new provider would require changes to payment-processing code. Selection logic could also become inconsistent if different callers normalize adapter keys differently or silently choose one of multiple registrations.

The Factory Pattern centralizes adapter resolution. The application asks `IBillerAdapterFactory` for the adapter associated with a key, while the factory owns the mapping from normalized keys to registered provider adapters.

## 2. Original code and TDD RED

The checked-in archive contains the current factory implementation and the pattern inventory, but it does not include the parent source tree or a RED-stage diff for the original factory work. Therefore, an exact pre-Factory implementation cannot be quoted from the archive.

The pattern inventory records that `BillerAdapterFactory` arrived with the initial integration work in commit `0f2c948`. It also states that a specific original AI prompt/answer was not found in the checked-in prompt history.

No earlier provider switch statement or RED-stage throwing factory is claimed without source evidence.


## 3. AI response and implementation history

The pattern inventory records that `BillerAdapterFactory` arrived with the initial integration work in commit `0f2c948`.

The current implementation is in:

- `BillerIntegration/Application/Interfaces/IBillerAdapterFactory.cs`
- `BillerIntegration/Infrastructure/Adapters/BillerAdapterFactory.cs`
- `BillerIntegration/Infrastructure/Adapters/PaymentBillerAdapter.cs`

The factory receives the registered `IEnumerable<IBillerProviderAdapter>` and builds a read-only dictionary keyed by normalized adapter keys. `PaymentBillerAdapter` uses the factory to resolve the adapter for a payment request.

## 4. Critique and corrections

### Key normalization and duplicate registrations

- **Observed behavior:** adapter keys are trimmed and compared using `StringComparer.OrdinalIgnoreCase`.
- **Observed behavior:** the constructor rejects a null adapter collection, null adapter entries, empty/whitespace keys, and duplicate keys after normalization.
- **Observed behavior:** `GetAdapter` throws a `KeyNotFoundException` for an unknown key. `TryGetAdapter` returns `false` for blank or unknown keys.
- **Human critique:** duplicate registration must fail explicitly. Silently choosing one duplicate would make provider routing dependent on registration order and could route payments to an unintended provider.
- **Human critique:** the factory resolves only adapters that have been registered. It does not create or provision biller catalog rows and is not a runtime plugin discovery mechanism.

### Responsibility boundary

- `BillerAdapterFactory` owns key-to-adapter resolution.
- `PaymentBillerAdapter` owns translation from the Payments contract to the provider adapter contract.
- The payment pipeline remains unaware of concrete provider adapter classes.
- Adding a provider still requires implementation, configuration, dependency-injection registration, and tests.

## 5. Final implementation

### Responsibilities

- **`IBillerAdapterFactory`** exposes `GetAdapter(string adapterKey)` and `TryGetAdapter(string adapterKey, out IBillerProviderAdapter? adapter)`.
- **`BillerAdapterFactory`** builds a case-insensitive dictionary from registered `IBillerProviderAdapter` instances, trims keys, rejects invalid/duplicate registrations, and resolves adapters.
- **`PaymentBillerAdapter`** asks the factory for the provider adapter and translates inquiry/payment status and dispatch results between BillerIntegration and Payments.
- **`IBillerProviderAdapter`** provides the common provider contract implemented by ElectroCo, AquaCo, and TopUpNet adapters.

```mermaid
classDiagram
    class IBillerAdapterFactory {
        <<interface>>
        +TryGetAdapter(adapterKey, adapter) bool
        +GetAdapter(adapterKey) IBillerProviderAdapter
    }
    class BillerAdapterFactory {
        -adapters IReadOnlyDictionary
        +TryGetAdapter(adapterKey, adapter) bool
        +GetAdapter(adapterKey) IBillerProviderAdapter
    }
    class IBillerProviderAdapter {
        <<interface>>
        +AdapterKey string
        +SubmitPaymentAsync(request)
        +QueryPaymentStatusAsync(request)
    }
    class PaymentBillerAdapter {
        +CanHandle(adapterKey) bool
        +SendAsync(request)
        +QueryStatusAsync(request)
    }
    IBillerAdapterFactory <|.. BillerAdapterFactory
    BillerAdapterFactory o--> IBillerProviderAdapter : registered adapters
    PaymentBillerAdapter --> IBillerAdapterFactory : resolves by key
```

The factory is registered in the application composition root together with the provider adapters. The factory does not own payment validation, wallet operations, or biller catalog administration.

## 6. Benefits and trade-offs

The factory centralizes provider selection and makes it straightforward to test key resolution independently of payment orchestration. Case-insensitive matching and duplicate-key rejection make routing deterministic. A new provider can be added without embedding another provider-specific branch in the payment pipeline.

The factory adds an abstraction and a dictionary built from explicit dependency-injection registrations. Adding a provider still requires a code and composition-root change; adapters are not discovered dynamically. The factory also cannot guarantee that a persisted `AdapterKey` is correct or that an external provider is available. Those concerns remain with catalog validation, configuration, adapter behavior, and integration tests.

## 7. Testing evidence

Focused tests in [`BillerAdapterFactoryTests.cs`](../tests/PayLink.Tests/BillerIntegration/Unit/BillerAdapterFactoryTests.cs) include:

- `Get_adapter_returns_the_registered_adapter`
- `Get_adapter_resolves_multiple_adapters_by_exact_key`
- `Get_adapter_resolves_adapter_keys_case_insensitively_and_ignores_surrounding_whitespace`
- `Get_adapter_throws_for_an_unknown_key`
- `Constructor_rejects_duplicate_adapter_keys_including_case_insensitive_duplicates`

The adapter-to-payment translation is also covered by [`PaymentBillerAdapterTests.cs`](../tests/PayLink.Tests/BillerIntegration/Unit/PaymentBillerAdapterTests.cs), including live-adapter routing, stable references, cancellation, and mapping of biller outcomes.

## Related architecture documentation

The implemented-pattern inventory is in [`architecture-patterns.md`](./architecture-patterns.md). Provider-specific behavior is described in [`biller-integration.md`](./biller-integration.md).
