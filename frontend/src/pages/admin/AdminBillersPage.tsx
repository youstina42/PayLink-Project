import React, { useCallback, useEffect, useState } from 'react';
import { extractApiError, formatMoney } from '../../api/client';
import {
  createBiller,
  createBillerService,
  createRequiredField,
  deleteRequiredField,
  getAdminBillers,
  getBillerServices,
  getRequiredFields,
  patchBiller,
  replaceBiller,
  updateBillerService,
  updateBillerServiceStatus,
  updateRequiredField,
} from '../../api/endpoints';
import type { BillerDto, BillerServiceDto, RequiredFieldDto } from '../../api/types';

export function AdminBillersPage() {
  const [billers, setBillers] = useState<BillerDto[]>([]);
  const [statusFilter, setStatusFilter] = useState('');
  const [selectedBiller, setSelectedBiller] = useState<BillerDto | null>(null);
  const [services, setServices] = useState<BillerServiceDto[]>([]);
  const [selectedService, setSelectedService] = useState<BillerServiceDto | null>(null);
  const [fields, setFields] = useState<RequiredFieldDto[]>([]);

  const [error, setError] = useState<string | null>(null);
  const [successMsg, setSuccessMsg] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  // Create/Edit biller form
  const [editingBillerId, setEditingBillerId] = useState<string | null>(null);
  const [bCode, setBCode] = useState('');
  const [bName, setBName] = useState('');
  const [bServiceType, setBServiceType] = useState('Electricity');
  const [bProtocol, setBProtocol] = useState('REST');
  const [bStatus, setBStatus] = useState('Active');
  const [bAdapterKey, setBAdapterKey] = useState('electroco');

  // Create/Edit service form
  const [editingServiceId, setEditingServiceId] = useState<string | null>(null);
  const [sName, setSName] = useState('');
  const [sMin, setSMin] = useState('5');
  const [sMax, setSMax] = useState('10000');

  // Create/Edit required field form
  const [editingFieldId, setEditingFieldId] = useState<string | null>(null);
  const [fLabel, setFLabel] = useState('');
  const [fType, setFType] = useState('Text');
  const [fRule, setFRule] = useState('Required min length 3 max length 40');

  const loadBillers = useCallback(async () => {
    setError(null);
    try {
      setBillers(await getAdminBillers(statusFilter || undefined));
    } catch (err) {
      setError(extractApiError(err));
    }
  }, [statusFilter]);

  useEffect(() => {
    void loadBillers();
  }, [loadBillers]);

  const loadServices = useCallback(async (billerId: string) => {
    setError(null);
    try {
      setServices(await getBillerServices(billerId));
    } catch (err) {
      setServices([]);
      setError(extractApiError(err));
    }
  }, []);

  const loadFields = useCallback(async (billerId: string, serviceId: string) => {
    setError(null);
    try {
      setFields(await getRequiredFields(billerId, serviceId));
    } catch (err) {
      setFields([]);
      setError(extractApiError(err));
    }
  }, []);

  const resetBillerForm = () => {
    setEditingBillerId(null);
    setBCode('');
    setBName('');
    setBServiceType('Electricity');
    setBProtocol('REST');
    setBStatus('Active');
    setBAdapterKey('electroco');
  };

  const handleSaveBiller = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    setSuccessMsg(null);
    setBusy(true);
    try {
      if (editingBillerId) {
        const updated = await replaceBiller(editingBillerId, {
          code: bCode.trim(),
          name: bName.trim(),
          serviceType: bServiceType.trim(),
          protocol: bProtocol.trim(),
          status: bStatus,
          adapterKey: bAdapterKey.trim(),
        });
        setSuccessMsg(`Biller "${updated.name}" updated.`);
        if (selectedBiller?.id === updated.id) setSelectedBiller(updated);
      } else {
        const created = await createBiller({
          code: bCode.trim(),
          name: bName.trim(),
          serviceType: bServiceType.trim(),
          protocol: bProtocol.trim(),
          status: bStatus,
          adapterKey: bAdapterKey.trim(),
          services: [],
        });
        setSuccessMsg(`Biller "${created.name}" created (${created.id}).`);
      }
      resetBillerForm();
      await loadBillers();
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleToggleBillerStatus = async (biller: BillerDto) => {
    setError(null);
    setSuccessMsg(null);
    const nextStatus = biller.status.toLowerCase() === 'active' ? 'Disabled' : 'Active';
    try {
      const updated = await patchBiller(biller.id, { status: nextStatus });
      setSuccessMsg(`Biller "${updated.name}" status set to ${updated.status}.`);
      if (selectedBiller?.id === updated.id) setSelectedBiller(updated);
      await loadBillers();
    } catch (err) {
      setError(extractApiError(err));
    }
  };

  const handleSelectBiller = (biller: BillerDto) => {
    setSelectedBiller(biller);
    setSelectedService(null);
    setFields([]);
    setEditingServiceId(null);
    setSName('');
    void loadServices(biller.id);
  };

  const handleSaveService = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedBiller) return;
    setError(null);
    setSuccessMsg(null);
    setBusy(true);
    try {
      const payload = {
        name: sName.trim(),
        minAmount: Number(sMin),
        maxAmount: Number(sMax),
      };
      if (editingServiceId) {
        await updateBillerService(selectedBiller.id, editingServiceId, payload);
        setSuccessMsg('Service updated.');
      } else {
        await createBillerService(selectedBiller.id, payload);
        setSuccessMsg('Service created.');
      }
      setEditingServiceId(null);
      setSName('');
      await loadServices(selectedBiller.id);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleToggleServiceStatus = async (svc: BillerServiceDto) => {
    if (!selectedBiller) return;
    setError(null);
    setSuccessMsg(null);
    const nextStatus = svc.status.toLowerCase() === 'active' ? 'Disabled' : 'Active';
    try {
      await updateBillerServiceStatus(selectedBiller.id, svc.id, nextStatus);
      setSuccessMsg(`Service "${svc.name}" status set to ${nextStatus}.`);
      await loadServices(selectedBiller.id);
    } catch (err) {
      setError(extractApiError(err));
    }
  };

  const handleSelectService = (svc: BillerServiceDto) => {
    if (!selectedBiller) return;
    setSelectedService(svc);
    setEditingFieldId(null);
    setFLabel('');
    void loadFields(selectedBiller.id, svc.id);
  };

  const handleSaveField = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedBiller || !selectedService) return;
    setError(null);
    setSuccessMsg(null);
    setBusy(true);
    try {
      const payload = {
        label: fLabel.trim(),
        type: fType.trim(),
        validationRule: fRule.trim(),
      };
      if (editingFieldId) {
        await updateRequiredField(selectedBiller.id, selectedService.id, editingFieldId, payload);
        setSuccessMsg('Required field updated.');
      } else {
        await createRequiredField(selectedBiller.id, selectedService.id, payload);
        setSuccessMsg('Required field created.');
      }
      setEditingFieldId(null);
      setFLabel('');
      await loadFields(selectedBiller.id, selectedService.id);
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setBusy(false);
    }
  };

  const handleDeleteField = async (fieldId: string) => {
    if (!selectedBiller || !selectedService) return;
    setError(null);
    setSuccessMsg(null);
    try {
      await deleteRequiredField(selectedBiller.id, selectedService.id, fieldId);
      setSuccessMsg('Required field deleted.');
      await loadFields(selectedBiller.id, selectedService.id);
    } catch (err) {
      setError(extractApiError(err));
    }
  };

  return (
    <div>
      <div className="d-flex justify-content-between align-items-center mb-3">
        <h4 className="mb-0">Biller Catalog Administration</h4>
        <select
          className="form-select form-select-sm"
          style={{ width: 'auto' }}
          value={statusFilter}
          onChange={(e) => setStatusFilter(e.target.value)}
        >
          <option value="">All Statuses</option>
          <option value="Active">Active</option>
          <option value="Disabled">Disabled</option>
        </select>
      </div>

      {error && <div className="alert alert-danger">{error}</div>}
      {successMsg && <div className="alert alert-success">{successMsg}</div>}

      <div className="card mb-4">
        <div className="card-header bg-white">
          <strong>{editingBillerId ? 'Edit Biller' : 'Create Biller'}</strong>
        </div>
        <div className="card-body">
          <form onSubmit={handleSaveBiller} className="row g-2 align-items-end">
            <div className="col-md-2">
              <label className="form-label small mb-1" htmlFor="bCode">
                Code
              </label>
              <input
                id="bCode"
                type="text"
                className="form-control form-control-sm"
                value={bCode}
                onChange={(e) => setBCode(e.target.value)}
                placeholder="ELEC01"
                required
              />
            </div>
            <div className="col-md-2">
              <label className="form-label small mb-1" htmlFor="bName">
                Name
              </label>
              <input
                id="bName"
                type="text"
                className="form-control form-control-sm"
                value={bName}
                onChange={(e) => setBName(e.target.value)}
                placeholder="ElectroCo"
                required
              />
            </div>
            <div className="col-md-2">
              <label className="form-label small mb-1" htmlFor="bType">
                Service Type
              </label>
              <input
                id="bType"
                type="text"
                className="form-control form-control-sm"
                value={bServiceType}
                onChange={(e) => setBServiceType(e.target.value)}
                required
              />
            </div>
            <div className="col-md-1">
              <label className="form-label small mb-1" htmlFor="bProto">
                Protocol
              </label>
              <select
                id="bProto"
                className="form-select form-select-sm"
                value={bProtocol}
                onChange={(e) => setBProtocol(e.target.value)}
              >
                <option value="REST">REST</option>
                <option value="SOAP">SOAP</option>
              </select>
            </div>
            <div className="col-md-2">
              <label className="form-label small mb-1" htmlFor="bAdapter">
                Adapter Key
              </label>
              <input
                id="bAdapter"
                type="text"
                className="form-control form-control-sm"
                value={bAdapterKey}
                onChange={(e) => setBAdapterKey(e.target.value)}
                placeholder="electroco / aquaco / topupnet"
                required
              />
            </div>
            <div className="col-md-1">
              <label className="form-label small mb-1" htmlFor="bStatus">
                Status
              </label>
              <select
                id="bStatus"
                className="form-select form-select-sm"
                value={bStatus}
                onChange={(e) => setBStatus(e.target.value)}
              >
                <option value="Active">Active</option>
                <option value="Disabled">Disabled</option>
              </select>
            </div>
            <div className="col-md-2 d-flex gap-1">
              <button type="submit" className="btn btn-primary btn-sm flex-grow-1" disabled={busy}>
                {editingBillerId ? 'Update' : 'Create'}
              </button>
              {editingBillerId && (
                <button
                  type="button"
                  className="btn btn-outline-secondary btn-sm"
                  onClick={resetBillerForm}
                >
                  Cancel
                </button>
              )}
            </div>
          </form>
        </div>
      </div>

      <div className="card mb-4">
        <div className="card-header bg-white">
          <strong>All Billers ({billers.length})</strong>
        </div>
        <div className="table-responsive">
          <table className="table table-sm table-hover mb-0">
            <thead className="table-light">
              <tr>
                <th>Code</th>
                <th>Name</th>
                <th>Type</th>
                <th>Protocol</th>
                <th>Adapter</th>
                <th>Status</th>
                <th>Actions</th>
              </tr>
            </thead>
            <tbody>
              {billers.length === 0 ? (
                <tr>
                  <td colSpan={7} className="text-center text-muted py-3">
                    No billers configured.
                  </td>
                </tr>
              ) : (
                billers.map((b) => (
                  <tr key={b.id} className={selectedBiller?.id === b.id ? 'table-primary' : ''}>
                    <td>
                      <code>{b.code}</code>
                    </td>
                    <td>{b.name}</td>
                    <td>{b.serviceType}</td>
                    <td>{b.protocol}</td>
                    <td>
                      <code>{b.adapterKey}</code>
                    </td>
                    <td>
                      <span
                        className={`badge ${
                          b.status.toLowerCase() === 'active' ? 'bg-success' : 'bg-secondary'
                        }`}
                      >
                        {b.status}
                      </span>
                    </td>
                    <td className="text-nowrap">
                      <button
                        type="button"
                        className="btn btn-outline-primary btn-sm me-1"
                        onClick={() => handleSelectBiller(b)}
                      >
                        Services
                      </button>
                      <button
                        type="button"
                        className="btn btn-outline-secondary btn-sm me-1"
                        onClick={() => {
                          setEditingBillerId(b.id);
                          setBCode(b.code);
                          setBName(b.name);
                          setBServiceType(b.serviceType);
                          setBProtocol(b.protocol);
                          setBStatus(b.status);
                          setBAdapterKey(b.adapterKey);
                        }}
                      >
                        Edit
                      </button>
                      <button
                        type="button"
                        className={`btn btn-sm ${
                          b.status.toLowerCase() === 'active'
                            ? 'btn-outline-danger'
                            : 'btn-outline-success'
                        }`}
                        onClick={() => void handleToggleBillerStatus(b)}
                      >
                        {b.status.toLowerCase() === 'active' ? 'Disable' : 'Activate'}
                      </button>
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>

      {selectedBiller && (
        <div className="card border-primary mb-4">
          <div className="card-header bg-white">
            <strong>
              Services for {selectedBiller.name} (<code>{selectedBiller.id}</code>)
            </strong>
          </div>
          <div className="card-body">
            {selectedBiller.status.toLowerCase() !== 'active' && (
              <div className="alert alert-warning py-2 small">
                Note: Customer-facing service listing returns only active services on active
                billers. Activate the biller to inspect or manage its services.
              </div>
            )}

            <form onSubmit={handleSaveService} className="row g-2 align-items-end mb-3">
              <div className="col-md-5">
                <label className="form-label small mb-1" htmlFor="sName">
                  Service Name
                </label>
                <input
                  id="sName"
                  type="text"
                  className="form-control form-control-sm"
                  value={sName}
                  onChange={(e) => setSName(e.target.value)}
                  placeholder="Electricity Bill Payment"
                  required
                />
              </div>
              <div className="col-md-2">
                <label className="form-label small mb-1" htmlFor="sMin">
                  Min Amount
                </label>
                <input
                  id="sMin"
                  type="number"
                  step="0.01"
                  className="form-control form-control-sm"
                  value={sMin}
                  onChange={(e) => setSMin(e.target.value)}
                  required
                />
              </div>
              <div className="col-md-2">
                <label className="form-label small mb-1" htmlFor="sMax">
                  Max Amount
                </label>
                <input
                  id="sMax"
                  type="number"
                  step="0.01"
                  className="form-control form-control-sm"
                  value={sMax}
                  onChange={(e) => setSMax(e.target.value)}
                  required
                />
              </div>
              <div className="col-md-3 d-flex gap-1">
                <button type="submit" className="btn btn-primary btn-sm flex-grow-1" disabled={busy}>
                  {editingServiceId ? 'Update Service' : 'Add Service'}
                </button>
                {editingServiceId && (
                  <button
                    type="button"
                    className="btn btn-outline-secondary btn-sm"
                    onClick={() => {
                      setEditingServiceId(null);
                      setSName('');
                    }}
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
                    <th>Service ID</th>
                    <th>Name</th>
                    <th>Range</th>
                    <th>Status</th>
                    <th>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {services.length === 0 ? (
                    <tr>
                      <td colSpan={5} className="text-center text-muted py-2">
                        No active services found for this biller.
                      </td>
                    </tr>
                  ) : (
                    services.map((s) => (
                      <tr key={s.id} className={selectedService?.id === s.id ? 'table-info' : ''}>
                        <td className="small">
                          <code>{s.id}</code>
                        </td>
                        <td>{s.name}</td>
                        <td>
                          {formatMoney(s.minAmount)} – {formatMoney(s.maxAmount)}
                        </td>
                        <td>{s.status}</td>
                        <td className="text-nowrap">
                          <button
                            type="button"
                            className="btn btn-outline-primary btn-sm me-1"
                            onClick={() => handleSelectService(s)}
                          >
                            Required Fields
                          </button>
                          <button
                            type="button"
                            className="btn btn-outline-secondary btn-sm me-1"
                            onClick={() => {
                              setEditingServiceId(s.id);
                              setSName(s.name);
                              setSMin(String(s.minAmount));
                              setSMax(String(s.maxAmount));
                            }}
                          >
                            Edit
                          </button>
                          <button
                            type="button"
                            className="btn btn-outline-warning btn-sm"
                            onClick={() => void handleToggleServiceStatus(s)}
                          >
                            {s.status.toLowerCase() === 'active' ? 'Disable' : 'Activate'}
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

      {selectedBiller && selectedService && (
        <div className="card border-info">
          <div className="card-header bg-white">
            <strong>
              Required Fields for {selectedService.name} (<code>{selectedService.id}</code>)
            </strong>
          </div>
          <div className="card-body">
            <form onSubmit={handleSaveField} className="row g-2 align-items-end mb-3">
              <div className="col-md-3">
                <label className="form-label small mb-1" htmlFor="fLabel">
                  Label (Adapter Key)
                </label>
                <input
                  id="fLabel"
                  type="text"
                  className="form-control form-control-sm"
                  value={fLabel}
                  onChange={(e) => setFLabel(e.target.value)}
                  placeholder="meterNumber / accountNumber / phoneNumber"
                  required
                />
              </div>
              <div className="col-md-2">
                <label className="form-label small mb-1" htmlFor="fType">
                  Type
                </label>
                <select
                  id="fType"
                  className="form-select form-select-sm"
                  value={fType}
                  onChange={(e) => setFType(e.target.value)}
                >
                  <option value="Text">Text</option>
                  <option value="Number">Number</option>
                </select>
              </div>
              <div className="col-md-5">
                <label className="form-label small mb-1" htmlFor="fRule">
                  Validation Rule
                </label>
                <input
                  id="fRule"
                  type="text"
                  className="form-control form-control-sm"
                  value={fRule}
                  onChange={(e) => setFRule(e.target.value)}
                  placeholder="Required min length 3 max length 40"
                  required
                />
              </div>
              <div className="col-md-2 d-flex gap-1">
                <button type="submit" className="btn btn-primary btn-sm flex-grow-1" disabled={busy}>
                  {editingFieldId ? 'Update' : 'Add'}
                </button>
                {editingFieldId && (
                  <button
                    type="button"
                    className="btn btn-outline-secondary btn-sm"
                    onClick={() => {
                      setEditingFieldId(null);
                      setFLabel('');
                    }}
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
                    <th>Label</th>
                    <th>Type</th>
                    <th>Validation Rule</th>
                    <th>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {fields.length === 0 ? (
                    <tr>
                      <td colSpan={4} className="text-center text-muted py-2">
                        No required fields configured for this service.
                      </td>
                    </tr>
                  ) : (
                    fields.map((f) => (
                      <tr key={f.id}>
                        <td>
                          <code>{f.label}</code>
                        </td>
                        <td>{f.type}</td>
                        <td className="small">{f.validationRule}</td>
                        <td className="text-nowrap">
                          <button
                            type="button"
                            className="btn btn-outline-secondary btn-sm me-1"
                            onClick={() => {
                              setEditingFieldId(f.id);
                              setFLabel(f.label);
                              setFType(f.type);
                              setFRule(f.validationRule);
                            }}
                          >
                            Edit
                          </button>
                          <button
                            type="button"
                            className="btn btn-outline-danger btn-sm"
                            onClick={() => void handleDeleteField(f.id)}
                          >
                            Delete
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
    </div>
  );
}
