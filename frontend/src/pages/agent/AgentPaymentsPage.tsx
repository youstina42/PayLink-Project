import { useCallback, useEffect, useMemo, useState } from 'react';
import { loadServiceBillerMap, type ServiceBillerInfo } from '../../api/billerLookup';
import { extractApiError, formatMoney, formatUtc } from '../../api/client';
import { getPaymentById, getPayments } from '../../api/endpoints';
import type { PaymentApiResponse } from '../../api/types';
import { PaymentDetailPanel } from '../../components/PaymentDetailPanel';
import { PaymentStatusBadge } from '../../components/PaymentStatusBadge';

export function AgentPaymentsPage() {
  const [items, setItems] = useState<PaymentApiResponse[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [selected, setSelected] = useState<PaymentApiResponse | null>(null);
  const [billerMap, setBillerMap] = useState<Record<string, ServiceBillerInfo>>({});

  useEffect(() => {
    void loadServiceBillerMap().then(setBillerMap);
  }, []);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const res = await getPayments({ page, pageSize: 50 });
      setItems(res.items);
      setTotalCount(res.totalCount);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setLoading(false);
    }
  }, [page]);

  useEffect(() => {
    void load();
  }, [load]);

  // Compute commission totals strictly from COMMISSION ledger rows returned in authorized GET /api/payments responses.
  const pageCommissionStats = useMemo(() => {
    let totalCommission = 0;
    let creditedCount = 0;
    for (const p of items) {
      const commissionRows = p.ledger.filter((l) => l.type.toUpperCase() === 'COMMISSION');
      if (commissionRows.length > 0) {
        creditedCount += 1;
        for (const row of commissionRows) {
          totalCommission += row.amount;
        }
      }
    }
    return { totalCommission, creditedCount };
  }, [items]);

  const handleInspect = async (paymentId: string) => {
    setError(null);
    try {
      setSelected(await getPaymentById(paymentId));
    } catch (err) {
      setError(extractApiError(err));
    }
  };

  return (
    <div>
      <div className="d-flex justify-content-between align-items-center mb-3">
        <h4 className="mb-0">Agent Processed Payments & Commissions</h4>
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

      <div className="row g-3 mb-3">
        <div className="col-md-4">
          <div className="card">
            <div className="card-body py-2">
              <div className="text-muted small">Processed Payments (Total)</div>
              <div className="fs-5 fw-bold">{totalCount}</div>
            </div>
          </div>
        </div>
        <div className="col-md-4">
          <div className="card">
            <div className="card-body py-2">
              <div className="text-muted small">Commissions Shown (Current Page)</div>
              <div className="fs-5 fw-bold text-success">
                {formatMoney(pageCommissionStats.totalCommission)}
              </div>
              <div className="text-muted small">
                From {pageCommissionStats.creditedCount} payment(s) with COMMISSION ledger entries
              </div>
            </div>
          </div>
        </div>
        <div className="col-md-4">
          <div className="card bg-light">
            <div className="card-body py-2 small text-muted">
              <strong>API Scope Note:</strong> Commission values shown here come directly from
              authorized <code>GET /api/payments</code> ledger entries. The backend does not expose
              a separate agent wallet balance endpoint.
            </div>
          </div>
        </div>
      </div>

      <div className="card">
        <div className="table-responsive">
          <table className="table table-sm table-hover mb-0">
            <thead className="table-light">
              <tr>
                <th>Reference</th>
                <th>Biller</th>
                <th>Customer ID</th>
                <th>State</th>
                <th>Amount</th>
                <th>Fee</th>
                <th>Commission Credited</th>
                <th>Created</th>
                <th>Action</th>
              </tr>
            </thead>
            <tbody>
              {items.length === 0 ? (
                <tr>
                  <td colSpan={9} className="text-center text-muted py-3">
                    No payments processed by this agent yet.
                  </td>
                </tr>
              ) : (
                items.map((p) => {
                  const billerInfo = billerMap[p.serviceId];
                  const commSum = p.ledger
                    .filter((l) => l.type.toUpperCase() === 'COMMISSION')
                    .reduce((acc, row) => acc + row.amount, 0);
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
                      <td className="small">
                        <code>{p.customerId}</code>
                      </td>
                      <td>
                        <PaymentStatusBadge state={p.state} />
                      </td>
                      <td>{formatMoney(p.amount)}</td>
                      <td>{formatMoney(p.fee)}</td>
                      <td className={commSum > 0 ? 'text-success fw-semibold' : 'text-muted'}>
                        {commSum > 0 ? formatMoney(commSum) : '-'}
                      </td>
                      <td className="small text-nowrap">{formatUtc(p.createdAtUtc)}</td>
                      <td>
                        <button
                          type="button"
                          className="btn btn-outline-primary btn-sm"
                          onClick={() => void handleInspect(p.paymentId)}
                        >
                          Details
                        </button>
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
          Page {page} of {Math.max(1, Math.ceil(totalCount / 50))}
        </span>
        <button
          type="button"
          className="btn btn-outline-secondary btn-sm"
          disabled={page * 50 >= totalCount}
          onClick={() => setPage((p) => p + 1)}
        >
          Next
        </button>
      </div>

      {selected && (
        <PaymentDetailPanel
          payment={selected}
          billerInfo={billerMap[selected.serviceId]}
          onUpdated={(u) => {
            setSelected(u);
            setItems((prev) => prev.map((it) => (it.paymentId === u.paymentId ? u : it)));
          }}
          onClose={() => setSelected(null)}
        />
      )}
    </div>
  );
}
