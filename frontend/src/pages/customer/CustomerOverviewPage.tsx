import React, { useCallback, useEffect, useState } from 'react';
import { extractApiError, formatMoney, formatUtc, generateUuid } from '../../api/client';
import {
  getCustomer,
  getWalletBalance,
  getWalletTransactions,
  simulatedCardTopUp,
  updateCustomerEmailAddress,
  updateCustomerMobileNumber,
} from '../../api/endpoints';
import type {
  CustomerInformationResponse,
  WalletBalanceResponse,
  WalletTransactionResponse,
} from '../../api/types';
import { useAuth } from '../../auth/AuthContext';

export function CustomerOverviewPage() {
  const { user, refreshUser } = useAuth();
  const customerId = user?.userId ?? '';

  const [profile, setProfile] = useState<CustomerInformationResponse | null>(null);
  const [wallet, setWallet] = useState<WalletBalanceResponse | null>(null);
  const [transactions, setTransactions] = useState<WalletTransactionResponse[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  // Profile update inputs
  const [mobileInput, setMobileInput] = useState('');
  const [emailInput, setEmailInput] = useState('');
  const [savingProfile, setSavingProfile] = useState(false);

  // Simulated card top-up inputs
  const [topUpAmount, setTopUpAmount] = useState('250');
  const [topUpReason, setTopUpReason] = useState('Manual demo card top-up');
  const [topUpOpId, setTopUpOpId] = useState<string>(() => generateUuid());
  const [topUpBusy, setTopUpBusy] = useState(false);
  const [topUpNotice, setTopUpNotice] = useState<string | null>(null);

  const loadAll = useCallback(async () => {
    if (!customerId) return;
    setLoading(true);
    setError(null);
    try {
      const [cust, bal, txns] = await Promise.all([
        getCustomer(customerId),
        getWalletBalance(customerId),
        getWalletTransactions(customerId),
      ]);
      setProfile(cust);
      setWallet(bal);
      setTransactions(txns);
      setMobileInput(cust.mobileNumber ?? '');
      setEmailInput(cust.emailAddress ?? '');
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setLoading(false);
    }
  }, [customerId]);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  const handleMobileUpdate = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    setSuccessMsg(null);
    setSavingProfile(true);
    try {
      await updateCustomerMobileNumber(customerId, mobileInput.trim());
      setSuccessMsg('Mobile number updated.');
      await Promise.all([loadAll(), refreshUser()]);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setSavingProfile(false);
    }
  };

  const handleEmailUpdate = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    setSuccessMsg(null);
    setSavingProfile(true);
    try {
      await updateCustomerEmailAddress(customerId, emailInput.trim() || null);
      setSuccessMsg('Email address updated.');
      await Promise.all([loadAll(), refreshUser()]);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setSavingProfile(false);
    }
  };

  const handleSimulatedTopUp = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    setSuccessMsg(null);
    setTopUpNotice(null);

    const amount = Number(topUpAmount);
    if (!Number.isFinite(amount) || amount <= 0) {
      setError('Top-up amount must be a positive number.');
      return;
    }

    setTopUpBusy(true);
    try {
      const res = await simulatedCardTopUp(customerId, {
        amount,
        currency: 'EGP',
        reason: topUpReason.trim() || 'Simulated card top-up',
        operationId: topUpOpId,
      });
      setTopUpNotice(res.notice);
      setSuccessMsg(`Wallet topped up by ${formatMoney(res.transaction.amount, res.transaction.currency)}.`);
      setTopUpOpId(generateUuid());
      await loadAll();
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setTopUpBusy(false);
    }
  };

  return (
    <div>
      <div className="d-flex justify-content-between align-items-center mb-3">
        <h4 className="mb-0">Wallet & Profile</h4>
        <button
          type="button"
          className="btn btn-outline-secondary btn-sm"
          onClick={() => void loadAll()}
          disabled={loading}
        >
          {loading ? 'Refreshing...' : 'Refresh'}
        </button>
      </div>

      {error && <div className="alert alert-danger">{error}</div>}
      {successMsg && <div className="alert alert-success">{successMsg}</div>}
      {topUpNotice && <div className="alert alert-info py-2 small">{topUpNotice}</div>}

      <div className="row g-3 mb-4">
        <div className="col-md-4">
          <div className="card h-100">
            <div className="card-body">
              <div className="text-muted small">Available Wallet Balance</div>
              <div className="fs-4 fw-bold text-success">
                {wallet ? formatMoney(wallet.availableBalance, wallet.currency) : '-'}
              </div>
              <div className="text-muted small mt-2">
                Held Balance:{' '}
                <strong>{wallet ? formatMoney(wallet.heldBalance, wallet.currency) : '-'}</strong>
              </div>
              {wallet && (
                <div className="text-muted small mt-1">
                  Wallet ID: <code>{wallet.walletId}</code>
                </div>
              )}
            </div>
          </div>
        </div>

        <div className="col-md-4">
          <div className="card h-100">
            <div className="card-body">
              <div className="text-muted small">Account Information</div>
              {profile ? (
                <div className="small mt-1">
                  <div>
                    <strong>Name:</strong> {profile.name}
                  </div>
                  <div>
                    <strong>Customer ID:</strong> <code>{profile.customerId}</code>
                  </div>
                  <div>
                    <strong>Verification:</strong>{' '}
                    <span className="badge bg-info text-dark">{profile.verificationLevel}</span>
                  </div>
                  <div>
                    <strong>Status:</strong>{' '}
                    <span className={`badge ${profile.isBlocked ? 'bg-danger' : 'bg-success'}`}>
                      {profile.isBlocked ? 'Blocked' : 'Active'}
                    </span>
                  </div>
                  <div>
                    <strong>Registered:</strong> {formatUtc(profile.registeredAt)}
                  </div>
                </div>
              ) : (
                <p className="text-muted small mb-0">Loading profile...</p>
              )}
            </div>
          </div>
        </div>

        <div className="col-md-4">
          <div className="card h-100">
            <div className="card-header bg-white py-2">
              <strong className="small">Simulated Card Top-Up (Development Only)</strong>
            </div>
            <div className="card-body">
              <form onSubmit={handleSimulatedTopUp}>
                <div className="mb-2">
                  <label className="form-label small mb-1" htmlFor="topUpAmount">
                    Amount (EGP)
                  </label>
                  <input
                    id="topUpAmount"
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
                <div className="mb-2">
                  <label className="form-label small mb-1" htmlFor="topUpReason">
                    Reason
                  </label>
                  <input
                    id="topUpReason"
                    type="text"
                    className="form-control form-control-sm"
                    value={topUpReason}
                    onChange={(e) => setTopUpReason(e.target.value)}
                    required
                  />
                </div>
                <div className="small text-muted mb-2">
                  Op ID: <code>{topUpOpId.slice(0, 8)}...</code>
                </div>
                <button
                  type="submit"
                  className="btn btn-success btn-sm w-100"
                  disabled={topUpBusy}
                >
                  {topUpBusy ? 'Processing...' : 'Top Up Wallet (Simulated)'}
                </button>
              </form>
            </div>
          </div>
        </div>
      </div>

      <div className="row g-3 mb-4">
        <div className="col-md-6">
          <div className="card">
            <div className="card-header bg-white py-2">
              <strong>Update Mobile Number</strong>
            </div>
            <div className="card-body">
              <form onSubmit={handleMobileUpdate} className="d-flex gap-2">
                <input
                  type="text"
                  className="form-control form-control-sm"
                  value={mobileInput}
                  onChange={(e) => setMobileInput(e.target.value)}
                  placeholder="+201012345678"
                  required
                />
                <button
                  type="submit"
                  className="btn btn-primary btn-sm text-nowrap"
                  disabled={savingProfile}
                >
                  Save Mobile
                </button>
              </form>
            </div>
          </div>
        </div>
        <div className="col-md-6">
          <div className="card">
            <div className="card-header bg-white py-2">
              <strong>Update Email Address</strong>
            </div>
            <div className="card-body">
              <form onSubmit={handleEmailUpdate} className="d-flex gap-2">
                <input
                  type="email"
                  className="form-control form-control-sm"
                  value={emailInput}
                  onChange={(e) => setEmailInput(e.target.value)}
                  placeholder="Leave blank to clear"
                />
                <button
                  type="submit"
                  className="btn btn-primary btn-sm text-nowrap"
                  disabled={savingProfile}
                >
                  Save Email
                </button>
              </form>
            </div>
          </div>
        </div>
      </div>

      <div className="card">
        <div className="card-header bg-white">
          <strong>Wallet Transaction History ({transactions.length})</strong>
        </div>
        <div className="card-body p-0">
          <div className="table-responsive">
            <table className="table table-sm table-striped mb-0">
              <thead className="table-light">
                <tr>
                  <th>Date</th>
                  <th>Type</th>
                  <th>Amount</th>
                  <th>Reason</th>
                  <th>Payment ID</th>
                </tr>
              </thead>
              <tbody>
                {transactions.length === 0 ? (
                  <tr>
                    <td colSpan={5} className="text-center text-muted py-3">
                      No wallet transactions recorded yet.
                    </td>
                  </tr>
                ) : (
                  transactions.map((txn) => (
                    <tr key={txn.id}>
                      <td className="text-nowrap">{formatUtc(txn.createdAt)}</td>
                      <td>
                        <code>{txn.type}</code>
                      </td>
                      <td className="text-nowrap">{formatMoney(txn.amount, txn.currency)}</td>
                      <td className="small">{txn.reason}</td>
                      <td className="small">
                        {txn.paymentId ? <code>{txn.paymentId}</code> : '-'}
                      </td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </div>
      </div>
    </div>
  );
}
