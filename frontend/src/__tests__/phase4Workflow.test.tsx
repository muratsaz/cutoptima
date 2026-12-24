import { describe, expect, it, vi, beforeEach } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { JobResultPanel } from '../components/JobResultPanel';
import { canApprovePlan, canCompletePlan, canDownloadPdf } from '../lib/rbac';
import type { CuttingJobDto } from '../types/api';

const BASE_PARTIAL_JOB: CuttingJobDto = {
  id: 'job-p4-1',
  jobNumber: 'JOB-20261221-P4TEST',
  machineProfileId: 'm1',
  machineProfileName: 'BOPP Slitter 01',
  createdByUserId: 'u1',
  mode: 'Roll1D',
  optimizationMode: 'MinWaste',
  maxSolveSeconds: 10,
  jobStatus: 'Completed',
  productionStatus: 'Draft',
  solverStatus: 'Partial',
  statusReason: 'Partial plan verified.',
  timeLimitReached: false,
  selectedStrategy: 'ortools_cpsat',
  objectivePriority: 'min_waste',
  solveTimeMs: 42,
  totalStockUsed: 2,
  uniqueSetups: 1,
  knifeChanges: 0,
  totalScrapWaste: 40,
  totalReusableRemnant: 200,
  totalWastePercent: 2.5,
  totalEfficiencyPercent: 97.5,
  totalCost: 1000,
  baselineComparable: true,
  baselineIncomparableReason: null,
  baselineStockUsed: 3,
  baselineWastePercent: 8.5,
  wasteReductionPercent: 6.0,
  baselineTotalCost: 1500,
  costSavings: 500,
  costSavingsPercent: 33.3,
  sanityCheckPassed: true,
  sanityCheckErrors: [],
  requestPayload: {},
  baselineComparison: {},
  unfulfilledOrders: [
    { order_item_id: 'item-short', requested_quantity: 5, fulfilled_quantity: 3, unfulfilled_quantity: 2 },
  ],
  remnantsGenerated: [{ width_mm: 200, x_start_mm: 1380, x_end_mm: 1580, source_stock_id: 'STK-BOPP-1600' }],
  createdAtUtc: '2026-12-21T12:00:00Z',
  patterns: [
    {
      id: 'pat-1',
      patternIndex: 0,
      stockItemId: 's1',
      stockCode: 'STK-BOPP-1600',
      patternSignature: 'sig1',
      physicalSetupKey: 'k1',
      repeatCount: 2,
      stockWidthMm: 1600,
      stockHeightMm: null,
      stockLengthM: 2000,
      isRemnantStock: false,
      knivesUsed: 3,
      wastePercent: 2.5,
      efficiencyPercent: 97.5,
      layout: {
        strips: [{ order_item_id: 'item-short', label: '450mm Film', width_mm: 450, x_start_mm: 15, x_end_mm: 465 }],
        knife_positions_mm: [15, 465, 1380],
        edge_trim_left_mm: 15,
        edge_trim_right_mm: 15,
        used_width_mm: 1350,
        kerf_loss_mm: 10,
        reusable_remnant_width_mm: 200,
        scrap_waste_mm: 40,
      },
      cutSteps: [],
      remnants: [{ width_mm: 200, x_start_mm: 1380, x_end_mm: 1580, source_stock_id: 'STK-BOPP-1600' }],
    },
  ],
  reservations: [],
  stockMovements: [],
};

