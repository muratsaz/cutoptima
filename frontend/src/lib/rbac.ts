import type { UserRole } from '../types/api';

/**
 * Exact RBAC matrix aligned with backend/README.md (Phases 2–4):
 * - Admin: full access (Materials, MachineProfiles, Stocks, Orders, Optimize, Approve, Complete, PDF, History)
 * - Planner: read Materials/Machines; full CRUD on Stocks/Orders; run Optimize; Approve plans; Download PDF; read History
 * - Operator: read-only planning views; Operator workbench (view Approved/Executed plans, Complete cutting, Download PDF)
 */
export function canManageMasterData(role?: UserRole | null): boolean {
  return role === 'Admin';
}

export function canManageStocksAndOrders(role?: UserRole | null): boolean {
  return role === 'Admin' || role === 'Planner';
}

export function canRunOptimization(role?: UserRole | null): boolean {
  return role === 'Admin' || role === 'Planner';
}

export function canApprovePlan(role?: UserRole | null): boolean {
  return role === 'Admin' || role === 'Planner';
}

export function canCompletePlan(role?: UserRole | null): boolean {
  return role === 'Admin' || role === 'Operator';
}

export function canDownloadPdf(role?: UserRole | null): boolean {
  return role === 'Admin' || role === 'Planner' || role === 'Operator';
}
