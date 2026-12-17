import React, { useCallback, useEffect, useState } from 'react';
import { loadServiceBillerMap, type ServiceBillerInfo } from '../../api/billerLookup';
import { extractApiError, formatMoney, formatUtc } from '../../api/client';
import { getPaymentById, getPayments, requestRefund } from '../../api/endpoints';
import type { PaymentApiResponse } from '../../api/types';
import { useAuth } from '../../auth/AuthContext';
import { PaymentDetailPanel } from '../../components/PaymentDetailPanel';
import { PaymentStatusBadge } from '../../components/PaymentStatusBadge';

const PAYMENT_STATES = [
  '',
  'Initiated',
  'FundsHeld',
  'SentToBiller',
  'Completed',
  'Failed',
  'Refunded',
  'Rejected',
  'Unknown',
];

export function CustomerPaymentsPage() {
  const { user } = useAuth();
  const customerId = user?.userId ?? '';

  const [items, setItems] = useState<PaymentApiResponse[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [page, setPage] = useState(1);
  const [stateFilter, setStateFilter] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  const [selected, setSelected] = useState<PaymentApiResponse | null>(null);
  const [billerMap, setBillerMap] = useState<Record<string, ServiceBillerInfo>>({});

  useEffect(() => {
    void loadServiceBillerMap().then(setBillerMap);
  }, []);

  // Refund request form state
  const [refundPaymentId, setRefundPaymentId] = useState<string | null>(null);
  const [refundReason, setRefundReason] = useState('');
  const [submittingRefund, setSubmittingRefund] = useState(false);

  const loadPayments = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const res = await getPayments({
        page,
        pageSize: 20,
        state: stateFilter || undefined,
      });
      setItems(res.items);
      setTotalCount(res.totalCount);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setLoading(false);
    }
  }, [page, stateFilter]);

  useEffect(() => {
    void loadPayments();
  }, [loadPayments]);

  const handleInspect = async (paymentId: string) => {
    setError(null);
    try {
      const full = await getPaymentById(paymentId);
      setSelected(full);
    } catch (err) {
      setError(extractApiError(err));
    }
  };

  const handleRefundSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!refundPaymentId || !refundReason.trim()) return;
    setError(null);
    setSuccessMsg(null);
    setSubmittingRefund(true);
    try {
      const res = await requestRefund(customerId, refundPaymentId, refundReason.trim());
      setSuccessMsg(`Refund request ${res.refundRequestId} created (${res.status}).`);
      setRefundPaymentId(null);
      setRefundReason('');
      await loadPayments();
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setSubmittingRefund(false);
    }
  };

  return (
    <div>
      <div className="d-flex justify-content-between align-items-center flex-wrap gap-2 mb-3">
        <h4 className="mb-0">My Payments ({totalCount})</h4>
        <div className="d-flex gap-2">
          <select
            className="form-select form-select-sm"
            style={{ width: 'auto' }}
            value={stateFilter}
            onChange={(e) => {
              setStateFilter(e.target.value);
              setPage(1);
            }}
          >
            {PAYMENT_STATES.map((s) => (
              <option key={s || 'ALL'} value={s}>
                {s || 'All States'}
              </option>
            ))}
          </select>
          <button
            type="button"
            className="btn btn-outline-secondary btn-sm"
            onClick={() => void loadPayments()}
            disabled={loading}
          >
            {loading ? 'Loading...' : 'Refresh'}
          </button>
        </div>
      </div>

      {error && <div className="alert alert-danger">{error}</div>}
      {successMsg && <div className="alert alert-success">{successMsg}</div>}

      {refundPaymentId && (
        <div className="card border-warning mb-3">
          <div className="card-header bg-warning-subtle py-2 d-flex justify-content-between">
            <strong>Request Refund for Payment {refundPaymentId}</strong>
            <button
              type="button"
              className="btn-close"
              onClick={() => setRefundPaymentId(null)}
              aria-label="Close"
            />
          </div>
          <div className="card-body">
            <form onSubmit={handleRefundSubmit} className="d-flex gap-2">
              <input
                type="text"
                className="form-control form-control-sm"
                placeholder="Reason for requesting refund"
                value={refundReason}
                onChange={(e) => setRefundReason(e.target.value)}
                required
              />
              <button
                type="submit"
                className="btn btn-warning btn-sm text-nowrap"
                disabled={submittingRefund}
              >
                {submittingRefund ? 'Submitting...' : 'Submit Refund Request'}
              </button>
            </form>
          </div>
        </div>
      )}

      <div className="card">
        <div className="table-responsive">
          <table className="table table-sm table-hover mb-0">
            <thead className="table-light">
              <tr>
                <th>Reference</th>
                <th>Biller</th>
                <th>State</th>
                <th>Amount</th>
                <th>Fee</th>
                <th>Total</th>
                <th>Created</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              {items.length === 0 ? (
                <tr>
                  <td colSpan={8} className="text-center text-muted py-3">
                    No payments found.
                  </td>
                </tr>
              ) : (
                items.map((p) => {
                  const billerInfo = billerMap[p.serviceId];
                  return (
                    <tr key={p.paymentId}>
                      <td>
                        <code>{p.reference}</code>
                      </td>
                      <td className="small">
                        {billerInfo ? (
                          <>
                            <div className="fw-semibold">{billerInfo.billerName}</div>
                            <div className="text-muted">{billerInfo.serviceName}</div>
                          </>
                        ) : (
                          <span className="text-muted">-</span>
                        )}
                      </td>
                      <td>
                        <PaymentStatusBadge state={p.state} />
                      </td>
                      <td>{formatMoney(p.amount)}</td>
                      <td>{formatMoney(p.fee)}</td>
                      <td>{formatMoney(p.total)}</td>
                      <td className="text-nowrap small">{formatUtc(p.createdAtUtc)}</td>
                      <td className="text-nowrap">
                        <button
                          type="button"
                          className="btn btn-outline-primary btn-sm me-1"
                          onClick={() => void handleInspect(p.paymentId)}
                        >
                          Details
                        </button>
                        {p.state === 'Completed' && (
                          <button
                            type="button"
                            className="btn btn-outline-warning btn-sm"
                            onClick={() => {
                              setRefundPaymentId(p.paymentId);
                              setRefundReason('');
                            }}
                          >
                            Request Refund
                          </button>
                        )}
                      </td>
                    </tr>
                  );
                })
              )}
            </tbody>
          </table>
        </div>
      </div>

      <div className="d-flex justify-content-between align-items-center mt-2">
        <button
          type="button"
          className="btn btn-outline-secondary btn-sm"
          disabled={page <= 1}
          onClick={() => setPage((p) => Math.max(1, p - 1))}
        >
          Previous
        </button>
        <span className="small text-muted">
          Page {page} of {Math.max(1, Math.ceil(totalCount / 20))}
        </span>
        <button
          type="button"
          className="btn btn-outline-secondary btn-sm"
          disabled={page * 20 >= totalCount}
          onClick={() => setPage((p) => p + 1)}
        >
          Next
        </button>
      </div>

      {selected && (
        <PaymentDetailPanel
          payment={selected}
          billerInfo={billerMap[selected.serviceId]}
          onUpdated={(updated) => {
            setSelected(updated);
            setItems((prev) =>
              prev.map((item) => (item.paymentId === updated.paymentId ? updated : item)),
            );
          }}
          onClose={() => setSelected(null)}
        />
      )}
    </div>
  );
}
