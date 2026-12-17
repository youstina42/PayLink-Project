import axios from 'axios';
import React, { useState } from 'react';
import { Link } from 'react-router-dom';
import { extractApiError, generateUuid } from '../../api/client';
import { registerCustomer } from '../../api/endpoints';
import type { CustomerRegistrationResponse } from '../../api/types';

type RegisterField = 'name' | 'mobileNumber' | 'emailAddress' | 'password';
type FieldErrors = Partial<Record<RegisterField, string>>;

const E164_MOBILE_PATTERN = /^\+[1-9][0-9]{7,14}$/;
const EMAIL_PATTERN = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

function validateField(field: RegisterField, value: string): string | undefined {
  switch (field) {
    case 'name': {
      if (!value.trim()) {
        return 'Full name is required.';
      }
      return undefined;
    }
    case 'mobileNumber': {
      const trimmed = value.trim();
      if (!trimmed) {
        return 'Mobile number is required.';
      }
      if (trimmed.length > 32) {
        return 'Mobile number cannot exceed 32 characters.';
      }
      if (!trimmed.startsWith('+')) {
        return 'Mobile number must start with + in international E.164 format (e.g. +201012345678).';
      }
      if (!E164_MOBILE_PATTERN.test(trimmed)) {
        return 'Mobile number must be in E.164 format: + followed by 8 to 15 digits (cannot start with +0).';
      }
      return undefined;
    }
    case 'emailAddress': {
      const trimmed = value.trim();
      if (!trimmed) {
        return undefined;
      }
      if (trimmed.length > 320) {
        return 'Email address cannot exceed 320 characters.';
      }
      if (!EMAIL_PATTERN.test(trimmed)) {
        return 'Please enter a valid email address (e.g. name@example.com).';
      }
      return undefined;
    }
    case 'password': {
      if (!value || !value.trim()) {
        return 'Password is required.';
      }
      if (value.length < 8) {
        return 'Password must contain at least 8 characters.';
      }
      return undefined;
    }
  }
}

function mapBackendFieldMessage(field: RegisterField, rawMessage: string): string {
  const lower = rawMessage.toLowerCase();
  if (field === 'mobileNumber' && lower.includes('regular expression')) {
    return 'Mobile number must be in E.164 format: + followed by 8 to 15 digits (e.g. +201012345678).';
  }
  if (field === 'emailAddress' && lower.includes('valid e-mail')) {
    return 'Please enter a valid email address (e.g. name@example.com).';
  }
  if (field === 'password' && lower.includes('required')) {
    return 'Password is required.';
  }
  if (field === 'name' && lower.includes('required')) {
    return 'Full name is required.';
  }
  return rawMessage;
}

function normalizeBackendKey(key: string): RegisterField | null {
  switch (key.trim().toLowerCase()) {
    case 'name':
      return 'name';
    case 'mobilenumber':
      return 'mobileNumber';
    case 'emailaddress':
      return 'emailAddress';
    case 'password':
      return 'password';
    default:
      return null;
  }
}

