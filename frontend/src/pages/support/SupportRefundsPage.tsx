import { useCallback, useEffect, useState } from 'react';
import { extractApiError, formatMoney, formatUtc } from '../../api/client';
import { approveRefund, getStaffRefundRequests, rejectRefund } from '../../api/endpoints';
import type { RefundResponse } from '../../api/types';

export function SupportRefundsPage() {
  const [items, setItems] = useState<RefundResponse[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [page, setPage] = useState(1);
  const [statusFilter, setStatusFilter] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  const [activeRefund, setActiveRefund] = useState<RefundResponse | null>(null);
  const [decisionReason, setDecisionReason] = useState('');
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const res = await getStaffRefundRequests({
        page,
        pageSize: 25,
        status: statusFilter || undefined,
      });
      setItems(res.items);
      setTotalCount(res.totalCount);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setLoading(false);
    }
  }, [page, statusFilter]);

  useEffect(() => {
    void load();
  }, [load]);

  const handleDecision = async (action: 'approve' | 'reject') => {
    if (!activeRefund) return;
    if (!decisionReason.trim()) {
      setError('A decision reason is required.');
      return;
    }

    setError(null);
    setSuccessMsg(null);
    setBusy(true);
    try {
      const res =
        action === 'approve'
          ? await approveRefund(activeRefund.refundRequestId, decisionReason.trim())
          : await rejectRefund(activeRefund.refundRequestId, decisionReason.trim());
      setSuccessMsg(`Refund ${res.refundRequestId} marked ${res.status}.`);
      setActiveRefund(null);
      setDecisionReason('');
      await load();
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div>
      <div className="d-flex justify-content-between align-items-center mb-3">
        <h4 className="mb-0">Refund Requests ({totalCount})</h4>
        <div className="d-flex gap-2">
          <select
            className="form-select form-select-sm"
            style={{ width: 'auto' }}
            value={statusFilter}
            onChange={(e) => {
              setStatusFilter(e.target.value);
              setPage(1);
            }}
          >
            <option value="">All Statuses</option>
            <option value="Pending">Pending</option>
            <option value="Approved">Approved</option>
            <option value="Rejected">Rejected</option>
          </select>
          <button
            type="button"
            className="btn btn-outline-secondary btn-sm"
            onClick={() => void load()}
            disabled={loading}
          >
            Refresh
          </button>
        </div>
      </div>

      {error && <div className="alert alert-danger">{error}</div>}
      {successMsg && <div className="alert alert-success">{successMsg}</div>}

      {activeRefund && (
        <div className="card border-primary mb-3">
          <div className="card-header d-flex justify-content-between align-items-center">
            <strong>
              Review Refund <code>{activeRefund.refundRequestId}</code> (
              {formatMoney(activeRefund.amount)})
            </strong>
            <button
              type="button"
              className="btn-close"
              onClick={() => setActiveRefund(null)}
              aria-label="Close"
            />
          </div>
          <div className="card-body">
            <div className="small mb-2">
              <strong>Payment ID:</strong> <code>{activeRefund.paymentId}</code> |{' '}
              <strong>Customer Reason:</strong> {activeRefund.reason}
            </div>
            <div className="row g-2 align-items-end">
              <div className="col-md-7">
                <label className="form-label small mb-1" htmlFor="refundDecisionReason">
                  Required Staff Decision Reason
                </label>
                <input
                  id="refundDecisionReason"
                  type="text"
                  className="form-control form-control-sm"
                  value={decisionReason}
                  onChange={(e) => setDecisionReason(e.target.value)}
                  placeholder="Provide audit reason for approval or rejection"
                />
              </div>
              <div className="col-md-5 d-flex gap-2">
                <button
                  type="button"
                  className="btn btn-success btn-sm"
                  disabled={busy}
                  onClick={() => void handleDecision('approve')}
                >
                  Approve Refund
                </button>
                <button
                  type="button"
                  className="btn btn-danger btn-sm"
                  disabled={busy}
                  onClick={() => void handleDecision('reject')}
                >
                  Reject Refund
                </button>
              </div>
            </div>
          </div>
        </div>
      )}

      <div className="card">
        <div className="table-responsive">
          <table className="table table-sm table-hover mb-0">
            <thead className="table-light">
              <tr>
                <th>Refund ID</th>
                <th>Payment ID</th>
                <th>Amount</th>
                <th>Status</th>
                <th>Reason</th>
                <th>Decided At</th>
                <th>Action</th>
              </tr>
            </thead>
            <tbody>
              {items.length === 0 ? (
                <tr>
                  <td colSpan={7} className="text-center text-muted py-3">
                    No refund requests found.
                  </td>
                </tr>
              ) : (
                items.map((r) => (
                  <tr key={r.refundRequestId}>
                    <td className="small">
                      <code>{r.refundRequestId}</code>
                    </td>
                    <td className="small">
                      <code>{r.paymentId}</code>
                    </td>
                    <td>{formatMoney(r.amount)}</td>
                    <td>
                      <span
                        className={`badge ${
                          r.status === 'Approved'
                            ? 'bg-success'
                            : r.status === 'Rejected'
                              ? 'bg-danger'
                              : 'bg-warning text-dark'
                        }`}
                      >
                        {r.status}
                      </span>
                    </td>
                    <td className="small">{r.reason}</td>
                    <td className="small">{formatUtc(r.decidedAt)}</td>
                    <td>
                      {r.status === 'Pending' ? (
                        <button
                          type="button"
                          className="btn btn-outline-primary btn-sm"
                          onClick={() => {
                            setActiveRefund(r);
                            setDecisionReason('');
                          }}
                        >
                          Decide
                        </button>
                      ) : (
                        <span className="text-muted small">Decided</span>
                      )}
                    </td>
                  </tr>
                ))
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
          Page {page} of {Math.max(1, Math.ceil(totalCount / 25))}
        </span>
        <button
          type="button"
          className="btn btn-outline-secondary btn-sm"
          disabled={page * 25 >= totalCount}
          onClick={() => setPage((p) => p + 1)}
        >
          Next
        </button>
      </div>
    </div>
  );
}
