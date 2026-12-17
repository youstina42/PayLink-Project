import React, { useEffect, useState } from 'react';
import { extractApiError, formatMoney, formatUtc, generateUuid } from '../../api/client';
import {
  calculateFeeQuote,
  createBillInquiry,
  createPayment,
  getActiveBillers,
  getBillerServices,
  getPaymentById,
  getRequiredFields,
  validateCustomerInput,
} from '../../api/endpoints';
import type {
  BillerDto,
  BillerServiceDto,
  BillInquiryResult,
  FeeQuoteResponse,
  PaymentApiResponse,
  RequiredFieldDto,
} from '../../api/types';
import { useAuth } from '../../auth/AuthContext';
import { PaymentDetailPanel } from '../../components/PaymentDetailPanel';

export function CustomerPayBillPage() {
  const { user } = useAuth();
  const customerId = user?.userId ?? '';

  const [billers, setBillers] = useState<BillerDto[]>([]);
  const [services, setServices] = useState<BillerServiceDto[]>([]);
  const [fields, setFields] = useState<RequiredFieldDto[]>([]);

  const [selectedBillerId, setSelectedBillerId] = useState('');
  const [selectedServiceId, setSelectedServiceId] = useState('');
  const [fieldValues, setFieldValues] = useState<Record<string, string>>({});
  const [amountInput, setAmountInput] = useState('');

  const [validationMsg, setValidationMsg] = useState<string | null>(null);
  const [inquiry, setInquiry] = useState<BillInquiryResult | null>(null);
  const [quote, setQuote] = useState<FeeQuoteResponse | null>(null);

  // Idempotency key is generated once per payment attempt and reused if user retries the same draft.
  const [idempotencyKey, setIdempotencyKey] = useState<string>(() => generateUuid());
  const [submittedPayment, setSubmittedPayment] = useState<PaymentApiResponse | null>(null);
  const [isReplay, setIsReplay] = useState(false);

  const [busyAction, setBusyAction] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    void getActiveBillers()
      .then((list) => setBillers(list))
      .catch((err: unknown) => setError(extractApiError(err)));
  }, []);

  useEffect(() => {
    setServices([]);
    setSelectedServiceId('');
    setFields([]);
    setFieldValues({});
    setInquiry(null);
    setQuote(null);
    setValidationMsg(null);
    setIdempotencyKey(generateUuid());

    if (!selectedBillerId) return;
    void getBillerServices(selectedBillerId)
      .then((list) => setServices(list))
      .catch((err: unknown) => setError(extractApiError(err)));
  }, [selectedBillerId]);

  useEffect(() => {
    setFields([]);
    setFieldValues({});
    setInquiry(null);
    setQuote(null);
    setValidationMsg(null);
    setIdempotencyKey(generateUuid());

    if (!selectedBillerId || !selectedServiceId) return;
    void getRequiredFields(selectedBillerId, selectedServiceId)
      .then((list) => {
        setFields(list);
        const initial: Record<string, string> = {};
        for (const f of list) {
          initial[f.label] = '';
        }
        setFieldValues(initial);
      })
      .catch((err: unknown) => setError(extractApiError(err)));
  }, [selectedBillerId, selectedServiceId]);

  const selectedService = services.find((s) => s.id === selectedServiceId) ?? null;

  const updateFieldValue = (label: string, value: string) => {
    setFieldValues((prev) => ({ ...prev, [label]: value }));
    setInquiry(null);
    setValidationMsg(null);
    setIdempotencyKey(generateUuid());
  };

  const handleValidateInputs = async () => {
    if (!selectedBillerId || !selectedServiceId) return;
    setError(null);
    setValidationMsg(null);
    setBusyAction('validate');
    try {
      const res = await validateCustomerInput(selectedBillerId, selectedServiceId, fieldValues);
      if (res.valid) {
        setValidationMsg(res.message || 'Inputs are valid.');
      } else {
        setError((res.errors ?? ['Validation failed.']).join(' | '));
      }
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusyAction(null);
    }
  };

  const handleInquiry = async () => {
    if (!selectedServiceId) return;
    setError(null);
    setInquiry(null);
    setBusyAction('inquiry');
    try {
      const res = await createBillInquiry({
        customerId,
        serviceId: selectedServiceId,
        inputs: fieldValues,
      });
      setInquiry(res);
      setAmountInput(res.amountDue.toFixed(2));
      setQuote(null);
      setIdempotencyKey(generateUuid());
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusyAction(null);
    }
  };

  const handleFeeQuote = async () => {
    if (!selectedServiceId) return;
    const numericAmount = inquiry ? inquiry.amountDue : Number(amountInput);
    if (!Number.isFinite(numericAmount) || numericAmount <= 0) {
      setError('Enter a valid positive amount before requesting a fee quote.');
      return;
    }

    setError(null);
    setBusyAction('quote');
    try {
      const res = await calculateFeeQuote(selectedServiceId, numericAmount);
      setQuote(res);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusyAction(null);
    }
  };

  const handlePaySubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedServiceId || busyAction !== null) return;

    const numericAmount = inquiry ? inquiry.amountDue : Number(amountInput);
    if (!Number.isFinite(numericAmount) || numericAmount <= 0) {
      setError('Enter a valid positive payment amount or run a bill inquiry first.');
      return;
    }

    setError(null);
    setBusyAction('pay');
    try {
      const { payment, isReplay: replayed } = await createPayment({
        customerId,
        serviceId: selectedServiceId,
        amount: numericAmount,
        idempotencyKey,
        inquiryId: inquiry?.inquiryId ?? null,
        inputs: fieldValues,
      });
      setIsReplay(replayed);
      const detail = await getPaymentById(payment.paymentId);
      setSubmittedPayment(detail);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusyAction(null);
    }
  };

  const handleStartNewPayment = () => {
    setSubmittedPayment(null);
    setIsReplay(false);
    setInquiry(null);
    setQuote(null);
    setValidationMsg(null);
    setError(null);
    setIdempotencyKey(generateUuid());
  };

  const isUnknownSubmitted = submittedPayment?.state.toLowerCase() === 'unknown';

  return (
    <div>
      <h4 className="mb-3">Pay a Bill</h4>

      {error && <div className="alert alert-danger">{error}</div>}
      {validationMsg && <div className="alert alert-success py-2">{validationMsg}</div>}

      <div className="card">
        <div className="card-body">
          <form onSubmit={handlePaySubmit}>
            <div className="row g-3 mb-3">
              <div className="col-md-6">
                <label className="form-label" htmlFor="billerSelect">
                  Biller
                </label>
                <select
                  id="billerSelect"
                  className="form-select"
                  value={selectedBillerId}
                  onChange={(e) => setSelectedBillerId(e.target.value)}
                  required
                >
                  <option value="">-- Select an active biller --</option>
                  {billers.map((b) => (
                    <option key={b.id} value={b.id}>
                      {b.name} ({b.code}) — {b.serviceType}
                    </option>
                  ))}
                </select>
              </div>

              <div className="col-md-6">
                <label className="form-label" htmlFor="serviceSelect">
                  Service
                </label>
                <select
                  id="serviceSelect"
                  className="form-select"
                  value={selectedServiceId}
                  onChange={(e) => setSelectedServiceId(e.target.value)}
                  disabled={!selectedBillerId}
                  required
                >
                  <option value="">-- Select a service --</option>
                  {services.map((s) => (
                    <option key={s.id} value={s.id}>
                      {s.name} ({formatMoney(s.minAmount)} – {formatMoney(s.maxAmount)})
                    </option>
                  ))}
                </select>
              </div>
            </div>

            {selectedService && (
              <>
                <div className="mb-3">
                  <div className="d-flex justify-content-between align-items-center mb-2">
                    <strong>Required Biller Fields</strong>
                    <button
                      type="button"
                      className="btn btn-outline-secondary btn-sm"
                      onClick={() => void handleValidateInputs()}
                      disabled={busyAction !== null}
                    >
                      {busyAction === 'validate' ? 'Validating...' : 'Validate Inputs'}
                    </button>
                  </div>

                  {fields.length === 0 ? (
                    <p className="text-muted small">No required fields configured for this service.</p>
                  ) : (
                    <div className="row g-2">
                      {fields.map((field) => (
                        <div className="col-md-6" key={field.id}>
                          <label className="form-label small mb-1" htmlFor={`field-${field.id}`}>
                            {field.label}{' '}
                            <span className="text-muted">({field.validationRule})</span>
                          </label>
                          <input
                            id={`field-${field.id}`}
                            type="text"
                            className="form-control form-control-sm"
                            value={fieldValues[field.label] ?? ''}
                            onChange={(e) => updateFieldValue(field.label, e.target.value)}
                            required={field.validationRule.toLowerCase().includes('required')}
                          />
                        </div>
                      ))}
                    </div>
                  )}
                </div>

                <div className="row g-3 align-items-end mb-3">
                  <div className="col-md-4">
                    <label className="form-label" htmlFor="payAmount">
                      Amount (EGP)
                    </label>
                    <input
                      id="payAmount"
                      type="number"
                      step="0.01"
                      min="0.01"
                      className="form-control"
                      value={amountInput}
                      onChange={(e) => {
                        setAmountInput(e.target.value);
                        setInquiry(null);
                        setQuote(null);
                        setIdempotencyKey(generateUuid());
                      }}
                      readOnly={Boolean(inquiry)}
                      required
                    />
                    {inquiry && (
                      <div className="form-text">
                        Locked to inquiry amount. Clear inquiry to pay a custom amount.
                      </div>
                    )}
                  </div>

                  <div className="col-md-8 d-flex flex-wrap gap-2">
                    <button
                      type="button"
                      className="btn btn-outline-primary"
                      onClick={() => void handleInquiry()}
                      disabled={busyAction !== null}
                    >
                      {busyAction === 'inquiry' ? 'Inquiring...' : '1. Bill Inquiry'}
                    </button>
                    {inquiry && (
                      <button
                        type="button"
                        className="btn btn-outline-secondary"
                        onClick={() => {
                          setInquiry(null);
                          setIdempotencyKey(generateUuid());
                        }}
                      >
                        Clear Inquiry
                      </button>
                    )}
                    <button
                      type="button"
                      className="btn btn-outline-info"
                      onClick={() => void handleFeeQuote()}
                      disabled={busyAction !== null}
                    >
                      {busyAction === 'quote' ? 'Quoting...' : '2. Get Fee Quote'}
                    </button>
                  </div>
                </div>

                {inquiry && (
                  <div className="alert alert-light border small">
                    <strong>Bill Inquiry Result:</strong> Inquiry ID{' '}
                    <code>{inquiry.inquiryId}</code> | Amount Due:{' '}
                    <strong>{formatMoney(inquiry.amountDue, inquiry.currency)}</strong> | Fee:{' '}
                    <strong>{formatMoney(inquiry.fee, inquiry.currency)}</strong> | Total:{' '}
                    <strong>{formatMoney(inquiry.total, inquiry.currency)}</strong> | Provider Ref:{' '}
                    <code>{inquiry.providerReference ?? '-'}</code> | Expires:{' '}
                    {formatUtc(inquiry.expiresAtUtc)}
                  </div>
                )}

                {quote && (
                  <div className="alert alert-light border small">
                    <strong>Fee Quote:</strong> Payment{' '}
                    {formatMoney(quote.paymentAmount, quote.currency)} + Fee{' '}
                    <strong>{formatMoney(quote.fee, quote.currency)}</strong> = Total{' '}
                    <strong>{formatMoney(quote.paymentAmount + quote.fee, quote.currency)}</strong>
                    {quote.promotionId ? (
                      <span className="badge bg-success ms-2">Promotion Applied</span>
                    ) : null}
                  </div>
                )}

                <div className="d-flex justify-content-between align-items-center flex-wrap gap-2 border-top pt-3">
                  <div className="small text-muted">
                    Idempotency Key: <code>{idempotencyKey}</code>
                  </div>
                  <div className="d-flex gap-2">
                    {submittedPayment && (
                      <button
                        type="button"
                        className="btn btn-outline-secondary"
                        onClick={handleStartNewPayment}
                      >
                        Start New Payment
                      </button>
                    )}
                    <button
                      type="submit"
                      className="btn btn-primary"
                      disabled={busyAction !== null || isUnknownSubmitted || Boolean(submittedPayment)}
                      title={
                        submittedPayment
                          ? 'Click "Start New Payment" to create another payment'
                          : undefined
                      }
                    >
                      {busyAction === 'pay' ? 'Submitting Payment...' : '3. Submit Payment'}
                    </button>
                  </div>
                </div>
              </>
            )}
          </form>
        </div>
      </div>

      {submittedPayment && (
        <div className="mt-3">
          {isReplay && (
            <div className="alert alert-info py-2 small">
              Idempotent replay detected: returned the existing payment for key{' '}
              <code>{idempotencyKey}</code> without charging twice.
            </div>
          )}
          <PaymentDetailPanel
            payment={submittedPayment}
            onUpdated={(updated) => setSubmittedPayment(updated)}
          />
        </div>
      )}
    </div>
  );
}
