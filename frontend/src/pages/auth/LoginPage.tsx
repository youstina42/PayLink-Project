import React, { useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { extractApiError } from '../../api/client';
import type { CreateAccessTokenRequest } from '../../api/types';
import { defaultRouteForRole, useAuth } from '../../auth/AuthContext';

type IdentifierType = 'email' | 'mobile' | 'userId';

export function LoginPage() {
  const { loginWithCredentials } = useAuth();
  const navigate = useNavigate();

  const [identifierType, setIdentifierType] = useState<IdentifierType>('email');
  const [identifierValue, setIdentifierValue] = useState('');
  const [password, setPassword] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);

    const trimmed = identifierValue.trim();
    if (!trimmed || !password) {
      setError('Identifier and password are required.');
      return;
    }

    const request: CreateAccessTokenRequest = { password };
    if (identifierType === 'email') {
      request.emailAddress = trimmed;
    } else if (identifierType === 'mobile') {
      request.mobileNumber = trimmed;
    } else {
      request.userId = trimmed;
    }

    setSubmitting(true);
    try {
      const me = await loginWithCredentials(request);
      navigate(defaultRouteForRole(me.role), { replace: true });
    } catch (err) {
      setError(extractApiError(err));
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className="row justify-content-center pl-auth-wrap">
      <div className="col-md-6 col-lg-5">
        <div className="pl-auth-brand">
          <img src="/paylink-logo.svg" alt="PayLink" width="48" height="48" />
          <h4 className="mb-1">Sign In to PayLink</h4>
          <p className="text-muted small mb-0">
            Access your customer wallet, agent terminal, or staff console.
          </p>
        </div>

        <div className="card pl-auth-card">
          <div className="card-body p-4">
            {error && <div className="alert alert-danger">{error}</div>}

            <form onSubmit={handleSubmit}>
              <div className="mb-3">
                <label className="form-label" htmlFor="identifierType">
                  Login Identifier Type
                </label>
                <select
                  id="identifierType"
                  className="form-select"
                  value={identifierType}
                  onChange={(e) => setIdentifierType(e.target.value as IdentifierType)}
                >
                  <option value="email">Customer Email Address</option>
                  <option value="mobile">Customer Mobile Number (E.164)</option>
                  <option value="userId">User ID (GUID — all roles)</option>
                </select>
                <div className="form-text">
                  Customers can sign in with Email, Mobile Number, or User ID. Agent, Support, and
                  Admin accounts sign in with User ID.
                </div>
              </div>

              <div className="mb-3">
                <label className="form-label" htmlFor="identifierValue">
                  {identifierType === 'email'
                    ? 'Email Address'
                    : identifierType === 'mobile'
                      ? 'Mobile Number (e.g. +201012345678)'
                      : 'User ID (GUID)'}
                </label>
                <input
                  id="identifierValue"
                  type={identifierType === 'email' ? 'email' : 'text'}
                  className="form-control"
                  value={identifierValue}
                  onChange={(e) => setIdentifierValue(e.target.value)}
                  placeholder={
                    identifierType === 'email'
                      ? 'customer@example.com'
                      : identifierType === 'mobile'
                        ? '+201012345678'
                        : '00000000-0000-0000-0000-000000000000'
                  }
                  required
                />
              </div>

              <div className="mb-3">
                <label className="form-label" htmlFor="password">
                  Password
                </label>
                <input
                  id="password"
                  type="password"
                  className="form-control"
                  value={password}
                  onChange={(e) => setPassword(e.target.value)}
                  required
                />
              </div>

              <button type="submit" className="btn btn-primary w-100" disabled={submitting}>
                {submitting ? 'Signing in...' : 'Sign In'}
              </button>
            </form>

            <hr />
            <div className="text-center small">
              New customer? <Link to="/register">Register a customer account</Link>
            </div>
          </div>
        </div>
      </div>
    </div>
  );
}
