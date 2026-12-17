import React, { useCallback, useEffect, useState } from 'react';
import { extractApiError, formatMoney } from '../../api/client';
import {
  createFeeRule,
  createPromotion,
  getAdminBillers,
  getFeeRules,
  getPaymentLimits,
  getPromotions,
  updateFeeRule,
  updatePaymentLimit,
  updatePromotion,
} from '../../api/endpoints';
import type {
  BillerDto,
  FeeRuleResponse,
  PaymentLimitRuleResponse,
  PromotionResponse,
} from '../../api/types';

export function AdminFeesAndLimitsPage() {
  const [feeRules, setFeeRules] = useState<FeeRuleResponse[]>([]);
  const [promotions, setPromotions] = useState<PromotionResponse[]>([]);
  const [limits, setLimits] = useState<PaymentLimitRuleResponse[]>([]);
  const [billers, setBillers] = useState<BillerDto[]>([]);

  const [error, setError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  // Fee Rule form
  const [editingRuleId, setEditingRuleId] = useState<string | null>(null);
  const [rServiceId, setRServiceId] = useState('');
  const [rType, setRType] = useState('Fixed');
  const [rValue, setRValue] = useState('2.50');
  const [rMinFee, setRMinFee] = useState('0');
  const [rTiers, setRTiers] = useState('[]');
  const [rReason, setRReason] = useState('');

  // Promotion form
  const [editingPromoId, setEditingPromoId] = useState<string | null>(null);
  const [pBillerId, setPBillerId] = useState('');
  const [pStart, setPStart] = useState('');
  const [pEnd, setPEnd] = useState('');
  const [pReason, setPReason] = useState('');

  // Payment Limit form
  const [editingLevel, setEditingLevel] = useState<string | null>(null);
  const [lMin, setLMin] = useState('');
  const [lMax, setLMax] = useState('');
  const [lDaily, setLDaily] = useState('');
  const [lReason, setLReason] = useState('');

  const loadAll = useCallback(async () => {
    setError(null);
    try {
      const [rulesRes, promosRes, limitsRes, billersRes] = await Promise.all([
        getFeeRules(),
        getPromotions(),
        getPaymentLimits(),
        getAdminBillers(),
      ]);
      setFeeRules(rulesRes);
      setPromotions(promosRes);
      setLimits(limitsRes);
      setBillers(billersRes);
    } catch (err) {
      setError(extractApiError(err));
    }
  }, []);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  const handleSaveFeeRule = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!rReason.trim()) {
      setError('An audit reason is required when saving a fee rule.');
      return;
    }
    setError(null);
    setSuccessMsg(null);
    setBusy(true);
    try {
      if (editingRuleId) {
        await updateFeeRule(editingRuleId, {
          type: rType,
          value: Number(rValue),
          minimumFee: Number(rMinFee),
          tiers: rTiers.trim() || '[]',
          reason: rReason.trim(),
        });
        setSuccessMsg('Fee rule updated.');
      } else {
        await createFeeRule({
          serviceId: rServiceId.trim(),
          type: rType,
          value: Number(rValue),
          minimumFee: Number(rMinFee),
          tiers: rTiers.trim() || '[]',
          reason: rReason.trim(),
        });
        setSuccessMsg('Fee rule created.');
      }
      setEditingRuleId(null);
      setRServiceId('');
      setRReason('');
      await loadAll();
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleSavePromotion = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!pReason.trim()) {
      setError('An audit reason is required when saving a promotion.');
      return;
    }
    setError(null);
    setSuccessMsg(null);
    setBusy(true);
    try {
      if (editingPromoId) {
        await updatePromotion(editingPromoId, {
          startDate: pStart,
          endDate: pEnd,
          reason: pReason.trim(),
        });
        setSuccessMsg('Promotion updated.');
      } else {
        await createPromotion({
          billerId: pBillerId,
          startDate: pStart,
          endDate: pEnd,
          reason: pReason.trim(),
        });
        setSuccessMsg('Promotion created.');
      }
      setEditingPromoId(null);
      setPReason('');
      await loadAll();
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleSaveLimit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!editingLevel || !lReason.trim()) {
      setError('An audit reason is required when updating payment limits.');
      return;
    }
    setError(null);
    setSuccessMsg(null);
    setBusy(true);
    try {
      await updatePaymentLimit(editingLevel, {
        minPayment: Number(lMin),
        maxPayment: Number(lMax),
        dailyLimit: Number(lDaily),
        reason: lReason.trim(),
      });
      setSuccessMsg(`Payment limits updated for ${editingLevel}.`);
      setEditingLevel(null);
      setLReason('');
      await loadAll();
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div>
      <div className="d-flex justify-content-between align-items-center mb-3">
        <h4 className="mb-0">Fee Rules, Promotions & Payment Limits</h4>
        <button
          type="button"
          className="btn btn-outline-secondary btn-sm"
          onClick={() => void loadAll()}
        >
          Refresh
        </button>
      </div>

      {error && <div className="alert alert-danger">{error}</div>}
      {successMsg && <div className="alert alert-success">{successMsg}</div>}

      {/* Section 1: Fee Rules */}
      <div className="card mb-4">
        <div className="card-header bg-white">
          <strong>Fee Rules ({feeRules.length})</strong>
        </div>
        <div className="card-body">
          <form onSubmit={handleSaveFeeRule} className="row g-2 align-items-end mb-3">
            {!editingRuleId && (
              <div className="col-md-3">
                <label className="form-label small mb-1" htmlFor="rSvcId">
                  Service ID (GUID)
                </label>
                <input
                  id="rSvcId"
                  type="text"
                  className="form-control form-control-sm"
                  value={rServiceId}
                  onChange={(e) => setRServiceId(e.target.value)}
                  required
                />
              </div>
            )}
            <div className="col-md-2">
              <label className="form-label small mb-1" htmlFor="rType">
                Type
              </label>
              <select
                id="rType"
                className="form-select form-select-sm"
                value={rType}
                onChange={(e) => setRType(e.target.value)}
              >
                <option value="Fixed">Fixed</option>
                <option value="Percentage">Percentage</option>
                <option value="Tiered">Tiered</option>
              </select>
            </div>
            <div className="col-md-1">
              <label className="form-label small mb-1" htmlFor="rVal">
                Value
              </label>
              <input
                id="rVal"
                type="number"
                step="0.01"
                className="form-control form-control-sm"
                value={rValue}
                onChange={(e) => setRValue(e.target.value)}
                required
              />
            </div>
            <div className="col-md-1">
              <label className="form-label small mb-1" htmlFor="rMin">
                Min Fee
              </label>
              <input
                id="rMin"
                type="number"
                step="0.01"
                className="form-control form-control-sm"
                value={rMinFee}
                onChange={(e) => setRMinFee(e.target.value)}
                required
              />
            </div>
            <div className="col-md-2">
              <label className="form-label small mb-1" htmlFor="rTiers">
                Tiers JSON
              </label>
              <input
                id="rTiers"
                type="text"
                className="form-control form-control-sm font-monospace"
                value={rTiers}
                onChange={(e) => setRTiers(e.target.value)}
                required
              />
            </div>
            <div className="col-md-2">
              <label className="form-label small mb-1" htmlFor="rReason">
                Audit Reason
              </label>
              <input
                id="rReason"
                type="text"
                className="form-control form-control-sm"
                value={rReason}
                onChange={(e) => setRReason(e.target.value)}
                required
              />
            </div>
            <div className="col-md-1 d-flex gap-1">
              <button type="submit" className="btn btn-primary btn-sm flex-grow-1" disabled={busy}>
                {editingRuleId ? 'Save' : 'Add'}
              </button>
              {editingRuleId && (
                <button
                  type="button"
                  className="btn btn-outline-secondary btn-sm"
                  onClick={() => {
                    setEditingRuleId(null);
                    setRReason('');
                  }}
                >
                  X
                </button>
              )}
            </div>
          </form>

          <div className="table-responsive">
            <table className="table table-sm table-bordered mb-0">
              <thead className="table-light">
                <tr>
                  <th>Rule ID</th>
                  <th>Service ID</th>
                  <th>Type</th>
                  <th>Value</th>
                  <th>Min Fee</th>
                  <th>Tiers</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                {feeRules.length === 0 ? (
                  <tr>
                    <td colSpan={7} className="text-center text-muted py-2">
                      No fee rules configured.
                    </td>
                  </tr>
                ) : (
                  feeRules.map((r) => (
                    <tr key={r.feeRuleId}>
                      <td className="small">
                        <code>{r.feeRuleId}</code>
                      </td>
                      <td className="small">
                        <code>{r.serviceId}</code>
                      </td>
                      <td>{r.type}</td>
                      <td>{r.value}</td>
                      <td>{r.minimumFee}</td>
                      <td className="small font-monospace">{r.tiers}</td>
                      <td>
                        <button
                          type="button"
                          className="btn btn-outline-secondary btn-sm"
                          onClick={() => {
                            setEditingRuleId(r.feeRuleId);
                            setRServiceId(r.serviceId);
                            setRType(r.type);
                            setRValue(String(r.value));
                            setRMinFee(String(r.minimumFee));
                            setRTiers(r.tiers);
                            setRReason('');
                          }}
                        >
                          Edit
                        </button>
                      </td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </div>
      </div>

      {/* Section 2: Promotions */}
      <div className="card mb-4">
        <div className="card-header bg-white">
          <strong>Zero-Fee Promotions ({promotions.length})</strong>
        </div>
        <div className="card-body">
          <form onSubmit={handleSavePromotion} className="row g-2 align-items-end mb-3">
            {!editingPromoId && (
              <div className="col-md-3">
                <label className="form-label small mb-1" htmlFor="pBiller">
                  Biller
                </label>
                <select
                  id="pBiller"
                  className="form-select form-select-sm"
                  value={pBillerId}
                  onChange={(e) => setPBillerId(e.target.value)}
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
            )}
            <div className="col-md-2">
              <label className="form-label small mb-1" htmlFor="pStart">
                Start Date
              </label>
              <input
                id="pStart"
                type="date"
                className="form-control form-control-sm"
                value={pStart}
                onChange={(e) => setPStart(e.target.value)}
                required
              />
            </div>
            <div className="col-md-2">
              <label className="form-label small mb-1" htmlFor="pEnd">
                End Date
              </label>
              <input
                id="pEnd"
                type="date"
                className="form-control form-control-sm"
                value={pEnd}
                onChange={(e) => setPEnd(e.target.value)}
                required
              />
            </div>
            <div className="col-md-3">
              <label className="form-label small mb-1" htmlFor="pReason">
                Audit Reason
              </label>
              <input
                id="pReason"
                type="text"
                className="form-control form-control-sm"
                value={pReason}
                onChange={(e) => setPReason(e.target.value)}
                required
              />
            </div>
            <div className="col-md-2 d-flex gap-1">
              <button type="submit" className="btn btn-primary btn-sm flex-grow-1" disabled={busy}>
                {editingPromoId ? 'Update' : 'Add Promo'}
              </button>
              {editingPromoId && (
                <button
                  type="button"
                  className="btn btn-outline-secondary btn-sm"
                  onClick={() => setEditingPromoId(null)}
                >
                  Cancel
                </button>
              )}
            </div>
          </form>

          <div className="table-responsive">
            <table className="table table-sm table-bordered mb-0">
              <thead className="table-light">
                <tr>
                  <th>Promotion ID</th>
                  <th>Biller ID</th>
                  <th>Start Date</th>
                  <th>End Date</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                {promotions.length === 0 ? (
                  <tr>
                    <td colSpan={5} className="text-center text-muted py-2">
                      No promotions configured.
                    </td>
                  </tr>
                ) : (
                  promotions.map((p) => (
                    <tr key={p.promotionId}>
                      <td className="small">
                        <code>{p.promotionId}</code>
                      </td>
                      <td className="small">
                        <code>{p.billerId}</code>
                      </td>
                      <td>{p.startDate}</td>
                      <td>{p.endDate}</td>
                      <td>
                        <button
                          type="button"
                          className="btn btn-outline-secondary btn-sm"
                          onClick={() => {
                            setEditingPromoId(p.promotionId);
                            setPBillerId(p.billerId);
                            setPStart(p.startDate);
                            setPEnd(p.endDate);
                            setPReason('');
                          }}
                        >
                          Edit
                        </button>
                      </td>
                    </tr>
                  ))
                )}
              </tbody>
            </table>
          </div>
        </div>
      </div>

      {/* Section 3: Payment Limits */}
      <div className="card">
        <div className="card-header bg-white">
          <strong>Persisted Payment Limits</strong>
        </div>
        <div className="card-body">
          {editingLevel && (
            <form onSubmit={handleSaveLimit} className="row g-2 align-items-end mb-3 p-2 bg-light border rounded">
              <div className="col-md-2">
                <strong className="small">Editing: {editingLevel}</strong>
              </div>
              <div className="col-md-2">
                <label className="form-label small mb-1" htmlFor="lMin">
                  Min Payment
                </label>
                <input
                  id="lMin"
                  type="number"
                  step="0.01"
                  className="form-control form-control-sm"
                  value={lMin}
                  onChange={(e) => setLMin(e.target.value)}
                  required
                />
              </div>
              <div className="col-md-2">
                <label className="form-label small mb-1" htmlFor="lMax">
                  Max Payment
                </label>
                <input
                  id="lMax"
                  type="number"
                  step="0.01"
                  className="form-control form-control-sm"
                  value={lMax}
                  onChange={(e) => setLMax(e.target.value)}
                  required
                />
              </div>
              <div className="col-md-2">
                <label className="form-label small mb-1" htmlFor="lDaily">
                  Daily Limit
                </label>
                <input
                  id="lDaily"
                  type="number"
                  step="0.01"
                  className="form-control form-control-sm"
                  value={lDaily}
                  onChange={(e) => setLDaily(e.target.value)}
                  required
                />
              </div>
              <div className="col-md-2">
                <label className="form-label small mb-1" htmlFor="lReason">
                  Audit Reason
                </label>
                <input
                  id="lReason"
                  type="text"
                  className="form-control form-control-sm"
                  value={lReason}
                  onChange={(e) => setLReason(e.target.value)}
                  required
                />
              </div>
              <div className="col-md-2 d-flex gap-1">
                <button type="submit" className="btn btn-primary btn-sm flex-grow-1" disabled={busy}>
                  Save
                </button>
                <button
                  type="button"
                  className="btn btn-outline-secondary btn-sm"
                  onClick={() => setEditingLevel(null)}
                >
                  Cancel
                </button>
              </div>
            </form>
          )}

          <div className="table-responsive">
            <table className="table table-sm table-bordered mb-0">
              <thead className="table-light">
                <tr>
                  <th>Verification Level</th>
                  <th>Min Payment</th>
                  <th>Max Payment</th>
                  <th>Daily Limit</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                {limits.map((l) => (
                  <tr key={l.id}>
                    <td>
                      <strong>{l.verificationLevel}</strong>
                    </td>
                    <td>{formatMoney(l.minPayment)}</td>
                    <td>{formatMoney(l.maxPayment)}</td>
                    <td>{formatMoney(l.dailyLimit)}</td>
                    <td>
                      <button
                        type="button"
                        className="btn btn-outline-secondary btn-sm"
                        onClick={() => {
                          setEditingLevel(l.verificationLevel);
                          setLMin(String(l.minPayment));
                          setLMax(String(l.maxPayment));
                          setLDaily(String(l.dailyLimit));
                          setLReason('');
                        }}
                      >
                        Edit Limits
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      </div>
    </div>
  );
}
