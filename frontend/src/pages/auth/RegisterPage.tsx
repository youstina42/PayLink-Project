import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { extractApiError, generateUuid } from '../../api/client';
import { registerCustomer } from '../../api/endpoints';
import type { CustomerRegistrationResponse } from '../../api/types';

export function RegisterPage() {
  const [name, setName] = useState('');
  const [password, setPassword] = useState('');
  const [mobileNumber, setMobileNumber] = useState('+20');
  const [emailAddress, setEmailAddress] = useState('');
  const [operationId, setOperationId] = useState<string>(() => generateUuid());
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<CustomerRegistrationResponse | null>(null);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    setSubmitting(true);

    try {
      const response = await registerCustomer({
        name: name.trim(),
        password,
        currency: 'EGP',
        registrationOperationId: operationId,
        mobileNumber: mobileNumber.trim(),
        emailAddress: emailAddress.trim() || null,
      });
      setResult(response);
      // Prepare a new idempotency key for any subsequent registration attempt
      setOperationId(generateUuid());
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="row justify-content-center pl-auth-wrap">
      <div className="col-md-7 col-lg-6">
        <div className="pl-auth-brand">
          <img src="/paylink-logo.svg" alt="PayLink" width="48" height="48" />
          <h4 className="mb-1">Create a PayLink Account</h4>
          <p className="text-muted small mb-0">
            Register a customer profile and EGP wallet to pay bills securely.
          </p>
        </div>

        <div className="card pl-auth-card">
          <div className="card-body p-4">
            {error && <div className="alert alert-danger">{error}</div>}

            {result && (
              <div className="alert alert-success">
                <h6 className="alert-heading">Registration Succeeded</h6>
                <div className="small">
                  <div>
                    <strong>Customer ID:</strong> <code>{result.customerId}</code>
                  </div>
                  <div>
                    <strong>Account ID:</strong> <code>{result.accountId}</code>
                  </div>
                  <div>
                    <strong>Wallet ID:</strong> <code>{result.walletId}</code>
                  </div>
                  <div>
                    <strong>Verification Level:</strong> {result.verificationLevel}
                  </div>
                </div>
                <div className="mt-2">
                  <Link className="btn btn-sm btn-success" to="/login">
                    Proceed to Login
                  </Link>
                </div>
              </div>
            )}

            <form onSubmit={handleSubmit}>
              <div className="mb-3">
                <label className="form-label" htmlFor="regName">
                  Full Name
                </label>
                <input
                  id="regName"
                  type="text"
                  className="form-control"
                  value={name}
                  onChange={(e) => setName(e.target.value)}
                  required
                />
              </div>

              <div className="mb-3">
                <label className="form-label" htmlFor="regMobile">
                  Mobile Number (E.164 format)
                </label>
                <input
                  id="regMobile"
                  type="text"
                  className="form-control"
                  value={mobileNumber}
                  onChange={(e) => setMobileNumber(e.target.value)}
                  placeholder="+201012345678"
                  required
                />
                <div className="form-text">
                  Must start with <code>+</code> followed by 8-15 digits (used for login and SMS
                  notifications).
                </div>
              </div>

              <div className="mb-3">
                <label className="form-label" htmlFor="regEmail">
                  Email Address (optional)
                </label>
                <input
                  id="regEmail"
                  type="email"
                  className="form-control"
                  value={emailAddress}
                  onChange={(e) => setEmailAddress(e.target.value)}
                  placeholder="name@example.com"
                />
              </div>

              <div className="mb-3">
                <label className="form-label" htmlFor="regPassword">
                  Password
                </label>
                <input
                  id="regPassword"
                  type="password"
                  className="form-control"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  required
                />
              </div>

              <div className="mb-3 small text-muted">
                Currency: <strong>EGP</strong> | Idempotency Operation ID:{' '}
                <code>{operationId}</code>
              </div>

              <button type="submit" className="btn btn-primary w-100" disabled={submitting}>
                {submitting ? 'Registering...' : 'Register Customer'}
              </button>
            </form>

            <hr />
            <div className="text-center small">
              Already registered? <Link to="/login">Sign in</Link>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}
