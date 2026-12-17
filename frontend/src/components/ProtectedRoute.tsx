import React from 'react';
import { Navigate } from 'react-router-dom';
import { defaultRouteForRole, normalizeRole, useAuth, type RoleCategory } from '../auth/AuthContext';

interface ProtectedRouteProps {
  allowedRoles: RoleCategory[];
  children: React.ReactNode;
}

export function ProtectedRoute({ allowedRoles, children }: ProtectedRouteProps) {
  const { user, loading } = useAuth();

  if (loading) {
    return (
      <div className="container py-5 text-center">
        <div className="spinner-border text-primary" role="status" />
        <p className="mt-2 text-muted">Restoring session...</p>
      </div>
    );
  }

  if (!user) {
    return <Navigate to="/login" replace />;
  }

  const category = normalizeRole(user.role);
  if (!category || !allowedRoles.includes(category)) {
    return <Navigate to={defaultRouteForRole(user.role)} replace />;
  }

  return <>{children}</>;
}
