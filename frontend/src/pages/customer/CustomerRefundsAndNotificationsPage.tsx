import { useCallback, useEffect, useState } from 'react';
import { extractApiError, formatMoney, formatUtc } from '../../api/client';
import { getCustomerNotifications, getCustomerRefundRequests } from '../../api/endpoints';
import type { NotificationResponse, RefundResponse } from '../../api/types';
import { useAuth } from '../../auth/AuthContext';

export function CustomerRefundsAndNotificationsPage() {
  const { user } = useAuth();
  const customerId = user?.userId ?? '';

  const [refunds, setRefunds] = useState<RefundResponse[]>([]);
  const [notifications, setNotifications] = useState<NotificationResponse[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async () => {
    if (!customerId) return;
    setLoading(true);
    setError(null);
    try {
      const [refPage, notifs] = await Promise.all([
        getCustomerRefundRequests(customerId, { page: 1, pageSize: 50 }),
        getCustomerNotifications(customerId),
      ]);
      setRefunds(refPage.items);
      setNotifications(notifs);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setLoading(false);
    }
  }, [customerId]);

  useEffect(() => {
    void load();
  }, [load]);

  return (
    <div>
      <div className="d-flex justify-content-between align-items-center mb-3">
        <h4 className="mb-0">Refund Requests & Notifications</h4>
        <button
          type="button"
          className="btn btn-outline-secondary btn-sm"
          onClick={() => void load()}
          disabled={loading}
        >
          {loading ? 'Refreshing...' : 'Refresh'}
        </button>
      </div>

      {error && <div className="alert alert-danger">{error}</div>}

      <div className="card mb-4">
        <div className="card-header bg-white">
          <strong>My Refund Requests ({refunds.length})</strong>
        </div>
        <div className="table-responsive">
          <table className="table table-sm table-striped mb-0">
            <thead className="table-light">
              <tr>
                <th>Refund ID</th>
                <th>Payment ID</th>
                <th>Amount</th>
                <th>Status</th>
                <th>Reason</th>
                <th>Decided At</th>
              </tr>
            </thead>
            <tbody>
              {refunds.length === 0 ? (
                <tr>
                  <td colSpan={6} className="text-center text-muted py-3">
                    No refund requests submitted yet.
                  </td>
                </tr>
              ) : (
                refunds.map((r) => (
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
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>

      <div className="card">
        <div className="card-header bg-white">
          <strong>My Notifications ({notifications.length})</strong>
        </div>
        <div className="table-responsive">
          <table className="table table-sm table-striped mb-0">
            <thead className="table-light">
              <tr>
                <th>Created</th>
                <th>Channel</th>
                <th>Recipient</th>
                <th>Status</th>
                <th>Retries</th>
                <th>Message</th>
              </tr>
            </thead>
            <tbody>
              {notifications.length === 0 ? (
                <tr>
                  <td colSpan={6} className="text-center text-muted py-3">
                    No notifications recorded yet.
                  </td>
                </tr>
              ) : (
                notifications.map((n) => (
                  <tr key={n.id}>
                    <td className="text-nowrap small">{formatUtc(n.createdAt)}</td>
                    <td>
                      <span className="badge bg-secondary">{n.channel}</span>
                    </td>
                    <td className="small">{n.recipient}</td>
                    <td>
                      <span
                        className={`badge ${
                          n.status.toUpperCase() === 'SENT' ||
                          n.status.toUpperCase() === 'DELIVERED'
                            ? 'bg-success'
                            : n.status.toUpperCase() === 'FAILED'
                              ? 'bg-danger'
                              : 'bg-warning text-dark'
                        }`}
                      >
                        {n.status}
                      </span>
                    </td>
                    <td>{n.retryCount}</td>
                    <td className="small">
                      {n.message}
                      {n.lastError && <div className="text-danger">Error: {n.lastError}</div>}
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>
    </div>
  );
}
