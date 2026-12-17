import React, { useCallback, useEffect, useState } from 'react';
import { extractApiError, formatMoney, formatUtc } from '../../api/client';
import {
  blockCustomerAccount,
  getWalletBalance,
  listCustomersAdmin,
  unblockCustomerAccount,
  upgradeCustomerVerification,
} from '../../api/endpoints';
import type { CustomerInformationResponse, WalletBalanceResponse } from '../../api/types';

export function SupportCustomersPage() {
  const [customers, setCustomers] = useState<CustomerInformationResponse[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [page, setPage] = useState(1);
  const [search, setSearch] = useState('');
  const [levelFilter, setLevelFilter] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  const [selected, setSelected] = useState<CustomerInformationResponse | null>(null);
  const [selectedWallet, setSelectedWallet] = useState<WalletBalanceResponse | null>(null);

  const [actionReason, setActionReason] = useState('');
  const [blockExpiresAt, setBlockExpiresAt] = useState('');
  const [actionBusy, setActionBusy] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const res = await listCustomersAdmin({
        page,
        pageSize: 25,
        search: search.trim() || undefined,
        verificationLevel: levelFilter || undefined,
      });
      setCustomers(res.items);
      setTotalCount(res.totalCount);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setLoading(false);
    }
  }, [page, search, levelFilter]);

  useEffect(() => {
    void load();
  }, [load]);

  const handleSelectCustomer = async (c: CustomerInformationResponse) => {
    setSelected(c);
    setSelectedWallet(null);
    setActionReason('');
    setBlockExpiresAt('');
    setError(null);
    try {
      setSelectedWallet(await getWalletBalance(c.customerId));
    } catch (err) {
      setError(extractApiError(err));
    }
  };

  const handleSearchSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    setPage(1);
    void load();
  };

  const runAction = async (kind: 'block' | 'unblock' | 'upgrade') => {
    if (!selected) return;
    if (!actionReason.trim()) {
      setError('An audit reason is required for this operation.');
      return;
    }

    setError(null);
    setSuccessMsg(null);
    setActionBusy(true);
    try {
      if (kind === 'block') {
        const expiresIso = blockExpiresAt ? new Date(blockExpiresAt).toISOString() : null;
        const res = await blockCustomerAccount(selected.customerId, actionReason.trim(), expiresIso);
        setSuccessMsg(`Customer account blocked (isBlocked=${String(res.isBlocked)}).`);
      } else if (kind === 'unblock') {
        const res = await unblockCustomerAccount(selected.customerId, actionReason.trim());
        setSuccessMsg(`Customer account unblocked (isBlocked=${String(res.isBlocked)}).`);
      } else {
        const updated = await upgradeCustomerVerification(selected.customerId, actionReason.trim());
        setSelected(updated);
        setSuccessMsg(`Customer upgraded to ${updated.verificationLevel}.`);
      }
      setActionReason('');
      setBlockExpiresAt('');
      await load();
      // Refresh selected row state
      const refreshed = await listCustomersAdmin({ page, pageSize: 25, search: search.trim() || undefined, verificationLevel: levelFilter || undefined });
      const found = refreshed.items.find((x) => x.customerId === selected.customerId);
      if (found) setSelected(found);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setActionBusy(false);
    }
  };

  return (
    <div>
      <h4 className="mb-3">Customer Management ({totalCount})</h4>

      {error && <div className="alert alert-danger">{error}</div>}
      {successMsg && <div className="alert alert-success">{successMsg}</div>}

      <form onSubmit={handleSearchSubmit} className="row g-2 mb-3">
        <div className="col-md-5">
          <input
            type="text"
            className="form-control form-control-sm"
            placeholder="Search by name, email, or mobile..."
            value={search}
            onChange={(e) => setSearch(e.target.value)}
          />
        </div>
        <div className="col-md-3">
          <select
            className="form-select form-select-sm"
            value={levelFilter}
            onChange={(e) => {
              setLevelFilter(e.target.value);
              setPage(1);
            }}
          >
            <option value="">All Verification Levels</option>
            <option value="Basic">Basic</option>
            <option value="Verified">Verified</option>
          </select>
        </div>
        <div className="col-md-2">
          <button type="submit" className="btn btn-primary btn-sm w-100" disabled={loading}>
            Search
          </button>
        </div>
      </form>

      <div className="card">
        <div className="table-responsive">
          <table className="table table-sm table-hover mb-0">
            <thead className="table-light">
              <tr>
                <th>Name</th>
                <th>Customer ID</th>
                <th>Mobile</th>
                <th>Email</th>
                <th>Level</th>
                <th>Status</th>
                <th>Action</th>
              </tr>
            </thead>
            <tbody>
              {customers.length === 0 ? (
                <tr>
                  <td colSpan={7} className="text-center text-muted py-3">
                    No customers found.
                  </td>
                </tr>
              ) : (
                customers.map((c) => (
                  <tr key={c.customerId}>
                    <td>{c.name}</td>
                    <td className="small">
                      <code>{c.customerId}</code>
                    </td>
                    <td className="small">{c.mobileNumber ?? '-'}</td>
                    <td className="small">{c.emailAddress ?? '-'}</td>
                    <td>
                      <span className="badge bg-info text-dark">{c.verificationLevel}</span>
                    </td>
                    <td>
                      <span className={`badge ${c.isBlocked ? 'bg-danger' : 'bg-success'}`}>
                        {c.isBlocked ? 'Blocked' : 'Active'}
                      </span>
                    </td>
                    <td>
                      <button
                        type="button"
                        className="btn btn-outline-primary btn-sm"
                        onClick={() => void handleSelectCustomer(c)}
                      >
                        Manage
                      </button>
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

      {selected && (
        <div className="card border-primary mt-3">
          <div className="card-header d-flex justify-content-between align-items-center">
            <strong>Manage Customer: {selected.name}</strong>
            <button
              type="button"
              className="btn btn-sm btn-outline-secondary"
              onClick={() => setSelected(null)}
            >
              Close
            </button>
          </div>
          <div className="card-body">
            <div className="row g-2 small mb-3">
              <div className="col-md-4">
                <strong>Customer ID:</strong> <code>{selected.customerId}</code>
              </div>
              <div className="col-md-4">
                <strong>Verification:</strong> {selected.verificationLevel} |{' '}
                <strong>Blocked:</strong> {selected.isBlocked ? 'Yes' : 'No'}
              </div>
              <div className="col-md-4">
                <strong>Registered:</strong> {formatUtc(selected.registeredAt)}
              </div>
              <div className="col-md-6">
                <strong>Available Balance:</strong>{' '}
                {selectedWallet
                  ? formatMoney(selectedWallet.availableBalance, selectedWallet.currency)
                  : '-'}
              </div>
              <div className="col-md-6">
                <strong>Held Balance:</strong>{' '}
                {selectedWallet
                  ? formatMoney(selectedWallet.heldBalance, selectedWallet.currency)
                  : '-'}
              </div>
            </div>

            <div className="row g-2 align-items-end">
              <div className="col-md-5">
                <label className="form-label small mb-1" htmlFor="custReason">
                  Required Audit Reason
                </label>
                <input
                  id="custReason"
                  type="text"
                  className="form-control form-control-sm"
                  placeholder="Enter reason for block/unblock/upgrade"
                  value={actionReason}
                  onChange={(e) => setActionReason(e.target.value)}
                />
              </div>
              <div className="col-md-3">
                <label className="form-label small mb-1" htmlFor="blockExp">
                  Block Expires (optional, local time)
                </label>
                <input
                  id="blockExp"
                  type="datetime-local"
                  className="form-control form-control-sm"
                  value={blockExpiresAt}
                  onChange={(e) => setBlockExpiresAt(e.target.value)}
                />
              </div>
              <div className="col-md-4 d-flex flex-wrap gap-2">
                {!selected.isBlocked ? (
                  <button
                    type="button"
                    className="btn btn-danger btn-sm"
                    disabled={actionBusy}
                    onClick={() => void runAction('block')}
                  >
                    Block Account
                  </button>
                ) : (
                  <button
                    type="button"
                    className="btn btn-success btn-sm"
                    disabled={actionBusy}
                    onClick={() => void runAction('unblock')}
                  >
                    Unblock Account
                  </button>
                )}
                {selected.verificationLevel !== 'Verified' && (
                  <button
                    type="button"
                    className="btn btn-primary btn-sm"
                    disabled={actionBusy}
                    onClick={() => void runAction('upgrade')}
                  >
                    Upgrade to Verified
                  </button>
                )}
              </div>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
