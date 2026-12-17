import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AuthProvider, defaultRouteForRole, useAuth } from './auth/AuthContext';
import { Layout } from './components/Layout';
import { ProtectedRoute } from './components/ProtectedRoute';
import { AdminBillersPage } from './pages/admin/AdminBillersPage';
import { AdminDailyTotalsPage } from './pages/admin/AdminDailyTotalsPage';
import { AdminFeesAndLimitsPage } from './pages/admin/AdminFeesAndLimitsPage';
import { AgentPaymentsPage } from './pages/agent/AgentPaymentsPage';
import { AgentTerminalPage } from './pages/agent/AgentTerminalPage';
import { LoginPage } from './pages/auth/LoginPage';
import { RegisterPage } from './pages/auth/RegisterPage';
import { CustomerOverviewPage } from './pages/customer/CustomerOverviewPage';
import { CustomerPayBillPage } from './pages/customer/CustomerPayBillPage';
import { CustomerPaymentsPage } from './pages/customer/CustomerPaymentsPage';
import { CustomerRefundsAndNotificationsPage } from './pages/customer/CustomerRefundsAndNotificationsPage';
import { SupportAuditLogsPage } from './pages/support/SupportAuditLogsPage';
import { SupportCustomersPage } from './pages/support/SupportCustomersPage';
import { SupportPaymentsPage } from './pages/support/SupportPaymentsPage';
import { SupportReconciliationPage } from './pages/support/SupportReconciliationPage';
import { SupportRefundsPage } from './pages/support/SupportRefundsPage';

function HomeRedirect() {
  const { user, loading } = useAuth();
  if (loading) {
    return (
      <div className="container py-5 text-center">
        <div className="spinner-border text-primary" role="status" />
      </div>
    );
  }
  return <Navigate to={user ? defaultRouteForRole(user.role) : '/login'} replace />;
}

export function App() {
  return (
    <AuthProvider>
      <BrowserRouter>
        <Layout>
          <Routes>
            <Route path="/" element={<HomeRedirect />} />
            <Route path="/login" element={<LoginPage />} />
            <Route path="/register" element={<RegisterPage />} />

            {/* Customer */}
            <Route
              path="/customer/overview"
              element={
                <ProtectedRoute allowedRoles={['Customer']}>
                  <CustomerOverviewPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/customer/pay"
              element={
                <ProtectedRoute allowedRoles={['Customer']}>
                  <CustomerPayBillPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/customer/payments"
              element={
                <ProtectedRoute allowedRoles={['Customer']}>
                  <CustomerPaymentsPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/customer/refunds-notifications"
              element={
                <ProtectedRoute allowedRoles={['Customer']}>
                  <CustomerRefundsAndNotificationsPage />
                </ProtectedRoute>
              }
            />

            {/* Agent */}
            <Route
              path="/agent/terminal"
              element={
                <ProtectedRoute allowedRoles={['Agent']}>
                  <AgentTerminalPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/agent/payments"
              element={
                <ProtectedRoute allowedRoles={['Agent']}>
                  <AgentPaymentsPage />
                </ProtectedRoute>
              }
            />

            {/* Support & Admin shared routes */}
            <Route
              path="/support/customers"
              element={
                <ProtectedRoute allowedRoles={['Support', 'Admin']}>
                  <SupportCustomersPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/support/payments"
              element={
                <ProtectedRoute allowedRoles={['Support', 'Admin']}>
                  <SupportPaymentsPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/support/refunds"
              element={
                <ProtectedRoute allowedRoles={['Support', 'Admin']}>
                  <SupportRefundsPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/support/reconciliation"
              element={
                <ProtectedRoute allowedRoles={['Support', 'Admin']}>
                  <SupportReconciliationPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/support/audit-logs"
              element={
                <ProtectedRoute allowedRoles={['Support', 'Admin']}>
                  <SupportAuditLogsPage />
                </ProtectedRoute>
              }
            />

            {/* Admin-only routes */}
            <Route
              path="/admin/daily-totals"
              element={
                <ProtectedRoute allowedRoles={['Admin']}>
                  <AdminDailyTotalsPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/admin/billers"
              element={
                <ProtectedRoute allowedRoles={['Admin']}>
                  <AdminBillersPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/admin/fees-limits"
              element={
                <ProtectedRoute allowedRoles={['Admin']}>
                  <AdminFeesAndLimitsPage />
                </ProtectedRoute>
              }
            />

            <Route path="*" element={<HomeRedirect />} />
          </Routes>
        </Layout>
      </BrowserRouter>
    </AuthProvider>
  );
}

export default App;
