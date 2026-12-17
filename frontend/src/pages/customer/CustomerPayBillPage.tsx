import React, { useEffect, useRef, useState } from 'react';
import type { ServiceBillerInfo } from '../../api/billerLookup';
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

  // Idempotency key is generated once per payment draft and preserved when retrying the same draft.
  const [idempotencyKey, setIdempotencyKey] = useState<string>(() => generateUuid());
  const [submittedPayment, setSubmittedPayment] = useState<PaymentApiResponse | null>(null);
  const [submittedBillerInfo, setSubmittedBillerInfo] = useState<ServiceBillerInfo | null>(null);
  const [isReplay, setIsReplay] = useState(false);

  const [busyAction, setBusyAction] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const submittingRef = useRef(false);

  const selectedBiller = billers.find((b) => b.id === selectedBillerId) ?? null;
  const isTopUpNetBiller =
    selectedBiller !== null &&
    (selectedBiller.adapterKey.trim().toLowerCase() === 'topupnet' ||
      selectedBiller.code.trim().toLowerCase() === 'topupnet' ||
      selectedBiller.name.trim().toLowerCase() === 'topupnet');
  const supportsBillInquiry = !isTopUpNetBiller;
  const selectedService =
    services.find((s) => s.id === selectedServiceId && s.billerId === selectedBillerId) ?? null;
  const verifiedBillerId = selectedService?.billerId ?? '';
  const verifiedServiceId = selectedService?.id ?? '';

  useEffect(() => {
    let cancelled = false;
    void getActiveBillers()
      .then((list) => {
        if (!cancelled) setBillers(list);
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(extractApiError(err));
      });
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    if (!selectedBillerId) return;
    let cancelled = false;
    void getBillerServices(selectedBillerId)
      .then((list) => {
        if (cancelled) return;
        setServices(list.filter((s) => s.billerId === selectedBillerId));
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        setServices([]);
        setError(extractApiError(err));
      });
    return () => {
      cancelled = true;
    };
  }, [selectedBillerId]);

  useEffect(() => {
    if (!verifiedBillerId || !verifiedServiceId) return;
    let cancelled = false;
    void getRequiredFields(verifiedBillerId, verifiedServiceId)
      .then((list) => {
        if (cancelled) return;
        setFields(list);
        const initial: Record<string, string> = {};
        for (const f of list) {
          initial[f.label] = '';
        }
        setFieldValues(initial);
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        setFields([]);
        setFieldValues({});
        setError(extractApiError(err));
      });
    return () => {
      cancelled = true;
    };
  }, [verifiedBillerId, verifiedServiceId]);

  const clearPaymentDraftState = () => {
    setInquiry(null);
    setQuote(null);
    setValidationMsg(null);
    setError(null);
    setSubmittedPayment(null);
    setSubmittedBillerInfo(null);
    setIsReplay(false);
    setIdempotencyKey(generateUuid());
  };

  const handleBillerChange = (nextBillerId: string) => {
    setSelectedBillerId(nextBillerId);
    setSelectedServiceId('');
    setServices([]);
    setFields([]);
    setFieldValues({});
    setAmountInput('');
    clearPaymentDraftState();
  };

  const handleServiceChange = (nextServiceId: string) => {
    const validService =
      nextServiceId === ''
        ? null
        : (services.find((s) => s.id === nextServiceId && s.billerId === selectedBillerId) ?? null);
    setSelectedServiceId(validService?.id ?? '');
    setFields([]);
    setFieldValues({});
    setAmountInput('');
    clearPaymentDraftState();
  };

  const handleStartNewPayment = () => {
    setSelectedBillerId('');
    setSelectedServiceId('');
    setServices([]);
    setFields([]);
    setFieldValues({});
    setAmountInput('');
    clearPaymentDraftState();
  };

  const isCompletedSubmitted = submittedPayment?.state.toLowerCase() === 'completed';
  const isUnknownSubmitted = submittedPayment?.state.toLowerCase() === 'unknown';

  const updateFieldValue = (label: string, value: string) => {
    setFieldValues((prev) => ({ ...prev, [label]: value }));
    setInquiry(null);
    setQuote(null);
    setValidationMsg(null);
    setError(null);
    if (submittedPayment) {
      setSubmittedPayment(null);
      setSubmittedBillerInfo(null);
      setIsReplay(false);
    }
    setIdempotencyKey(generateUuid());
  };

  const handleAmountChange = (value: string) => {
    setAmountInput(value);
    setInquiry(null);
    setQuote(null);
    setValidationMsg(null);
    setError(null);
    if (submittedPayment) {
      setSubmittedPayment(null);
      setSubmittedBillerInfo(null);
      setIsReplay(false);
    }
    setIdempotencyKey(generateUuid());
  };

  const handleValidateInputs = async () => {
    if (!selectedService || busyAction !== null) return;
    setError(null);
    setValidationMsg(null);
    setBusyAction('validate');
    try {
      const res = await validateCustomerInput(
        selectedService.billerId,
        selectedService.id,
        fieldValues,
      );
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
    if (!selectedService || !supportsBillInquiry || busyAction !== null) return;
    setError(null);
    setInquiry(null);
    setBusyAction('inquiry');
    try {
      const res = await createBillInquiry({
        customerId,
        serviceId: selectedService.id,
        inputs: fieldValues,
      });
      setInquiry(res);
      setAmountInput(res.amountDue.toFixed(2));
      setQuote(null);
      if (submittedPayment) {
        setSubmittedPayment(null);
        setSubmittedBillerInfo(null);
        setIsReplay(false);
      }
      setIdempotencyKey(generateUuid());
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusyAction(null);
    }
  };

  const handleFeeQuote = async () => {
    if (!selectedService || busyAction !== null) return;
    const numericAmount = inquiry ? inquiry.amountDue : Number(amountInput);
    if (!Number.isFinite(numericAmount) || numericAmount <= 0) {
      setError('Enter a valid positive amount before requesting a fee quote.');
      return;
    }

    setError(null);
    setBusyAction('quote');
    try {
      const res = await calculateFeeQuote(selectedService.id, numericAmount);
      setQuote(res);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusyAction(null);
    }
  };

  const handlePaySubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedService || busyAction !== null || submittedPayment !== null || submittingRef.current) {
      return;
    }

    const numericAmount = inquiry ? inquiry.amountDue : Number(amountInput);
    if (!Number.isFinite(numericAmount) || numericAmount <= 0) {
      setError(
        supportsBillInquiry
          ? 'Enter a valid positive payment amount or run a bill inquiry first.'
          : 'Enter a valid positive payment amount.',
      );
      return;
    }

    submittingRef.current = true;
    setError(null);
    setBusyAction('pay');
    try {
      const { payment, isReplay: replayed } = await createPayment({
        customerId,
        serviceId: selectedService.id,
        amount: numericAmount,
        idempotencyKey,
        inquiryId: inquiry?.inquiryId ?? null,
        inputs: fieldValues,
      });
      setIsReplay(replayed);
      setSubmittedBillerInfo(
        selectedBiller
          ? {
              billerId: selectedBiller.id,
              billerName: selectedBiller.name,
              billerCode: selectedBiller.code,
              serviceId: selectedService.id,
              serviceName: selectedService.name,
            }
          : null,
      );
      const detail = await getPaymentById(payment.paymentId);
      setSubmittedPayment(detail);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      submittingRef.current = false;
      setBusyAction(null);
    }
  };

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
                  onChange={(e) => handleBillerChange(e.target.value)}
                  disabled={busyAction !== null}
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
                  value={selectedService?.id ?? ''}
                  onChange={(e) => handleServiceChange(e.target.value)}
                  disabled={!selectedBillerId || busyAction !== null}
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
                      disabled={busyAction !== null || isUnknownSubmitted}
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
                            disabled={busyAction !== null || isUnknownSubmitted}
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
                      onChange={(e) => handleAmountChange(e.target.value)}
                      readOnly={Boolean(inquiry)}
                      disabled={busyAction !== null || isUnknownSubmitted}
                      required
                    />
                    {inquiry && (
                      <div className="form-text">
                        Locked to inquiry amount. Clear inquiry to pay a custom amount.
                      </div>
                    )}
                  </div>

                  <div className="col-md-8 d-flex flex-wrap gap-2">
                    {supportsBillInquiry && (
                      <button
                        type="button"
                        className="btn btn-outline-primary"
                        onClick={() => void handleInquiry()}
                        disabled={busyAction !== null || isUnknownSubmitted}
                      >
                        {busyAction === 'inquiry' ? 'Inquiring...' : '1. Bill Inquiry'}
                      </button>
                    )}
                    {supportsBillInquiry && inquiry && (
                      <button
                        type="button"
                        className="btn btn-outline-secondary"
                        disabled={busyAction !== null || isUnknownSubmitted}
                        onClick={() => {
                          setInquiry(null);
                          setQuote(null);
                          if (submittedPayment) {
                            setSubmittedPayment(null);
                            setSubmittedBillerInfo(null);
                            setIsReplay(false);
                          }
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
                      disabled={busyAction !== null || isUnknownSubmitted}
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
                        className={isCompletedSubmitted ? 'btn btn-outline-primary' : 'btn btn-outline-secondary'}
                        onClick={handleStartNewPayment}
                        disabled={busyAction !== null}
                      >
                        {isCompletedSubmitted ? 'Pay Another Bill' : 'Start New Payment'}
                      </button>
                    )}
                    <button
                      type="submit"
                      className="btn btn-primary"
                      disabled={busyAction !== null || isUnknownSubmitted || Boolean(submittedPayment)}
                      title={
                        submittedPayment
                          ? isCompletedSubmitted
                            ? 'Click "Pay Another Bill" to start a new payment'
                            : 'Click "Start New Payment" to create another payment'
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
          {isCompletedSubmitted && (
            <div className="alert alert-success d-flex justify-content-between align-items-center flex-wrap gap-2 py-2">
              <div>
                <strong>Payment completed:</strong> <code>{submittedPayment.reference}</code> (Total{' '}
                <strong>{formatMoney(submittedPayment.total)}</strong>).
              </div>
              <button
                type="button"
                className="btn btn-primary btn-sm"
                onClick={handleStartNewPayment}
                disabled={busyAction !== null}
              >
                Pay Another Bill
              </button>
            </div>
          )}
          {isReplay && (
            <div className="alert alert-info py-2 small">
              Idempotent replay detected: returned the existing payment for key{' '}
              <code>{idempotencyKey}</code> without charging twice.
            </div>
          )}
          <PaymentDetailPanel
            payment={submittedPayment}
            billerInfo={submittedBillerInfo ?? undefined}
            onUpdated={(updated) => setSubmittedPayment(updated)}
          />
        </div>
      )}
    </div>
  );
}
