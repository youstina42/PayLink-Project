import React from 'react';
import { Link, NavLink, useNavigate } from 'react-router-dom';
import { defaultRouteForRole, normalizeRole, useAuth } from '../auth/AuthContext';
import { API_BASE_URL } from '../api/client';

interface NavItem {
  to: string;
  label: string;
}

function getNavItems(role: string): NavItem[] {
  switch (normalizeRole(role)) {
    case 'Customer':
      return [
        { to: '/customer/overview', label: 'Wallet & Profile' },
        { to: '/customer/pay', label: 'Pay Bill' },
        { to: '/customer/payments', label: 'Payments' },
        { to: '/customer/refunds-notifications', label: 'Refunds & Notifications' },
      ];
    case 'Agent':
      return [
        { to: '/agent/terminal', label: 'Agent Terminal' },
        { to: '/agent/payments', label: 'Payments & Commissions' },
      ];
    case 'Support':
      return [
        { to: '/support/customers', label: 'Customers' },
        { to: '/support/payments', label: 'Payments' },
        { to: '/support/refunds', label: 'Refunds' },
        { to: '/support/reconciliation', label: 'Reconciliation' },
        { to: '/support/audit-logs', label: 'Audit Logs' },
      ];
    case 'Admin':
      return [
        { to: '/admin/daily-totals', label: 'Daily Totals' },
        { to: '/admin/billers', label: 'Billers' },
        { to: '/admin/fees-limits', label: 'Fees & Limits' },
        { to: '/support/customers', label: 'Customers' },
        { to: '/support/payments', label: 'Payments' },
        { to: '/support/refunds', label: 'Refunds' },
        { to: '/support/reconciliation', label: 'Reconciliation' },
        { to: '/support/audit-logs', label: 'Audit Logs' },
      ];
    default:
      return [];
  }
}

export function Layout({ children }: { children: React.ReactNode }) {
  const { user, logout } = useAuth();
  const navigate = useNavigate();

  const handleLogout = () => {
    logout();
    navigate('/login', { replace: true });
  };

  const navItems = user ? getNavItems(user.role) : [];

  return (
    <div className="min-vh-100 d-flex flex-column">
      <nav className="navbar navbar-expand-lg navbar-dark pl-navbar">
        <div className="container-fluid">
          <Link
            className="navbar-brand fw-semibold d-flex align-items-center gap-2"
            to={user ? defaultRouteForRole(user.role) : '/login'}
          >
            <img src="/paylink-logo.svg" alt="" width="28" height="28" />
            <span>PayLink</span>
          </Link>
          <div className="navbar-nav me-auto flex-row flex-wrap gap-1">
            {navItems.map((item) => (
              <NavLink
                key={item.to}
                to={item.to}
                className={({ isActive }) => `nav-link${isActive ? ' active' : ''}`}
              >
                {item.label}
              </NavLink>
            ))}
          </div>
          <div className="d-flex align-items-center gap-3">
            {user ? (
              <>
                <span className="text-light small">
                  <strong>{user.name}</strong>{' '}
                  <span className="badge pl-role-badge ms-1">{user.role}</span>
                </span>
                <button
                  type="button"
                  className="btn btn-outline-light btn-sm"
                  onClick={handleLogout}
                >
                  Logout
                </button>
              </>
            ) : (
              <div className="d-flex gap-2">
                <Link className="btn btn-outline-light btn-sm" to="/login">
                  Login
                </Link>
                <Link className="btn btn-success btn-sm" to="/register">
                  Register Customer
                </Link>
              </div>
            )}
          </div>
        </div>
      </nav>

      <main className="container pl-main flex-grow-1">{children}</main>

      <footer className="pl-footer py-2 px-3 small d-flex justify-content-between">
        <span>PayLink Digital Bill Payment Platform</span>
        <span>Backend: {API_BASE_URL}</span>
      </footer>
    </div>
  );
}
