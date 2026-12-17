import { useEffect, useState } from 'react';
import type { ServiceBillerInfo } from '../api/billerLookup';
import { extractApiError, formatMoney, formatUtc } from '../api/client';
import { getPaymentById } from '../api/endpoints';
import type { PaymentApiResponse } from '../api/types';
import { PaymentStateGuidance, PaymentStatusBadge } from './PaymentStatusBadge';

interface PaymentDetailPanelProps {
  payment: PaymentApiResponse;
  billerInfo?: ServiceBillerInfo;
  onUpdated?: (payment: PaymentApiResponse) => void;
  onClose?: () => void;
}

const POLLABLE_STATES = new Set(['initiated', 'fundsheld', 'senttobiller', 'unknown']);

export function PaymentDetailPanel({
  payment,
  billerInfo,
  onUpdated,
  onClose,
}: PaymentDetailPanelProps) {
  const [current, setCurrent] = useState<PaymentApiResponse>(payment);
  const [refreshing, setRefreshing] = useState(false);
  const [autoPoll, setAutoPoll] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setCurrent(payment);
    setError(null);
  }, [payment]);

  const refresh = async () => {
    setRefreshing(true);
    setError(null);
    try {
      const latest = await getPaymentById(current.paymentId);
      setCurrent(latest);
      onUpdated?.(latest);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setRefreshing(false);
    }
  };

  useEffect(() => {
    if (!autoPoll) return;
    if (!POLLABLE_STATES.has(current.state.toLowerCase())) {
      setAutoPoll(false);
      return;
    }

    const timer = window.setInterval(() => {
      void getPaymentById(current.paymentId)
        .then((latest) => {
          setCurrent(latest);
          onUpdated?.(latest);
          if (!POLLABLE_STATES.has(latest.state.toLowerCase())) {
            setAutoPoll(false);
          }
        })
        .catch((err: unknown) => {
          setError(extractApiError(err));
        });
    }, 5000);

    return () => window.clearInterval(timer);
  }, [autoPoll, current.paymentId, current.state, onUpdated]);

  const isPollable = POLLABLE_STATES.has(current.state.toLowerCase());

  return (
    <div className="card border-primary mt-3">
      <div className="card-header d-flex justify-content-between align-items-center flex-wrap gap-2">
        <div>
          <strong>Payment Details:</strong> <code>{current.reference}</code>{' '}
          <PaymentStatusBadge state={current.state} />
        </div>
        <div className="d-flex align-items-center gap-2">
          {isPollable && (
            <div className="form-check form-switch mb-0 me-2">
              <input
                className="form-check-input"
                type="checkbox"
                id={`poll-${current.paymentId}`}
                checked={autoPoll}
                onChange={(e) => setAutoPoll(e.target.checked)}
              />
              <label className="form-check-label small" htmlFor={`poll-${current.paymentId}`}>
                Auto-refresh (5s)
              </label>
            </div>
          )}
          <button
            type="button"
            className="btn btn-sm btn-outline-primary"
            onClick={() => void refresh()}
            disabled={refreshing}
          >
            {refreshing ? 'Refreshing...' : 'Refresh Status'}
          </button>
          {onClose && (
            <button type="button" className="btn btn-sm btn-outline-secondary" onClick={onClose}>
              Close
            </button>
          )}
        </div>
      </div>

      <div className="card-body">
        {error && <div className="alert alert-danger py-2">{error}</div>}
        <PaymentStateGuidance state={current.state} />

        <div className="row g-2 mt-2 small">
          <div className="col-md-4">
            <strong>Payment ID:</strong>
            <div className="text-break">
              <code>{current.paymentId}</code>
            </div>
          </div>
          <div className="col-md-4">
            <strong>Customer ID:</strong>
            <div className="text-break">
              <code>{current.customerId}</code>
            </div>
          </div>
          <div className="col-md-4">
            <strong>Agent ID:</strong>
            <div className="text-break">
              <code>{current.agentId ?? '-'}</code>
            </div>
          </div>
          <div className="col-md-3">
            <strong>Amount:</strong> {formatMoney(current.amount)}
          </div>
          <div className="col-md-3">
            <strong>Fee:</strong> {formatMoney(current.fee)}
          </div>
          <div className="col-md-3">
            <strong>Total:</strong> {formatMoney(current.total)}
          </div>
          <div className="col-md-3">
            <strong>Provider Ref:</strong> {current.providerReference ?? '-'}
          </div>
          <div className="col-md-4">
            <strong>Biller / Service:</strong>{' '}
            {billerInfo ? (
              <span>
                {billerInfo.billerName}{' '}
                <span className="text-muted">({billerInfo.serviceName})</span>
              </span>
            ) : (
              <code>{current.serviceId}</code>
            )}
          </div>
          <div className="col-md-4">
            <strong>Created:</strong> {formatUtc(current.createdAtUtc)}
          </div>
          <div className="col-md-4">
            <strong>Updated:</strong> {formatUtc(current.updatedAtUtc)}
          </div>
        </div>

        <h6 className="mt-4">State Transition History</h6>
        {current.history.length === 0 ? (
          <p className="text-muted small">No state history events recorded.</p>
        ) : (
          <div className="table-responsive">
            <table className="table table-sm table-bordered mb-0">
              <thead className="table-light">
                <tr>
                  <th>Time</th>
                  <th>From</th>
                  <th>To</th>
                  <th>Error Code</th>
                  <th>Biller Response</th>
                </tr>
              </thead>
              <tbody>
                {current.history.map((item, idx) => (
                  <tr key={`${item.atUtc}-${idx}`}>
                    <td className="text-nowrap">{formatUtc(item.atUtc)}</td>
                    <td>{item.fromState || '-'}</td>
                    <td>
                      <PaymentStatusBadge state={item.toState} />
                    </td>
                    <td>{item.errorCode ?? '-'}</td>
                    <td className="small text-break">{item.billerResponse ?? '-'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        <h6 className="mt-4">Related Ledger Entries</h6>
        {current.ledger.length === 0 ? (
          <p className="text-muted small mb-0">No ledger entries recorded for this payment.</p>
        ) : (
          <div className="table-responsive">
            <table className="table table-sm table-bordered mb-0">
              <thead className="table-light">
                <tr>
                  <th>Time</th>
                  <th>Type</th>
                  <th>Amount</th>
                  <th>Reason</th>
                </tr>
              </thead>
              <tbody>
                {current.ledger.map((entry, idx) => (
                  <tr key={`${entry.atUtc}-${entry.type}-${idx}`}>
                    <td className="text-nowrap">{formatUtc(entry.atUtc)}</td>
                    <td>
                      <code>{entry.type}</code>
                    </td>
                    <td>{formatMoney(entry.amount, entry.currency)}</td>
                    <td className="small">{entry.reason}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );
}
