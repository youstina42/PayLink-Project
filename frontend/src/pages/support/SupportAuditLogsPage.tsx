import React, { useCallback, useEffect, useState } from 'react';
import { extractApiError, formatUtc } from '../../api/client';
import { getAuditLogs } from '../../api/endpoints';
import type { AuditLogResponse } from '../../api/types';

export function SupportAuditLogsPage() {
  const [items, setItems] = useState<AuditLogResponse[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [page, setPage] = useState(1);

  const [actionFilter, setActionFilter] = useState('');
  const [entityTypeFilter, setEntityTypeFilter] = useState('');
  const [entityIdFilter, setEntityIdFilter] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const res = await getAuditLogs({
        page,
        pageSize: 30,
        action: actionFilter.trim() || undefined,
        entityType: entityTypeFilter.trim() || undefined,
        entityId: entityIdFilter.trim() || undefined,
      });
      setItems(res.items);
      setTotalCount(res.totalCount);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setLoading(false);
    }
  }, [page, actionFilter, entityTypeFilter, entityIdFilter]);

  useEffect(() => {
    void load();
  }, [load]);

  const handleSubmit = (e: React.FormEvent) => {
    e.preventDefault();
    setPage(1);
    void load();
  };

  return (
    <div>
      <h4 className="mb-3">Audit Logs ({totalCount})</h4>
      {error && <div className="alert alert-danger">{error}</div>}

      <form onSubmit={handleSubmit} className="row g-2 mb-3">
        <div className="col-md-3">
          <input
            type="text"
            className="form-control form-control-sm"
            placeholder="Action (e.g. RefundApproved)"
            value={actionFilter}
            onChange={(e) => setActionFilter(e.target.value)}
          />
        </div>
        <div className="col-md-3">
          <input
            type="text"
            className="form-control form-control-sm"
            placeholder="Entity Type (e.g. Payment)"
            value={entityTypeFilter}
            onChange={(e) => setEntityTypeFilter(e.target.value)}
          />
        </div>
        <div className="col-md-4">
          <input
            type="text"
            className="form-control form-control-sm"
            placeholder="Entity ID (GUID)"
            value={entityIdFilter}
            onChange={(e) => setEntityIdFilter(e.target.value)}
          />
        </div>
        <div className="col-md-2">
          <button type="submit" className="btn btn-primary btn-sm w-100" disabled={loading}>
            Filter
          </button>
        </div>
      </form>

      <div className="card">
        <div className="table-responsive">
          <table className="table table-sm table-striped mb-0">
            <thead className="table-light">
              <tr>
                <th>Time</th>
                <th>Actor</th>
                <th>Action</th>
                <th>Entity</th>
                <th>Reason</th>
              </tr>
            </thead>
            <tbody>
              {items.length === 0 ? (
                <tr>
                  <td colSpan={5} className="text-center text-muted py-3">
                    No audit entries found.
                  </td>
                </tr>
              ) : (
                items.map((a) => (
                  <tr key={a.id}>
                    <td className="text-nowrap small">{formatUtc(a.at)}</td>
                    <td className="small">
                      {a.actorName}
                      <div className="text-muted">
                        <code>{a.actorUserId}</code>
                      </div>
                    </td>
                    <td>
                      <code>{a.action}</code>
                    </td>
                    <td className="small">
                      {a.entityType}
                      <div>
                        <code>{a.entityId}</code>
                      </div>
                    </td>
                    <td className="small">{a.reason}</td>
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
          Page {page} of {Math.max(1, Math.ceil(totalCount / 30))}
        </span>
        <button
          type="button"
          className="btn btn-outline-secondary btn-sm"
          disabled={page * 30 >= totalCount}
          onClick={() => setPage((p) => p + 1)}
        >
          Next
        </button>
      </div>
    </div>
  );
}
