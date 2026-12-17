import React, { useEffect, useRef, useState } from 'react';
import { extractApiError, formatMoney, formatUtc, generateUuid } from '../../api/client';
import {
  agentCashTopUp,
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
  WalletTransactionResponse,
} from '../../api/types';
import { PaymentDetailPanel } from '../../components/PaymentDetailPanel';

export function AgentTerminalPage() {
  // Cash top-up state
  const [topUpCustomerId, setTopUpCustomerId] = useState('');
  const [topUpAmount, setTopUpAmount] = useState('100');
  const [topUpReason, setTopUpReason] = useState('Agent counter cash deposit');
  const [topUpOpId, setTopUpOpId] = useState<string>(() => generateUuid());
  const [topUpBusy, setTopUpBusy] = useState(false);
  const [topUpError, setTopUpError] = useState<string | null>(null);
  const [topUpResult, setTopUpResult] = useState<WalletTransactionResponse | null>(null);

  // Payment on behalf of customer state
  const [payCustomerId, setPayCustomerId] = useState('');
  const [billers, setBillers] = useState<BillerDto[]>([]);
  const [services, setServices] = useState<BillerServiceDto[]>([]);
  const [fields, setFields] = useState<RequiredFieldDto[]>([]);
  const [selectedBillerId, setSelectedBillerId] = useState('');
  const [selectedServiceId, setSelectedServiceId] = useState('');
  const [fieldValues, setFieldValues] = useState<Record<string, string>>({});
  const [amountInput, setAmountInput] = useState('');
  const [inquiry, setInquiry] = useState<BillInquiryResult | null>(null);
  const [quote, setQuote] = useState<FeeQuoteResponse | null>(null);
  const [validationMsg, setValidationMsg] = useState<string | null>(null);
  const [idempotencyKey, setIdempotencyKey] = useState<string>(() => generateUuid());
  const [submittedPayment, setSubmittedPayment] = useState<PaymentApiResponse | null>(null);
  const [isReplay, setIsReplay] = useState(false);
  const [payBusy, setPayBusy] = useState<string | null>(null);
  const [payError, setPayError] = useState<string | null>(null);
  const paySubmittingRef = useRef(false);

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
        if (!cancelled) setPayError(extractApiError(err));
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
        if (!cancelled) setServices(list.filter((s) => s.billerId === selectedBillerId));
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setServices([]);
          setPayError(extractApiError(err));
        }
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
        const init: Record<string, string> = {};
        for (const f of list) init[f.label] = '';
        setFieldValues(init);
      })
      .catch((err: unknown) => {
        if (!cancelled) {
          setFields([]);
          setFieldValues({});
          setPayError(extractApiError(err));
        }
      });
    return () => {
      cancelled = true;
    };
  }, [verifiedBillerId, verifiedServiceId]);

  const clearAgentPaymentDraft = () => {
    setInquiry(null);
    setQuote(null);
    setValidationMsg(null);
    setPayError(null);
    setSubmittedPayment(null);
    setIsReplay(false);
    setIdempotencyKey(generateUuid());
  };

  const handleAgentBillerChange = (nextBillerId: string) => {
    setSelectedBillerId(nextBillerId);
    setSelectedServiceId('');
    setServices([]);
    setFields([]);
    setFieldValues({});
    setAmountInput('');
    clearAgentPaymentDraft();
  };

  const handleAgentServiceChange = (nextServiceId: string) => {
    const valid =
      nextServiceId === ''
        ? null
        : (services.find((s) => s.id === nextServiceId && s.billerId === selectedBillerId) ?? null);
    setSelectedServiceId(valid?.id ?? '');
    setFields([]);
    setFieldValues({});
    setAmountInput('');
    clearAgentPaymentDraft();
  };

  const handleAgentNewPayment = () => {
    setSelectedBillerId('');
    setSelectedServiceId('');
    setServices([]);
    setFields([]);
    setFieldValues({});
    setAmountInput('');
    clearAgentPaymentDraft();
  };

  const handleCashTopUp = async (e: React.FormEvent) => {
    e.preventDefault();
    setTopUpError(null);
    setTopUpResult(null);
    const amount = Number(topUpAmount);
    if (!topUpCustomerId.trim() || !Number.isFinite(amount) || amount <= 0) {
      setTopUpError('Valid Customer ID and positive amount are required.');
      return;
    }

    setTopUpBusy(true);
    try {
      const txn = await agentCashTopUp(topUpCustomerId.trim(), {
        amount,
        currency: 'EGP',
        reason: topUpReason.trim() || 'Agent cash top-up',
        operationId: topUpOpId,
      });
      setTopUpResult(txn);
      setTopUpOpId(generateUuid());
    } catch (err) {
      setTopUpError(extractApiError(err));
    } finally {
      setTopUpBusy(false);
    }
  };

  const handleValidate = async () => {
    if (!selectedService || payBusy !== null) return;
    setPayError(null);
    setValidationMsg(null);
    setPayBusy('validate');
    try {
      const res = await validateCustomerInput(
        selectedService.billerId,
        selectedService.id,
        fieldValues,
      );
      if (res.valid) setValidationMsg(res.message || 'Inputs are valid.');
      else setPayError((res.errors ?? ['Invalid inputs.']).join(' | '));
    } catch (err) {
      setPayError(extractApiError(err));
    } finally {
      setPayBusy(null);
    }
  };

  const handleInquiry = async () => {
    if (!supportsBillInquiry) return;
    if (!payCustomerId.trim() || !selectedService) {
      setPayError('Customer ID and Service are required for inquiry.');
      return;
    }
    if (payBusy !== null) return;
    setPayError(null);
    setInquiry(null);
    setPayBusy('inquiry');
    try {
      const res = await createBillInquiry({
        customerId: payCustomerId.trim(),
        serviceId: selectedService.id,
        inputs: fieldValues,
      });
      setInquiry(res);
      setAmountInput(res.amountDue.toFixed(2));
      setQuote(null);
      if (submittedPayment) {
        setSubmittedPayment(null);
        setIsReplay(false);
      }
      setIdempotencyKey(generateUuid());
    } catch (err) {
      setPayError(extractApiError(err));
    } finally {
      setPayBusy(null);
    }
  };

  const handleQuote = async () => {
    if (!selectedService || payBusy !== null) return;
    const numericAmount = inquiry ? inquiry.amountDue : Number(amountInput);
    if (!Number.isFinite(numericAmount) || numericAmount <= 0) {
      setPayError('Enter a positive amount before requesting a fee quote.');
      return;
    }
    setPayError(null);
    setPayBusy('quote');
    try {
      setQuote(await calculateFeeQuote(selectedService.id, numericAmount));
    } catch (err) {
      setPayError(extractApiError(err));
    } finally {
      setPayBusy(null);
    }
  };

  const handleAgentPayment = async (e: React.FormEvent) => {
    e.preventDefault();
    if (
      !payCustomerId.trim() ||
      !selectedService ||
      payBusy !== null ||
      submittedPayment !== null ||
      paySubmittingRef.current
    ) {
      return;
    }
    const numericAmount = inquiry ? inquiry.amountDue : Number(amountInput);
    if (!Number.isFinite(numericAmount) || numericAmount <= 0) {
      setPayError(
        supportsBillInquiry
          ? 'Enter a valid positive amount or run a bill inquiry first.'
          : 'Enter a valid positive amount.',
      );
      return;
    }

    paySubmittingRef.current = true;
    setPayError(null);
    setPayBusy('pay');
    try {
      const { payment, isReplay: replayed } = await createPayment({
        customerId: payCustomerId.trim(),
        serviceId: selectedService.id,
        amount: numericAmount,
        idempotencyKey,
        inquiryId: inquiry?.inquiryId ?? null,
        inputs: fieldValues,
      });
      setIsReplay(replayed);
      setSubmittedPayment(await getPaymentById(payment.paymentId));
    } catch (err) {
      setPayError(extractApiError(err));
    } finally {
      paySubmittingRef.current = false;
      setPayBusy(null);
    }
  };

  return (
    <div>
      <h4 className="mb-3">Agent Terminal</h4>

      <div className="card mb-4">
        <div className="card-header bg-white">
          <strong>1. Customer Cash Top-Up</strong>
        </div>
        <div className="card-body">
          {topUpError && <div className="alert alert-danger py-2">{topUpError}</div>}
          {topUpResult && (
            <div className="alert alert-success py-2 small">
              Credited <strong>{formatMoney(topUpResult.amount, topUpResult.currency)}</strong> to
              wallet <code>{topUpResult.walletId}</code> (Ledger Entry{' '}
              <code>{topUpResult.id}</code>).
            </div>
          )}
          <form onSubmit={handleCashTopUp} className="row g-2 align-items-end">
            <div className="col-md-4">
              <label className="form-label small mb-1" htmlFor="agentTopUpCust">
                Customer ID (GUID)
              </label>
              <input
                id="agentTopUpCust"
                type="text"
                className="form-control form-control-sm"
                value={topUpCustomerId}
                onChange={(e) => {
                  setTopUpCustomerId(e.target.value);
                  setTopUpOpId(generateUuid());
                }}
                placeholder="Customer GUID"
                required
              />
            </div>
            <div className="col-md-2">
              <label className="form-label small mb-1" htmlFor="agentTopUpAmt">
                Amount (EGP)
              </label>
              <input
                id="agentTopUpAmt"
                type="number"
                step="0.01"
                min="0.01"
                className="form-control form-control-sm"
                value={topUpAmount}
                onChange={(e) => {
                  setTopUpAmount(e.target.value);
                  setTopUpOpId(generateUuid());
                }}
                required
              />
            </div>
            <div className="col-md-4">
              <label className="form-label small mb-1" htmlFor="agentTopUpReason">
                Reason
              </label>
              <input
                id="agentTopUpReason"
                type="text"
                className="form-control form-control-sm"
                value={topUpReason}
                onChange={(e) => setTopUpReason(e.target.value)}
                required
              />
            </div>
            <div className="col-md-2">
              <button type="submit" className="btn btn-success btn-sm w-100" disabled={topUpBusy}>
                {topUpBusy ? 'Saving...' : 'Top Up Cash'}
              </button>
            </div>
          </form>
        </div>
      </div>

      <div className="card">
        <div className="card-header bg-white">
          <strong>2. Bill Inquiry & Payment on Behalf of Customer</strong>
        </div>
        <div className="card-body">
          {payError && <div className="alert alert-danger py-2">{payError}</div>}
          {validationMsg && <div className="alert alert-success py-2">{validationMsg}</div>}

          <form onSubmit={handleAgentPayment}>
            <div className="row g-3 mb-3">
              <div className="col-md-4">
                <label className="form-label" htmlFor="agentPayCust">
                  Customer ID (GUID)
                </label>
                <input
                  id="agentPayCust"
                  type="text"
                  className="form-control"
                  value={payCustomerId}
                  onChange={(e) => {
                    setPayCustomerId(e.target.value);
                    clearAgentPaymentDraft();
                  }}
                  placeholder="Customer GUID"
                  required
                />
              </div>
              <div className="col-md-4">
                <label className="form-label" htmlFor="agentBiller">
                  Biller
                </label>
                <select
                  id="agentBiller"
                  className="form-select"
                  value={selectedBillerId}
                  onChange={(e) => handleAgentBillerChange(e.target.value)}
                  disabled={payBusy !== null}
                  required
                >
                  <option value="">-- Select biller --</option>
                  {billers.map((b) => (
                    <option key={b.id} value={b.id}>
                      {b.name} ({b.code})
                    </option>
                  ))}
                </select>
              </div>
              <div className="col-md-4">
                <label className="form-label" htmlFor="agentService">
                  Service
                </label>
                <select
                  id="agentService"
                  className="form-select"
                  value={selectedService?.id ?? ''}
                  onChange={(e) => handleAgentServiceChange(e.target.value)}
                  disabled={!selectedBillerId || payBusy !== null}
                  required
                >
                  <option value="">-- Select service --</option>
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
                {fields.length > 0 && (
                  <div className="mb-3">
                    <div className="d-flex justify-content-between align-items-center mb-2">
                      <strong>Required Biller Fields</strong>
                      <button
                        type="button"
                        className="btn btn-outline-secondary btn-sm"
                        onClick={() => void handleValidate()}
                        disabled={payBusy !== null}
                      >
                        Validate Inputs
                      </button>
                    </div>
                    <div className="row g-2">
                      {fields.map((f) => (
                        <div className="col-md-6" key={f.id}>
                          <label className="form-label small mb-1" htmlFor={`af-${f.id}`}>
                            {f.label} <span className="text-muted">({f.validationRule})</span>
                          </label>
                          <input
                            id={`af-${f.id}`}
                            type="text"
                            className="form-control form-control-sm"
                            value={fieldValues[f.label] ?? ''}
                            onChange={(e) => {
                              setFieldValues((prev) => ({ ...prev, [f.label]: e.target.value }));
                              clearAgentPaymentDraft();
                            }}
                            required={f.validationRule.toLowerCase().includes('required')}
                          />
                        </div>
                      ))}
                    </div>
                  </div>
                )}

                <div className="row g-2 align-items-end mb-3">
                  <div className="col-md-3">
                    <label className="form-label" htmlFor="agentAmt">
                      Amount (EGP)
                    </label>
                    <input
                      id="agentAmt"
                      type="number"
                      step="0.01"
                      min="0.01"
                      className="form-control"
                      value={amountInput}
                      onChange={(e) => {
                        setAmountInput(e.target.value);
                        clearAgentPaymentDraft();
                      }}
                      readOnly={Boolean(inquiry)}
                      required
                    />
                  </div>
                  <div className="col-md-9 d-flex flex-wrap gap-2">
                    {supportsBillInquiry && (
                      <button
                        type="button"
                        className="btn btn-outline-primary"
                        onClick={() => void handleInquiry()}
                        disabled={payBusy !== null}
                      >
                        {payBusy === 'inquiry' ? 'Inquiring...' : 'Bill Inquiry'}
                      </button>
                    )}
                    {supportsBillInquiry && inquiry && (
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
                      onClick={() => void handleQuote()}
                      disabled={payBusy !== null}
                    >
                      Fee Quote
                    </button>
                  </div>
                </div>

                {inquiry && (
                  <div className="alert alert-light border small">
                    <strong>Inquiry:</strong> {formatMoney(inquiry.amountDue, inquiry.currency)} +
                    Fee {formatMoney(inquiry.fee, inquiry.currency)} ={' '}
                    <strong>{formatMoney(inquiry.total, inquiry.currency)}</strong> (Expires{' '}
                    {formatUtc(inquiry.expiresAtUtc)})
                  </div>
                )}

                {quote && (
                  <div className="alert alert-light border small">
                    <strong>Quote:</strong> Fee {formatMoney(quote.fee, quote.currency)} | Total{' '}
                    {formatMoney(quote.paymentAmount + quote.fee, quote.currency)}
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
                        className="btn btn-outline-primary"
                        onClick={handleAgentNewPayment}
                        disabled={payBusy !== null}
                      >
                        {submittedPayment.state.toLowerCase() === 'completed'
                          ? 'Pay Another Bill'
                          : 'New Payment'}
                      </button>
                    )}
                    <button
                      type="submit"
                      className="btn btn-primary"
                      disabled={
                        payBusy !== null ||
                        Boolean(submittedPayment) ||
                        submittedPayment?.state.toLowerCase() === 'unknown'
                      }
                    >
                      {payBusy === 'pay' ? 'Submitting...' : 'Submit Customer Payment'}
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
              Idempotent replay: returned original payment result without duplicating charges.
            </div>
          )}
          <PaymentDetailPanel
            payment={submittedPayment}
            onUpdated={(u) => setSubmittedPayment(u)}
          />
        </div>
      )}
    </div>
  );
}
