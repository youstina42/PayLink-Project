import React, { useCallback, useEffect, useState } from 'react';
import { extractApiError, formatMoney, formatUtc } from '../../api/client';
import {
  getActiveBillers,
  getOpenReconciliationDifferences,
  getReconciliationDifferenceDetail,
  getReconciliationReport,
  listReconciliationReports,
  resolveReconciliationDifference,
  uploadSettlementCsv,
} from '../../api/endpoints';
import type {
  BillerDto,
  ImportSettlementResult,
  ReconciliationDifferenceDetailResponse,
  ReconciliationDifferenceResponse,
  ReconciliationReportResponse,
  ReconciliationReportSummaryResponse,
} from '../../api/types';

function todayIsoDate(): string {
  return new Date().toISOString().slice(0, 10);
}

export function SupportReconciliationPage() {
  const [billers, setBillers] = useState<BillerDto[]>([]);
  const [uploadBillerId, setUploadBillerId] = useState('');
  const [uploadDate, setUploadDate] = useState(todayIsoDate);
  const [csvContent, setCsvContent] = useState(
    'Reference,Amount,Status,ProviderReference,Currency\n',
  );
  const [uploadResult, setUploadResult] = useState<ImportSettlementResult | null>(null);
  const [uploading, setUploading] = useState(false);

  const [reports, setReports] = useState<ReconciliationReportSummaryResponse[]>([]);
  const [openDiffs, setOpenDiffs] = useState<ReconciliationDifferenceResponse[]>([]);
  const [selectedReport, setSelectedReport] = useState<ReconciliationReportResponse | null>(null);
  const [selectedDiff, setSelectedDiff] = useState<ReconciliationDifferenceDetailResponse | null>(
    null,
  );

  const [resolveReason, setResolveReason] = useState('');
  const [resolveDecision, setResolveDecision] = useState('REVIEWED_NO_FINANCIAL_CHANGE');
  const [resolving, setResolving] = useState(false);

  const [error, setError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);

  const loadData = useCallback(async () => {
    setError(null);
    try {
      const [billerList, reportPage, open] = await Promise.all([
        getActiveBillers(),
        listReconciliationReports({ page: 1, pageSize: 25 }),
        getOpenReconciliationDifferences(),
      ]);
      setBillers(billerList);
      setReports(reportPage.items);
      setOpenDiffs(open);
    } catch (err) {
      setError(extractApiError(err));
    }
  }, []);

  useEffect(() => {
    void loadData();
  }, [loadData]);

  const handleFileChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = () => {
      if (typeof reader.result === 'string') {
        setCsvContent(reader.result);
      }
    };
    reader.readAsText(file);
  };

  const handleUpload = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!uploadBillerId || !uploadDate || !csvContent.trim()) {
      setError('Biller, settlement date, and CSV content are required.');
      return;
    }

    setError(null);
    setSuccessMsg(null);
    setUploadResult(null);
    setUploading(true);
    try {
      const res = await uploadSettlementCsv(uploadBillerId, uploadDate, csvContent);
      setUploadResult(res);
      setSuccessMsg(
        res.isDuplicateReplay
          ? `Duplicate replay detected for report ${res.reportId}.`
          : `Settlement CSV imported (Report ${res.reportId}, Revision #${res.revisionNumber}).`,
      );
      await loadData();
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setUploading(false);
    }
  };

  const handleOpenReport = async (reportId: string) => {
    setError(null);
    try {
      setSelectedReport(await getReconciliationReport(reportId));
    } catch (err) {
      setError(extractApiError(err));
    }
  };

  const handleInspectDiff = async (diffId: string) => {
    setError(null);
    setResolveReason('');
    try {
      setSelectedDiff(await getReconciliationDifferenceDetail(diffId));
    } catch (err) {
      setError(extractApiError(err));
    }
  };

  const handleResolveDiff = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedDiff || !resolveReason.trim()) {
      setError('A resolution reason is required.');
      return;
    }
    setError(null);
    setSuccessMsg(null);
    setResolving(true);
    try {
      const updated = await resolveReconciliationDifference(
        selectedDiff.id,
        resolveReason.trim(),
        resolveDecision,
      );
      setSelectedDiff(updated);
      setSuccessMsg(`Discrepancy ${updated.id} resolved (${updated.resolutionDecision}).`);
      await loadData();
      if (selectedReport) {
        setSelectedReport(await getReconciliationReport(selectedReport.id));
      }
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setResolving(false);
    }
  };

  return (
    <div>
      <div className="d-flex justify-content-between align-items-center mb-3">
        <h4 className="mb-0">Settlement & Reconciliation</h4>
        <button
          type="button"
          className="btn btn-outline-secondary btn-sm"
          onClick={() => void loadData()}
        >
          Refresh
        </button>
      </div>

      {error && <div className="alert alert-danger">{error}</div>}
      {successMsg && <div className="alert alert-success">{successMsg}</div>}

      <div className="card mb-4">
        <div className="card-header bg-white">
          <strong>Upload Settlement CSV (text/csv)</strong>
        </div>
        <div className="card-body">
          <form onSubmit={handleUpload}>
            <div className="row g-2 mb-2">
              <div className="col-md-4">
                <label className="form-label small mb-1" htmlFor="recBiller">
                  Biller
                </label>
                <select
                  id="recBiller"
                  className="form-select form-select-sm"
                  value={uploadBillerId}
                  onChange={(e) => setUploadBillerId(e.target.value)}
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
              <div className="col-md-3">
                <label className="form-label small mb-1" htmlFor="recDate">
                  Settlement Date
                </label>
                <input
                  id="recDate"
                  type="date"
                  className="form-control form-control-sm"
                  value={uploadDate}
                  onChange={(e) => setUploadDate(e.target.value)}
                  required
                />
              </div>
              <div className="col-md-5">
                <label className="form-label small mb-1" htmlFor="recFile">
                  Load from CSV File (optional)
                </label>
                <input
                  id="recFile"
                  type="file"
                  accept=".csv,text/csv"
                  className="form-control form-control-sm"
                  onChange={handleFileChange}
                />
              </div>
            </div>
            <div className="mb-2">
              <label className="form-label small mb-1" htmlFor="recCsv">
                CSV Content
              </label>
              <textarea
                id="recCsv"
                rows={4}
                className="form-control form-control-sm font-monospace"
                value={csvContent}
                onChange={(e) => setCsvContent(e.target.value)}
                required
              />
            </div>
            <button type="submit" className="btn btn-primary btn-sm" disabled={uploading}>
              {uploading ? 'Importing...' : 'Import Settlement File'}
            </button>
          </form>

          {uploadResult && (
            <div className="alert alert-light border small mt-3 mb-0">
              <strong>Import Result:</strong> Total Records: {uploadResult.totalRecords} | Matched:{' '}
              {uploadResult.matchedRecords} | Differences: {uploadResult.differenceCount} |
              Resolved Unknown: {uploadResult.resolvedUnknownCount} | Revision:{' '}
              {uploadResult.revisionNumber}
            </div>
          )}
        </div>
      </div>

      <div className="card mb-4">
        <div className="card-header bg-white">
          <strong>Open Discrepancies ({openDiffs.length})</strong>
        </div>
        <div className="table-responsive">
          <table className="table table-sm table-hover mb-0">
            <thead className="table-light">
              <tr>
                <th>Reference</th>
                <th>Type</th>
                <th>Settlement Status</th>
                <th>PayLink Status</th>
                <th>Settlement Amt</th>
                <th>PayLink Amt</th>
                <th>Action</th>
              </tr>
            </thead>
            <tbody>
              {openDiffs.length === 0 ? (
                <tr>
                  <td colSpan={7} className="text-center text-muted py-3">
                    No open discrepancies.
                  </td>
                </tr>
              ) : (
                openDiffs.map((d) => (
                  <tr key={d.id}>
                    <td>
                      <code>{d.reference}</code>
                    </td>
                    <td>
                      <span className="badge bg-warning text-dark">{d.differenceType}</span>
                    </td>
                    <td>{d.settlementStatus || '-'}</td>
                    <td>{d.payLinkStatus || '-'}</td>
                    <td>{formatMoney(d.settlementAmount)}</td>
                    <td>{formatMoney(d.payLinkAmount)}</td>
                    <td>
                      <button
                        type="button"
                        className="btn btn-outline-primary btn-sm"
                        onClick={() => void handleInspectDiff(d.id)}
                      >
                        Inspect / Resolve
                      </button>
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>

      <div className="card mb-4">
        <div className="card-header bg-white">
          <strong>Reconciliation Reports ({reports.length})</strong>
        </div>
        <div className="table-responsive">
          <table className="table table-sm table-hover mb-0">
            <thead className="table-light">
              <tr>
                <th>Date</th>
                <th>Biller</th>
                <th>Rev</th>
                <th>Records</th>
                <th>Matched</th>
                <th>Differences</th>
                <th>Open</th>
                <th>Action</th>
              </tr>
            </thead>
            <tbody>
              {reports.length === 0 ? (
                <tr>
                  <td colSpan={8} className="text-center text-muted py-3">
                    No reconciliation reports generated yet.
                  </td>
                </tr>
              ) : (
                reports.map((r) => (
                  <tr key={r.id}>
                    <td>{r.reportDate}</td>
                    <td>
                      {r.billerName} ({r.billerCode})
                    </td>
                    <td>#{r.revisionNumber}</td>
                    <td>{r.totalSettlementRecords}</td>
                    <td>{r.matchedRecords}</td>
                    <td>{r.differenceCount}</td>
                    <td>
                      <span className={`badge ${r.openDifferenceCount > 0 ? 'bg-danger' : 'bg-success'}`}>
                        {r.openDifferenceCount}
                      </span>
                    </td>
                    <td>
                      <button
                        type="button"
                        className="btn btn-outline-primary btn-sm"
                        onClick={() => void handleOpenReport(r.id)}
                      >
                        View Report
                      </button>
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>

      {selectedReport && (
        <div className="card border-info mb-4">
          <div className="card-header d-flex justify-content-between align-items-center">
            <strong>
              Report {selectedReport.reportDate} (Rev #{selectedReport.revisionNumber}) —{' '}
              <code>{selectedReport.id}</code>
            </strong>
            <button
              type="button"
              className="btn btn-sm btn-outline-secondary"
              onClick={() => setSelectedReport(null)}
            >
              Close
            </button>
          </div>
          <div className="card-body">
            <div className="small mb-2">
              Generated: {formatUtc(selectedReport.generatedAt)} | Records:{' '}
              {selectedReport.totalSettlementRecords} | Matched: {selectedReport.matchedRecords} |
              Resolved Unknowns: {selectedReport.resolvedUnknownCount} | Differences:{' '}
              {selectedReport.differenceCount}
            </div>
            <div className="table-responsive">
              <table className="table table-sm table-bordered mb-0">
                <thead className="table-light">
                  <tr>
                    <th>Reference</th>
                    <th>Type</th>
                    <th>Details</th>
                    <th>Resolved</th>
                    <th>Action</th>
                  </tr>
                </thead>
                <tbody>
                  {selectedReport.differences.length === 0 ? (
                    <tr>
                      <td colSpan={5} className="text-center text-muted py-2">
                        No differences in this report.
                      </td>
                    </tr>
                  ) : (
                    selectedReport.differences.map((d) => (
                      <tr key={d.id}>
                        <td>
                          <code>{d.reference}</code>
                        </td>
                        <td>{d.differenceType}</td>
                        <td className="small">{d.details}</td>
                        <td>{d.resolved ? 'Yes' : 'No'}</td>
                        <td>
                          <button
                            type="button"
                            className="btn btn-outline-primary btn-sm"
                            onClick={() => void handleInspectDiff(d.id)}
                          >
                            Details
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
      )}

      {selectedDiff && (
        <div className="card border-warning">
          <div className="card-header d-flex justify-content-between align-items-center">
            <strong>
              Discrepancy Detail: <code>{selectedDiff.reference}</code> ({selectedDiff.differenceType})
            </strong>
            <button
              type="button"
              className="btn btn-sm btn-outline-secondary"
              onClick={() => setSelectedDiff(null)}
            >
              Close
            </button>
          </div>
          <div className="card-body">
            <div className="row g-2 small mb-3">
              <div className="col-md-4">
                <strong>ID:</strong> <code>{selectedDiff.id}</code>
              </div>
              <div className="col-md-4">
                <strong>Payment ID:</strong> <code>{selectedDiff.paymentId ?? '-'}</code>
              </div>
              <div className="col-md-4">
                <strong>Report Date:</strong> {selectedDiff.reportDate}
              </div>
              <div className="col-md-6">
                <strong>Settlement:</strong> {selectedDiff.settlementStatus || '-'} (
                {formatMoney(selectedDiff.settlementAmount)})
              </div>
              <div className="col-md-6">
                <strong>PayLink:</strong> {selectedDiff.payLinkStatus || '-'} (
                {formatMoney(selectedDiff.payLinkAmount)})
              </div>
              <div className="col-12">
                <strong>Details:</strong> {selectedDiff.details}
              </div>
            </div>

            {selectedDiff.evidenceJson && (
              <div className="mb-3">
                <strong className="small">Sanitized Evidence JSON:</strong>
                <pre className="bg-light border p-2 small mb-0 mt-1" style={{ maxHeight: 220, overflow: 'auto' }}>
                  {selectedDiff.evidenceJson}
                </pre>
              </div>
            )}

            {selectedDiff.resolved ? (
              <div className="alert alert-success small mb-0">
                <strong>Resolved:</strong> {selectedDiff.resolutionDecision ?? 'Reviewed'} at{' '}
                {formatUtc(selectedDiff.resolvedAt)} — Reason: {selectedDiff.resolutionReason}
              </div>
            ) : (
              <form onSubmit={handleResolveDiff} className="row g-2 align-items-end">
                <div className="col-md-4">
                  <label className="form-label small mb-1" htmlFor="resDecision">
                    Decision
                  </label>
                  <select
                    id="resDecision"
                    className="form-select form-select-sm"
                    value={resolveDecision}
                    onChange={(e) => setResolveDecision(e.target.value)}
                  >
                    <option value="REVIEWED_NO_FINANCIAL_CHANGE">REVIEWED_NO_FINANCIAL_CHANGE</option>
                    <option value="ESCALATED_TO_BILLER">ESCALATED_TO_BILLER</option>
                    <option value="CONFIRMED_DISCREPANCY">CONFIRMED_DISCREPANCY</option>
                  </select>
                </div>
                <div className="col-md-6">
                  <label className="form-label small mb-1" htmlFor="resReason">
                    Required Resolution Reason
                  </label>
                  <input
                    id="resReason"
                    type="text"
                    className="form-control form-control-sm"
                    value={resolveReason}
                    onChange={(e) => setResolveReason(e.target.value)}
                    placeholder="Document investigation outcome"
                    required
                  />
                </div>
                <div className="col-md-2">
                  <button
                    type="submit"
                    className="btn btn-warning btn-sm w-100"
                    disabled={resolving}
                  >
                    {resolving ? 'Saving...' : 'Resolve'}
                  </button>
                </div>
              </form>
            )}
          </div>
        </div>
      )}
    </div>
  );
}
