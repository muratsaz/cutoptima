import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { JobResultPanel } from '../components/JobResultPanel';
import { StatusBadge } from '../components/StatusBadge';
import { canManageMasterData, canManageStocksAndOrders, canRunOptimization } from '../lib/rbac';
import type { CuttingJobDto } from '../types/api';

const PARTIAL_INCOMPARABLE_JOB: CuttingJobDto = {
  id: 'job-1',
  jobNumber: 'JOB-TEST-PARTIAL',
  machineProfileId: 'm-1',
  machineProfileName: 'Holzma 2800',
  createdByUserId: 'u-1',
  mode: 'Sheet2D',
  optimizationMode: 'MinWaste',
  maxSolveSeconds: 0.05,
  jobStatus: 'Completed',
  solverStatus: 'Partial',
  statusReason: 'Partial validated guillotine plan returned before time limit expired.',
  timeLimitReached: true,
  selectedStrategy: 'guillotine-BSSF-SAS-AREA',
  objectivePriority: 'min_waste',
  solveTimeMs: 51.2,
  totalStockUsed: 1,
  uniqueSetups: null,
  knifeChanges: null,
  totalScrapWaste: 50000,
  totalReusableRemnant: 100000,
  totalWastePercent: 12.5,
  totalEfficiencyPercent: 87.5,
  totalCost: 1200,
  baselineComparable: false,
  baselineIncomparableReason: 'Baseline and optimized plans fulfilled different order items.',
  baselineStockUsed: 1,
  baselineWastePercent: 20,
  wasteReductionPercent: null,
  baselineTotalCost: 1200,
  costSavings: null,
  costSavingsPercent: null,
  sanityCheckPassed: true,
  sanityCheckErrors: [],
  requestPayload: {},
  baselineComparison: {},
  unfulfilledOrders: [
    { order_item_id: 'ORD-ITEM-42', requested_quantity: 5, fulfilled_quantity: 2, unfulfilled_quantity: 3 },
  ],
  remnantsGenerated: [],
  createdAtUtc: '2026-12-21T12:00:00Z',
  patterns: [
    {
      id: 'pat-1',
      patternIndex: 1,
      stockItemId: 's-1',
      stockCode: 'STK-MDF-2800x2100',
      patternSignature: 'STK-MDF-2800x2100:sheet-1',
      physicalSetupKey: null,
      repeatCount: 1,
      stockWidthMm: 2800,
      stockHeightMm: 2100,
      stockLengthM: null,
      isRemnantStock: false,
      knivesUsed: null,
      wastePercent: 12.5,
      efficiencyPercent: 87.5,
      layout: {
        pieces: [
          {
            order_item_id: 'ORD-ITEM-42',
            label: 'Side Panel',
            node_id: 'N1',
            x_mm: 0,
            y_mm: 0,
            width_mm: 720,
            height_mm: 560,
            rotated: false,
          },
        ],
        used_area_mm2: 403200,
        reusable_remnant_area_mm2: 0,
        scrap_waste_area_mm2: 5476800,
      },
      cutSteps: [
        {
          step_index: 1,
          parent_node_id: 'S0',
          axis: 'vertical',
          offset_mm: 720,
          position_mm: 720,
          kerf_mm: 4,
          child_a_id: 'N1',
          child_b_id: 'N2',
          child_a_width_mm: 720,
          child_a_height_mm: 2100,
          child_b_width_mm: 2076,
          child_b_height_mm: 2100,
        },
      ],
      remnants: [],
    },
  ],
};

describe('RBAC matrix and JobResultPanel states', () => {
  it('enforces exact Admin / Planner / Operator role matrix', () => {
    expect(canManageMasterData('Admin')).toBe(true);
    expect(canManageMasterData('Planner')).toBe(false);
    expect(canManageMasterData('Operator')).toBe(false);

    expect(canManageStocksAndOrders('Admin')).toBe(true);
    expect(canManageStocksAndOrders('Planner')).toBe(true);
    expect(canManageStocksAndOrders('Operator')).toBe(false);

    expect(canRunOptimization('Admin')).toBe(true);
    expect(canRunOptimization('Planner')).toBe(true);
    expect(canRunOptimization('Operator')).toBe(false);
  });

  it('renders partial plan with timeLimitReached, unfulfilled orders, and incomparable KPI (not 0)', () => {
    render(<JobResultPanel job={PARTIAL_INCOMPARABLE_JOB} />);

    expect(screen.getByText('Kısmi Plan (Eksik Talep)')).toBeInTheDocument();
    expect(screen.getByText('Süre Sınırında Durdu')).toBeInTheDocument();
    expect(screen.getByText('ORD-ITEM-42')).toBeInTheDocument();
    expect(screen.getByText(/Baseline and optimized plans fulfilled different order items/)).toBeInTheDocument();
    expect(screen.getAllByText('Karşılaştırılamaz').length).toBeGreaterThanOrEqual(1);
    expect(screen.queryByText('+0.00 yp')).not.toBeInTheDocument();
  });

  it('renders distinct badges for transport error, infeasible, and timeout statuses', () => {
    const { rerender } = render(<StatusBadge status="TransportTimeout" />);
    expect(screen.getByText('Taşıma Zaman Aşımı (504)')).toBeInTheDocument();

    rerender(<StatusBadge status="Infeasible" />);
    expect(screen.getByText('Kanıtlanmış Çözümsüzlük')).toBeInTheDocument();

    rerender(<StatusBadge status="NoSolutionWithinTimeLimit" timeLimitReached />);
    expect(screen.getByText('Süre Doldu (Plan Yok)')).toBeInTheDocument();
  });
});
