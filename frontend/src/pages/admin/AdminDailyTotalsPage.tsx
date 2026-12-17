import React, { useCallback, useEffect, useState } from 'react';
import { extractApiError, formatMoney } from '../../api/client';
import { getDailyTotalsReport } from '../../api/endpoints';
import type { DailyTotalsReportResponse } from '../../api/types';

function todayUtcDate(): string {
  return new Date().toISOString().slice(0, 10);
}

export function AdminDailyTotalsPage() {
  const [date, setDate] = useState(todayUtcDate);
  const [report, setReport] = useState<DailyTotalsReportResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async (targetDate: string) => {
    setLoading(true);
    setError(null);
    try {
      setReport(await getDailyTotalsReport(targetDate));
    } catch (err) {
      setError(extractApiError(err));
      setReport(null);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void load(date);
  }, [load, date]);

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    void load(date);
  };

  return (
    <div>
      <div className="d-flex justify-content-between align-items-center flex-wrap gap-2 mb-3">
        <h4 className="mb-0">Daily Totals Report (UTC)</h4>
        <form onSubmit={handleSubmit} className="d-flex gap-2">
          <input
            type="date"
            className="form-control form-control-sm"
            value={date}
            onChange={(e) => setDate(e.target.value)}
            required
          />
          <button type="submit" className="btn btn-primary btn-sm" disabled={loading}>
            {loading ? 'Loading...' : 'Load Report'}
          </button>
        </form>
      </div>

      {error && <div className="alert alert-danger">{error}</div>}

      {report && (
        <>
          <div className="row g-3 mb-4">
            <div className="col-md-4 col-lg">
              <div className="card h-100">
                <div className="card-body">
                  <div className="text-muted small">Total Payments</div>
                  <div className="fs-4 fw-bold">{report.totalPayments}</div>
                </div>
              </div>
            </div>
            <div className="col-md-4 col-lg">
              <div className="card h-100">
                <div className="card-body">
                  <div className="text-muted small">Successful</div>
                  <div className="fs-4 fw-bold text-success">{report.successfulPayments}</div>
                </div>
              </div>
            </div>
            <div className="col-md-4 col-lg">
              <div className="card h-100">
                <div className="card-body">
                  <div className="text-muted small">Failed / Rejected / Refunded</div>
                  <div className="fs-4 fw-bold text-danger">{report.failedPayments}</div>
                </div>
              </div>
            </div>
            <div className="col-md-6 col-lg">
              <div className="card h-100">
                <div className="card-body">
                  <div className="text-muted small">Earned Service Fees</div>
                  <div className="fs-4 fw-bold text-primary">
                    {formatMoney(report.totalEarnedServiceFees)}
                  </div>
                </div>
              </div>
            </div>
            <div className="col-md-6 col-lg">
              <div className="card h-100">
                <div className="card-body">
                  <div className="text-muted small">Commissions Paid</div>
                  <div className="fs-4 fw-bold">{formatMoney(report.totalCommissionsPaid)}</div>
                </div>
              </div>
            </div>
          </div>

          <div className="card">
            <div className="card-header bg-white">
              <strong>Failures by Biller ({report.date})</strong>
            </div>
            <div className="table-responsive">
              <table className="table table-sm table-striped mb-0">
                <thead className="table-light">
                  <tr>
                    <th>Biller Code</th>
                    <th>Biller Name</th>
                    <th>Failed Count</th>
                  </tr>
                </thead>
                <tbody>
                  {report.failuresByBiller.length === 0 ? (
                    <tr>
                      <td colSpan={3} className="text-center text-muted py-3">
                        No biller failures recorded for {report.date}.
                      </td>
                    </tr>
                  ) : (
                    report.failuresByBiller.map((b) => (
                      <tr key={b.billerCode}>
                        <td>
                          <code>{b.billerCode}</code>
                        </td>
                        <td>{b.billerName}</td>
                        <td>{b.count}</td>
                      </tr>
                    ))
                  )}
                </tbody>
              </table>
            </div>
          </div>
        </>
      )}
    </div>
  );
}