describe('Phase 4 Plan Approval, Operator Completion & PDF UI', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    sessionStorage.clear();
  });

  it('enforces Phase 4 RBAC helpers for Admin, Planner, and Operator', () => {
    expect(canApprovePlan('Admin')).toBe(true);
    expect(canApprovePlan('Planner')).toBe(true);
    expect(canApprovePlan('Operator')).toBe(false);

    expect(canCompletePlan('Admin')).toBe(true);
    expect(canCompletePlan('Planner')).toBe(false);
    expect(canCompletePlan('Operator')).toBe(true);

    expect(canDownloadPdf('Admin')).toBe(true);
    expect(canDownloadPdf('Planner')).toBe(true);
    expect(canDownloadPdf('Operator')).toBe(true);
  });

  it('Planner sees unfulfilled partial warning and approves Draft plan via POST /approve; Operator cannot approve', async () => {
    const approvedJob: CuttingJobDto = {
      ...BASE_PARTIAL_JOB,
      productionStatus: 'Approved',
      reservations: [
        {
          id: 'res-1',
          stockItemId: 's1',
          stockCode: 'STK-BOPP-1600',
          quantity: 2,
          status: 'Reserved',
          reservedAtUtc: '2026-12-21T12:05:00Z',
          consumedAtUtc: null,
        },
      ],
    };

    const fetchMock = vi.fn().mockResolvedValue(
      new Response(JSON.stringify(approvedJob), { status: 200, headers: { 'Content-Type': 'application/json' } })
    );
    vi.stubGlobal('fetch', fetchMock);

    // Operator on Draft job: NO Approve button, NO Complete button, NO PDF button
    const { unmount } = render(<JobResultPanel job={BASE_PARTIAL_JOB} userRole="Operator" />);
    expect(screen.queryByRole('button', { name: /Planı Onayla/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Kesimi Tamamla/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /PDF İndir/i })).not.toBeInTheDocument();
    unmount();

    // Planner on Draft partial job: sees unfulfilled warning before approving
    const onUpdated = vi.fn();
    render(<JobResultPanel job={BASE_PARTIAL_JOB} userRole="Planner" onJobUpdated={onUpdated} />);
    expect(screen.getByText(/Onay Öncesi Kontrol/i)).toBeInTheDocument();
    expect(screen.getByText('item-short')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Planı Onayla/i }));
    await waitFor(() => expect(onUpdated).toHaveBeenCalledWith(approvedJob));
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/cutting-jobs/job-p4-1/approve',
      expect.objectContaining({ method: 'POST' })
    );
  });

  it('Operator sees PDF and Complete buttons on Approved job and completes cutting via POST /complete', async () => {
    const approvedJob: CuttingJobDto = {
      ...BASE_PARTIAL_JOB,
      productionStatus: 'Approved',
      reservations: [
        {
          id: 'res-1',
          stockItemId: 's1',
          stockCode: 'STK-BOPP-1600',
          quantity: 2,
          status: 'Reserved',
          reservedAtUtc: '2026-12-21T12:05:00Z',
          consumedAtUtc: null,
        },
      ],
    };
    const executedJob: CuttingJobDto = {
      ...approvedJob,
      productionStatus: 'Executed',
      reservations: [{ ...approvedJob.reservations![0], status: 'Consumed', consumedAtUtc: '2026-12-21T12:15:00Z' }],
      stockMovements: [
        {
          id: 'mov-1',
          stockItemId: 'rem-1',
          stockCode: 'REM-P4TEST-01',
          movementType: 'RemnantCreated',
          quantity: 2,
          sourceStockItemId: 's1',
          performedByUserId: 'op-1',
          notes: 'Recovered 2x 1D remnant',
          occurredAtUtc: '2026-12-21T12:15:00Z',
        },
      ],
    };

    const fetchMock = vi.fn().mockResolvedValue(
      new Response(JSON.stringify(executedJob), { status: 200, headers: { 'Content-Type': 'application/json' } })
    );
    vi.stubGlobal('fetch', fetchMock);

    const onUpdated = vi.fn();
    render(<JobResultPanel job={approvedJob} userRole="Operator" onJobUpdated={onUpdated} />);
    expect(screen.getByRole('button', { name: /Üretim Emri PDF İndir/i })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Kesimi Tamamla/i })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /Kesimi Tamamla/i }));
    await waitFor(() => expect(onUpdated).toHaveBeenCalledWith(executedJob));
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/cutting-jobs/job-p4-1/complete',
      expect.objectContaining({ method: 'POST' })
    );
  });

  it('Planner can cancel an Approved plan via POST /cancel; Operator does not see Cancel button', async () => {
    const approvedJob: CuttingJobDto = {
      ...BASE_PARTIAL_JOB,
      productionStatus: 'Approved',
      reservations: [
        {
          id: 'res-1',
          stockItemId: 's1',
          stockCode: 'STK-BOPP-1600',
          quantity: 2,
          status: 'Reserved',
          reservedAtUtc: '2026-12-21T12:05:00Z',
          consumedAtUtc: null,
        },
      ],
    };
    const cancelledJob: CuttingJobDto = {
      ...approvedJob,
      productionStatus: 'Draft',
      reservations: [],
    };

    const fetchMock = vi.fn().mockResolvedValue(
      new Response(JSON.stringify(cancelledJob), { status: 200, headers: { 'Content-Type': 'application/json' } })
    );
    vi.stubGlobal('fetch', fetchMock);

    const { unmount } = render(<JobResultPanel job={approvedJob} userRole="Operator" />);
    expect(screen.queryByRole('button', { name: /Onayı İptal Et/i })).not.toBeInTheDocument();
    unmount();

    const onUpdated = vi.fn();
    render(<JobResultPanel job={approvedJob} userRole="Planner" onJobUpdated={onUpdated} />);
    fireEvent.click(screen.getByRole('button', { name: /Onayı İptal Et/i }));
    await waitFor(() => expect(onUpdated).toHaveBeenCalledWith(cancelledJob));
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/cutting-jobs/job-p4-1/cancel',
      expect.objectContaining({ method: 'POST' })
    );
  });
});
