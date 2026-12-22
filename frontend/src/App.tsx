import React from 'react';
import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AuthProvider, useAuth } from './context/AuthContext';
import { Layout } from './components/Layout';
import { LoginPage } from './pages/LoginPage';
import { DashboardPage } from './pages/DashboardPage';
import { StocksPage } from './pages/StocksPage';
import { OrdersPage } from './pages/OrdersPage';
import { OptimizePage } from './pages/OptimizePage';
import { JobHistoryPage } from './pages/JobHistoryPage';
import { OperatorPage } from './pages/OperatorPage';
import { MasterDataPage } from './pages/MasterDataPage';
import { canRunOptimization } from './lib/rbac';

const ProtectedRoute: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const { user, loading } = useAuth();
  if (loading) {
    return (
      <div className="min-h-screen flex items-center justify-center text-sm text-slate-500">
        Oturum doğrulanıyor...
      </div>
    );
  }
  if (!user) return <Navigate to="/login" replace />;
  return <>{children}</>;
};

const PlannerOrAdminRoute: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const { user } = useAuth();
  if (!canRunOptimization(user?.role)) {
    return <Navigate to="/jobs" replace />;
  }
  return <>{children}</>;
};

export const App: React.FC = () => {
  return (
    <AuthProvider>
      <BrowserRouter>
        <Routes>
          <Route path="/login" element={<LoginPage />} />
          <Route
            path="/"
            element={
              <ProtectedRoute>
                <Layout />
              </ProtectedRoute>
            }
          >
            <Route index element={<DashboardPage />} />
            <Route path="stocks" element={<StocksPage />} />
            <Route path="orders" element={<OrdersPage />} />
            <Route
              path="optimize"
              element={
                <PlannerOrAdminRoute>
                  <OptimizePage />
                </PlannerOrAdminRoute>
              }
            />
            <Route path="operator" element={<OperatorPage />} />
            <Route path="jobs" element={<JobHistoryPage />} />
            <Route path="master-data" element={<MasterDataPage />} />
          </Route>
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
      </BrowserRouter>
    </AuthProvider>
  );
};

export default App;
