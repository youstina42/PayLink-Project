import React, { useCallback, useEffect, useState } from 'react';
import { loadServiceBillerMap, type ServiceBillerInfo } from '../../api/billerLookup';
import { extractApiError, formatMoney, formatUtc } from '../../api/client';
import { getPaymentById, getPaymentByReference, getPayments } from '../../api/endpoints';
import type { PaymentApiResponse } from '../../api/types';
import { PaymentDetailPanel } from '../../components/PaymentDetailPanel';
import { PaymentStatusBadge } from '../../components/PaymentStatusBadge';

const STATES = [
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

export function SupportPaymentsPage() {
  const [referenceQuery, setReferenceQuery] = useState('');
  const [customerIdFilter, setCustomerIdFilter] = useState('');
  const [stateFilter, setStateFilter] = useState('');
  const [page, setPage] = useState(1);

  const [items, setItems] = useState<PaymentApiResponse[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [selected, setSelected] = useState<PaymentApiResponse | null>(null);
  const [billerMap, setBillerMap] = useState<Record<string, ServiceBillerInfo>>({});
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    void loadServiceBillerMap().then(setBillerMap);
  }, []);

  const loadList = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const res = await getPayments({
        page,
        pageSize: 25,
        state: stateFilter || undefined,
        customerId: customerIdFilter.trim() || undefined,
      });
      setItems(res.items);
      setTotalCount(res.totalCount);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setLoading(false);
    }
  }, [page, stateFilter, customerIdFilter]);

  useEffect(() => {
    void loadList();
  }, [loadList]);

  const handleLookupByRef = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!referenceQuery.trim()) return;
    setError(null);
    try {
      const found = await getPaymentByReference(referenceQuery.trim());
      setSelected(found);
    } catch (err) {
      setError(extractApiError(err));
    }
  };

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
      <h4 className="mb-3">Payments Investigation ({totalCount})</h4>

      {error && <div className="alert alert-danger">{error}</div>}

      <div className="card mb-3">
        <div className="card-body py-2">
          <form onSubmit={handleLookupByRef} className="row g-2 align-items-center">
            <div className="col-md-5">
              <input
                type="text"
                className="form-control form-control-sm"
                placeholder="Search exact payment reference (e.g. PAY-...)"
                value={referenceQuery}
                onChange={(e) => setReferenceQuery(e.target.value)}
              />
            </div>
            <div className="col-md-2">
              <button type="submit" className="btn btn-primary btn-sm w-100">
                Lookup Reference
              </button>
            </div>
          </form>
        </div>
      </div>

      <div className="row g-2 mb-3">
        <div className="col-md-4">
          <input
            type="text"
            className="form-control form-control-sm"
            placeholder="Filter by Customer ID (GUID)"
            value={customerIdFilter}
            onChange={(e) => {
              setCustomerIdFilter(e.target.value);
              setPage(1);
            }}
          />
        </div>
        <div className="col-md-3">
          <select
            className="form-select form-select-sm"
            value={stateFilter}
            onChange={(e) => {
              setStateFilter(e.target.value);
              setPage(1);
            }}
          >
            {STATES.map((s) => (
              <option key={s || 'ALL'} value={s}>
                {s || 'All States'}
              </option>
            ))}
          </select>
        </div>
        <div className="col-md-2">
          <button
            type="button"
            className="btn btn-outline-secondary btn-sm w-100"
            onClick={() => void loadList()}
            disabled={loading}
          >
            Refresh List
          </button>
        </div>
      </div>

      <div className="card">
        <div className="table-responsive">
          <table className="table table-sm table-hover mb-0">
            <thead className="table-light">
              <tr>
                <th>Reference</th>
                <th>Biller</th>
                <th>State</th>
                <th>Customer ID</th>
                <th>Amount</th>
                <th>Fee</th>
                <th>Total</th>
                <th>Created</th>
                <th>Action</th>
              </tr>
            </thead>
            <tbody>
              {items.length === 0 ? (
                <tr>
                  <td colSpan={9} className="text-center text-muted py-3">
                    No payments match the filter.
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
                      <td className="small">
                        <code>{p.customerId}</code>
                      </td>
                      <td>{formatMoney(p.amount)}</td>
                      <td>{formatMoney(p.fee)}</td>
                      <td>{formatMoney(p.total)}</td>
                      <td className="small text-nowrap">{formatUtc(p.createdAtUtc)}</td>
                      <td>
                        <button
                          type="button"
                          className="btn btn-outline-primary btn-sm"
                          onClick={() => void handleInspect(p.paymentId)}
                        >
                          Inspect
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