export function RegisterPage() {
  const [name, setName] = useState('');
  const [password, setPassword] = useState('');
  const [mobileNumber, setMobileNumber] = useState('+20');
  const [emailAddress, setEmailAddress] = useState('');
  const [operationId, setOperationId] = useState<string>(() => generateUuid());
  const [fieldErrors, setFieldErrors] = useState<FieldErrors>({});
  const [touched, setTouched] = useState<Partial<Record<RegisterField, boolean>>>({});
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [result, setResult] = useState<CustomerRegistrationResponse | null>(null);

  const updateFieldError = (field: RegisterField, value: string) => {
    const message = validateField(field, value);
    setFieldErrors((prev) => {
      if (!message) {
        if (!(field in prev)) return prev;
        const next = { ...prev };
        delete next[field];
        return next;
      }
      return { ...prev, [field]: message };
    });
  };

  const handleFieldChange = (field: RegisterField, value: string) => {
    if (field === 'name') setName(value);
    else if (field === 'mobileNumber') setMobileNumber(value);
    else if (field === 'emailAddress') setEmailAddress(value);
    else setPassword(value);

    if (touched[field] || fieldErrors[field]) {
      updateFieldError(field, value);
    }
  };

  const handleFieldBlur = (field: RegisterField, value: string) => {
    setTouched((prev) => ({ ...prev, [field]: true }));
    updateFieldError(field, value);
  };

  const validateAll = (): FieldErrors => {
    const errors: FieldErrors = {};
    const pairs: Array<[RegisterField, string]> = [
      ['name', name],
      ['mobileNumber', mobileNumber],
      ['emailAddress', emailAddress],
      ['password', password],
    ];
    for (const [field, value] of pairs) {
      const msg = validateField(field, value);
      if (msg) {
        errors[field] = msg;
      }
    }
    return errors;
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);

    const errors = validateAll();
    setTouched({
      name: true,
      mobileNumber: true,
      emailAddress: true,
      password: true,
    });
    setFieldErrors(errors);

    if (Object.keys(errors).length > 0) {
      return;
    }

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
      setFieldErrors({});
      setTouched({});
      // Prepare a new idempotency key for any subsequent registration attempt
      setOperationId(generateUuid());
    } catch (err) {
      if (axios.isAxiosError(err) && err.response) {
        const status = err.response.status;
        const data = err.response.data as Record<string, unknown> | undefined;

        if (status === 400 && data && typeof data === 'object') {
          const mappedErrors: FieldErrors = {};
          const unmappedMessages: string[] = [];

          if (data.errors && typeof data.errors === 'object' && !Array.isArray(data.errors)) {
            for (const [rawKey, rawMsgs] of Object.entries(
              data.errors as Record<string, unknown>,
            )) {
              const firstMsg = Array.isArray(rawMsgs) ? String(rawMsgs[0] ?? '') : String(rawMsgs);
              const field = normalizeBackendKey(rawKey);
              if (field && firstMsg) {
                mappedErrors[field] = mapBackendFieldMessage(field, firstMsg);
              } else if (firstMsg) {
                unmappedMessages.push(firstMsg);
              }
            }
          }

          if (Object.keys(mappedErrors).length > 0) {
            setFieldErrors((prev) => ({ ...prev, ...mappedErrors }));
            if (unmappedMessages.length > 0) {
              setError(unmappedMessages.join(' | '));
            }
            return;
          }

          const detail = typeof data.detail === 'string' ? data.detail : '';
          if (detail === 'The request contains invalid values.' || !detail) {
            setError(
              'Please check your registration details: full name is required, mobile number must use E.164 format (+20...), email must be valid if provided, and password must be at least 8 characters.',
            );
            return;
          }
        }

        if (status === 409) {
          setError(
            'This mobile number or email address is already registered, or this registration request has already been used.',
          );
          return;
        }
      }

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

            <form onSubmit={handleSubmit} noValidate>
              <div className="mb-3">
                <label className="form-label" htmlFor="regName">
                  Full Name
                </label>
                <input
                  id="regName"
                  type="text"
                  className={`form-control${fieldErrors.name ? ' is-invalid' : ''}`}
                  value={name}
                  onChange={(e) => handleFieldChange('name', e.target.value)}
                  onBlur={(e) => handleFieldBlur('name', e.target.value)}
                  aria-invalid={Boolean(fieldErrors.name)}
                  aria-describedby={fieldErrors.name ? 'regNameError' : undefined}
                  required
                />
                {fieldErrors.name && (
                  <div id="regNameError" className="invalid-feedback">
                    {fieldErrors.name}
                  </div>
                )}
              </div>

              <div className="mb-3">
                <label className="form-label" htmlFor="regMobile">
                  Mobile Number (E.164 format)
                </label>
                <input
                  id="regMobile"
                  type="text"
                  className={`form-control${fieldErrors.mobileNumber ? ' is-invalid' : ''}`}
                  value={mobileNumber}
                  onChange={(e) => handleFieldChange('mobileNumber', e.target.value)}
                  onBlur={(e) => handleFieldBlur('mobileNumber', e.target.value)}
                  placeholder="+201012345678"
                  aria-invalid={Boolean(fieldErrors.mobileNumber)}
                  aria-describedby={fieldErrors.mobileNumber ? 'regMobileError' : 'regMobileHelp'}
                  required
                />
                {fieldErrors.mobileNumber ? (
                  <div id="regMobileError" className="invalid-feedback">
                    {fieldErrors.mobileNumber}
                  </div>
                ) : (
                  <div id="regMobileHelp" className="form-text">
                    Must start with <code>+</code> followed by 8–15 digits (used for login and SMS
                    notifications).
                  </div>
                )}
              </div>

              <div className="mb-3">
                <label className="form-label" htmlFor="regEmail">
                  Email Address (optional)
                </label>
                <input
                  id="regEmail"
                  type="email"
                  className={`form-control${fieldErrors.emailAddress ? ' is-invalid' : ''}`}
                  value={emailAddress}
                  onChange={(e) => handleFieldChange('emailAddress', e.target.value)}
                  onBlur={(e) => handleFieldBlur('emailAddress', e.target.value)}
                  placeholder="name@example.com"
                  aria-invalid={Boolean(fieldErrors.emailAddress)}
                  aria-describedby={fieldErrors.emailAddress ? 'regEmailError' : undefined}
                />
                {fieldErrors.emailAddress && (
                  <div id="regEmailError" className="invalid-feedback">
                    {fieldErrors.emailAddress}
                  </div>
                )}
              </div>

              <div className="mb-3">
                <label className="form-label" htmlFor="regPassword">
                  Password
                </label>
                <input
                  id="regPassword"
                  type="password"
                  className={`form-control${fieldErrors.password ? ' is-invalid' : ''}`}
                  value={password}
                  onChange={(e) => handleFieldChange('password', e.target.value)}
                  onBlur={(e) => handleFieldBlur('password', e.target.value)}
                  aria-invalid={Boolean(fieldErrors.password)}
                  aria-describedby={fieldErrors.password ? 'regPasswordError' : 'regPasswordHelp'}
                  required
                />
                {fieldErrors.password ? (
                  <div id="regPasswordError" className="invalid-feedback">
                    {fieldErrors.password}
                  </div>
                ) : (
                  <div id="regPasswordHelp" className="form-text">
                    Must contain at least 8 characters.
                  </div>
                )}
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
