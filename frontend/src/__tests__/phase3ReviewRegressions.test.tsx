import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import writeXlsxFile from 'write-excel-file/universal-single-thread';
import { CuttingMap2D, computeSubSheetBounds } from '../components/CuttingMap2D';
import { JobResultPanel } from '../components/JobResultPanel';
import { DashboardPage } from '../pages/DashboardPage';
import { OptimizePage } from '../pages/OptimizePage';
import { OrdersPage } from '../pages/OrdersPage';
import { parseDueDateUtc, readSpreadsheetRows, validateOrderRows } from '../lib/bulkImport';
import * as AuthContextModule from '../context/AuthContext';
import type { CuttingJobDto, CuttingPatternDto, MaterialTypeDto, OrderDto } from '../types/api';

const MATERIALS: MaterialTypeDto[] = [
  {
    id: 'mat-bopp',
    code: 'MAT-BOPP-30',
    name: 'BOPP Film',
    unitPrice: 450,
    thicknessOrGrammage: 30,
    unit: 'micron',
    createdAtUtc: '2026-01-01T00:00:00Z',
  },
  {
    id: 'mat-mdf',
    code: 'MAT-MDF-18',
    name: 'MDF 18mm',
    unitPrice: 1200,
    thicknessOrGrammage: 18,
    unit: 'mm',
    createdAtUtc: '2026-01-01T00:00:00Z',
  },
];

function makeJob(overrides: Partial<CuttingJobDto>): CuttingJobDto {
  return {
    id: 'job-default',
    jobNumber: 'JOB-001',
    machineProfileId: 'm-1',
    machineProfileName: 'Machine 1',
    createdByUserId: 'u-1',
    mode: 'Roll1D',
    optimizationMode: 'MinWaste',
    maxSolveSeconds: 10,
    jobStatus: 'Completed',
    solverStatus: 'Optimal',
    statusReason: 'OK',
    timeLimitReached: false,
    selectedStrategy: 'OR-Tools CP-SAT',
    objectivePriority: 'min_waste',
    solveTimeMs: 12,
    totalStockUsed: 3,
    uniqueSetups: 2,
    knifeChanges: 1,
    totalScrapWaste: 100,
    totalReusableRemnant: 400,
    totalWastePercent: 4.5,
    totalEfficiencyPercent: 95.5,
    totalCost: 1350,
    baselineComparable: true,
    baselineIncomparableReason: null,
    baselineStockUsed: 4,
    baselineWastePercent: 12.0,
    wasteReductionPercent: 7.5,
    baselineTotalCost: 1800,
    costSavings: 450,
    costSavingsPercent: 25,
    sanityCheckPassed: true,
    sanityCheckErrors: [],
    requestPayload: {},
    baselineComparison: {},
    unfulfilledOrders: [],
    remnantsGenerated: [],
    createdAtUtc: '2026-12-21T12:00:00Z',
    patterns: [],
    ...overrides,
  };
}

describe('Phase 3 Review Regressions (Findings 1–6)', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  // -------------------------------------------------------------------------
  // Finding 1: Default 10s & decimal 0.05s submit cleanly; out-of-range rejected
  // -------------------------------------------------------------------------
  it('Finding 1: OptimizePage submits default 10s and decimal 0.05s, rejects out-of-range values', async () => {
    const optimizeBodies: unknown[] = [];

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/machine-profiles') {
          return new Response(
            JSON.stringify([
              { id: 'm1d', code: 'M1', name: 'Slitter 1D', mode: 'Roll1D', kerfMm: 2, edgeTrimLeftMm: 10, edgeTrimRightMm: 10, maxKnives: 6, edgeTrimsCountTowardMaxKnives: true, edgeTrim2DMm: 0, minRemnantWidthMm: 300, minRemnantHeightMm: 0 },
            ]),
            { status: 200 }
          );
        }
        if (url === '/api/stocks') {
          return new Response(
            JSON.stringify([
              { id: 's1', code: 'STK-1', materialTypeId: 'mat-bopp', materialTypeName: 'BOPP', mode: 'Roll1D', widthMm: 1600, heightMm: null, rollLengthM: 2000, quantity: 10, unitCost: 450, isRemnant: false, status: 'Available' },
            ]),
            { status: 200 }
          );
        }
        if (url === '/api/orders') {
          return new Response(
            JSON.stringify([
              { id: 'o1', orderNumber: 'ORD-1', customerName: 'Test', dueDateUtc: '2027-01-10T00:00:00Z', materialTypeId: 'mat-bopp', materialTypeName: 'BOPP', mode: 'Roll1D', notes: null, items: [{ id: 'i1', label: 'Strip', widthMm: 400, heightMm: null, requiredLengthM: 2000, quantity: 2, allowRotation: true, priority: 1 }] },
            ]),
            { status: 200 }
          );
        }
        if (url === '/api/cutting-jobs/optimize') {
          optimizeBodies.push(JSON.parse(String(init?.body)));
          return new Response(JSON.stringify(makeJob({ id: 'j-opt' })), { status: 201 });
        }
        return new Response('[]', { status: 200 });
      })
    );

    render(<OptimizePage />);

    const stockCheckbox = await screen.findByText('STK-1');
    fireEvent.click(stockCheckbox);
    fireEvent.click(screen.getByText('ORD-1'));

    const submitBtn = screen.getByRole('button', { name: /Optimizasyonu Çalıştır/i });
    expect(submitBtn).not.toBeDisabled();

    // 1) Default 10s works without touching the input
    fireEvent.click(submitBtn);
    await waitFor(() => expect(optimizeBodies).toHaveLength(1));
    expect((optimizeBodies[0] as { maxSolveSeconds: number }).maxSolveSeconds).toBe(10);

    // 2) Decimal 0.05s also submits cleanly
    const secInput = screen.getByLabelText(/Maks\. Çözüm Süresi/i);
    fireEvent.change(secInput, { target: { value: '0.05' } });
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    fireEvent.click(submitBtn);
    await waitFor(() => expect(optimizeBodies).toHaveLength(2));
    expect((optimizeBodies[1] as { maxSolveSeconds: number }).maxSolveSeconds).toBe(0.05);

    // 3) Out-of-range values show inline error and disable submit
    fireEvent.change(secInput, { target: { value: '0' } });
    expect(screen.getByRole('alert')).toHaveTextContent(/0 ile 120 saniye/);
    expect(submitBtn).toBeDisabled();

    fireEvent.change(secInput, { target: { value: '125' } });
    expect(screen.getByRole('alert')).toBeInTheDocument();
    expect(submitBtn).toBeDisabled();
  });

  // -------------------------------------------------------------------------
  // Finding 2: 2D guillotine cut line strictly bounded to parent_node_id sub-sheet
  // -------------------------------------------------------------------------
  it('Finding 2: CuttingMap2D draws horizontal and vertical cut lines strictly within parent_node_id bounds', () => {
    const pattern: CuttingPatternDto = {
      id: 'pat-2d',
      patternIndex: 1,
      stockItemId: 's-mdf',
      stockCode: 'STK-MDF-2800x2100',
      patternSignature: 'STK-MDF-2800x2100:sheet-1',
      physicalSetupKey: null,
      repeatCount: 1,
      stockWidthMm: 2800,
      stockHeightMm: 2100,
      stockLengthM: null,
      isRemnantStock: false,
      knivesUsed: null,
      wastePercent: 5,
      efficiencyPercent: 95,
      layout: { pieces: [], used_area_mm2: 0, reusable_remnant_area_mm2: 0, scrap_waste_area_mm2: 0 },
      cutSteps: [
        // Step 1: vertical split of S0 (2800x2100) at x=400 -> N9 (0..400, 0..2100) and N10 (404..2800, 0..2100)
        { step_index: 1, parent_node_id: 'S0', axis: 'vertical', offset_mm: 400, position_mm: 400, kerf_mm: 4, child_a_id: 'N9', child_b_id: 'N10', child_a_width_mm: 400, child_a_height_mm: 2100, child_b_width_mm: 2396, child_b_height_mm: 2100 },
        // Step 2: horizontal split of N10 (404..2800, 0..2100) at y=900 -> N11 (404..2800, 0..900) and N12 (404..2800, 904..2100)
        { step_index: 2, parent_node_id: 'N10', axis: 'horizontal', offset_mm: 900, position_mm: 900, kerf_mm: 4, child_a_id: 'N11', child_b_id: 'N12', child_a_width_mm: 2396, child_a_height_mm: 900, child_b_width_mm: 2396, child_b_height_mm: 1196 },
        // Step 6: horizontal cut ONLY inside 400mm-wide sub-sheet N9 (0..400, 0..2100) at y=800
        { step_index: 6, parent_node_id: 'N9', axis: 'horizontal', offset_mm: 800, position_mm: 800, kerf_mm: 4, child_a_id: 'N13', child_b_id: 'N14', child_a_width_mm: 400, child_a_height_mm: 800, child_b_width_mm: 400, child_b_height_mm: 1296 },
        // Step 7: vertical cut ONLY inside 900mm-tall sub-sheet N11 (404..2800, 0..900) at x=1204 (offset 800)
        { step_index: 7, parent_node_id: 'N11', axis: 'vertical', offset_mm: 800, position_mm: 1204, kerf_mm: 4, child_a_id: 'N15', child_b_id: 'N16', child_a_width_mm: 800, child_a_height_mm: 900, child_b_width_mm: 1592, child_b_height_mm: 900 },
      ],
      remnants: [],
    };

    const bounds = computeSubSheetBounds(2800, 2100, pattern.cutSteps);
    expect(bounds.get(6)).toEqual({ x: 0, y: 0, w: 400, h: 2100 });
    expect(bounds.get(7)).toEqual({ x: 404, y: 0, w: 2396, h: 900 });

    render(<CuttingMap2D patterns={[pattern]} />);

    // Same scale formula as CuttingMap2D: canvas 780x480, pad 28
    const scale = Math.min((780 - 56) / 2800, (480 - 56) / 2100);
    const originX = (780 - 2800 * scale) / 2;
    const originY = (480 - 2100 * scale) / 2;

    // Select Step #6 (horizontal cut on 400mm sub-sheet N9)
    fireEvent.click(screen.getByRole('button', { name: /#6 Yatay @ 800 mm/i }));
    const hLine = screen.getByTestId('active-guillotine-cut');
    expect(Number(hLine.getAttribute('x1'))).toBeCloseTo(originX + 0 * scale, 2);
    expect(Number(hLine.getAttribute('x2'))).toBeCloseTo(originX + 400 * scale, 2);
    // Must NOT span the full 2800mm mother sheet!
    expect(Number(hLine.getAttribute('x2')) - Number(hLine.getAttribute('x1'))).toBeCloseTo(400 * scale, 2);

    // Select Step #7 (vertical cut on 900mm-tall sub-sheet N11)
    fireEvent.click(screen.getByRole('button', { name: /#7 Dikey @ 1204 mm/i }));
    const vLine = screen.getByTestId('active-guillotine-cut');
    expect(Number(vLine.getAttribute('x1'))).toBeCloseTo(originX + 1204 * scale, 2);
    expect(Number(vLine.getAttribute('y1'))).toBeCloseTo(originY + (2100 - 900) * scale, 2);
    expect(Number(vLine.getAttribute('y2'))).toBeCloseTo(originY + 2100 * scale, 2);
  });

  // -------------------------------------------------------------------------
  // Finding 3: OrdersPage supports editing via PUT for Planner; read-only for Operator
  // -------------------------------------------------------------------------
  it('Finding 3: Planner edits existing order via PUT preserving 1D length / 2D rotation; Operator sees no Edit button', async () => {
    const existingOrder: OrderDto = {
      id: 'ord-2d-1',
      orderNumber: 'ORD-2D-001',
      customerName: 'Anatolia',
      dueDateUtc: '2027-01-10T00:00:00.000Z',
      materialTypeId: 'mat-mdf',
      materialTypeName: 'MDF 18mm',
      mode: 'Sheet2D',
      notes: 'Note',
      items: [
        { id: 'it-1', label: 'Door', widthMm: 600, heightMm: 900, requiredLengthM: null, quantity: 4, allowRotation: false, priority: 1 },
      ],
    };

    let putPayload: unknown = null;
    let putUrl = '';

    vi.spyOn(AuthContextModule, 'useAuth').mockReturnValue({
      user: { id: 'u-p', username: 'planner', email: 'p@c.local', fullName: 'Planner', role: 'Planner' },
      loading: false,
      login: vi.fn(),
      logout: vi.fn(),
    });

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/orders' && (!init?.method || init.method === 'GET')) {
          return new Response(JSON.stringify([existingOrder]), { status: 200 });
        }
        if (url === '/api/materials') {
          return new Response(JSON.stringify(MATERIALS), { status: 200 });
        }
        if (url === '/api/orders/ord-2d-1' && init?.method === 'PUT') {
          putUrl = url;
          putPayload = JSON.parse(String(init.body));
          existingOrder.items[0].quantity = 9;
          return new Response(JSON.stringify(existingOrder), { status: 200 });
        }
        return new Response('[]', { status: 200 });
      })
    );

    const { unmount } = render(<OrdersPage />);
    const editBtn = await screen.findByRole('button', { name: /Düzenle/i });
    fireEvent.click(editBtn);

    expect(screen.getByText(/Sipariş Düzenle: ORD-2D-001/)).toBeInTheDocument();
    // Change quantity from 4 to 9
    const qtyInputs = screen.getAllByRole('spinbutton');
    const qtyInput = qtyInputs.find((el) => (el as HTMLInputElement).value === '4')!;
    fireEvent.change(qtyInput, { target: { value: '9' } });

    fireEvent.click(screen.getByRole('button', { name: /Siparişi Kaydet/i }));

    await waitFor(() => expect(putUrl).toBe('/api/orders/ord-2d-1'));
    const body = putPayload as { items: { quantity: number; allowRotation: boolean; heightMm: number }[] };
    expect(body.items[0].quantity).toBe(9);
    expect(body.items[0].allowRotation).toBe(false);
    expect(body.items[0].heightMm).toBe(900);
    unmount();

    // Operator must NOT see Edit / Create / Import buttons
    vi.spyOn(AuthContextModule, 'useAuth').mockReturnValue({
      user: { id: 'u-op', username: 'operator', email: 'o@c.local', fullName: 'Operator', role: 'Operator' },
      loading: false,
      login: vi.fn(),
      logout: vi.fn(),
    });
    render(<OrdersPage />);
    await screen.findByText('ORD-2D-001');
    expect(screen.queryByRole('button', { name: /Düzenle/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Yeni Sipariş/i })).not.toBeInTheDocument();
  });

  // -------------------------------------------------------------------------
  // Finding 4 & 6: Real binary .xlsx date cell (10.01.2027), CSV ISO, invalid date, corrupt .xlsx
  // -------------------------------------------------------------------------
  it('Finding 4 & 6: parses real Excel date cell 10.01.2027 without timezone shift, validates CSV & rejects corrupt xlsx', async () => {
    // 1) Generate a genuine binary .xlsx file with a real Excel Date cell (2027-01-10)
    const arrayBuffer = await writeXlsxFile([
      [
        { value: 'OrderNumber', type: String },
        { value: 'CustomerName', type: String },
        { value: 'MaterialCode', type: String },
        { value: 'Mode', type: String },
        { value: 'Label', type: String },
        { value: 'WidthMm', type: String },
        { value: 'HeightMm', type: String },
        { value: 'Quantity', type: String },
        { value: 'AllowRotation', type: String },
        { value: 'DueDate', type: String },
      ],
      [
        { value: 'ORD-XLSX-DATE', type: String },
        { value: 'Excel Corp', type: String },
        { value: 'MAT-MDF-18', type: String },
        { value: 'Sheet2D', type: String },
        { value: 'Panel', type: String },
        { value: 500, type: Number },
        { value: 400, type: Number },
        { value: 2, type: Number },
        { value: false, type: Boolean },
        { value: new Date(Date.UTC(2027, 0, 10)), type: Date, format: 'dd.mm.yyyy' },
      ],
    ]).toArrayBuffer();

    const xlsxFile = new File([arrayBuffer], 'orders.xlsx', {
      type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
    });
    const rawXlsxRows = await readSpreadsheetRows(xlsxFile);
    const parsedXlsx = validateOrderRows(rawXlsxRows, MATERIALS);
    expect(parsedXlsx).toHaveLength(1);
    expect(parsedXlsx[0].errors).toEqual({});
    expect(parsedXlsx[0].payload?.dueDateUtc).toBe('2027-01-10T00:00:00.000Z');
    expect(parsedXlsx[0].payload?.items[0].allowRotation).toBe(false);

    // 2) CSV valid ISO date + Turkish dotted date + Excel serial date + invalid date
    expect(parseDueDateUtc('2027-01-10')).toBe('2027-01-10T00:00:00.000Z');
    expect(parseDueDateUtc('10.01.2027')).toBe('2027-01-10T00:00:00.000Z');
    expect(parseDueDateUtc('46397')).toBe('2027-01-10T00:00:00.000Z');
    expect(parseDueDateUtc('2027-02-31')).toBeNull();
    expect(parseDueDateUtc('not-a-date')).toBeNull();

    const csvContent = [
      'OrderNumber,CustomerName,MaterialCode,Mode,Label,WidthMm,HeightMm,Quantity,DueDate',
      'ORD-CSV-OK,Alpha,MAT-MDF-18,Sheet2D,P1,400,500,2,2027-01-10',
      'ORD-CSV-BAD,Beta,MAT-MDF-18,Sheet2D,P2,400,500,2,2027-02-31',
    ].join('\n');
    const csvFile = new File([csvContent], 'orders.csv', { type: 'text/csv' });
    const parsedCsv = validateOrderRows(await readSpreadsheetRows(csvFile), MATERIALS);
    expect(parsedCsv[0].payload?.dueDateUtc).toBe('2027-01-10T00:00:00.000Z');
    expect(parsedCsv[1].payload).toBeNull();
    expect(parsedCsv[1].errors.dueDate).toBeDefined();

    // 3) Corrupted .xlsx file rejects cleanly
    const brokenFile = new File(['this-is-not-a-valid-zip-xlsx'], 'broken.xlsx', {
      type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
    });
    await expect(readSpreadsheetRows(brokenFile)).rejects.toThrow();
  });

  // -------------------------------------------------------------------------
  // Finding 5: Naive vs. Optimized stock usage visible in JobResultPanel & DashboardPage
  // -------------------------------------------------------------------------
  it('Finding 5: displays Naive vs Optimized stock usage (Rulo/Levha) and handles incomparable jobs without 0', async () => {
    const job1D = makeJob({
      id: 'j-1d',
      jobNumber: 'JOB-1D-CMP',
      mode: 'Roll1D',
      baselineComparable: true,
      baselineStockUsed: 4,
      totalStockUsed: 3,
    });
    const job2D = makeJob({
      id: 'j-2d',
      jobNumber: 'JOB-2D-CMP',
      mode: 'Sheet2D',
      baselineComparable: true,
      baselineStockUsed: 2,
      totalStockUsed: 1,
    });
    const jobIncomp = makeJob({
      id: 'j-inc',
      jobNumber: 'JOB-INC',
      mode: 'Sheet2D',
      baselineComparable: false,
      baselineIncomparableReason: 'Farklı sipariş kalemleri karşılandı.',
      baselineStockUsed: 0,
      totalStockUsed: 1,
      wasteReductionPercent: null,
      costSavings: null,
      costSavingsPercent: null,
    });

    // Check JobResultPanel for 1D & 2D
    const { rerender, unmount } = render(<JobResultPanel job={job1D} />);
    expect(screen.getByText(/Naif: 4 Rulo → Opt: 3 Rulo/)).toBeInTheDocument();

    rerender(<JobResultPanel job={job2D} />);
    expect(screen.getByText(/Naif: 2 Levha → Opt: 1 Levha/)).toBeInTheDocument();
    unmount();

    // Check DashboardPage with mode filter & incomparable job
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => new Response(JSON.stringify([job1D, job2D, jobIncomp]), { status: 200 }))
    );

    render(<DashboardPage />);
    expect(await screen.findByText(/Naif: 4 Rulo → Opt: 3 Rulo/)).toBeInTheDocument();
    expect(screen.getByText(/Naif: 2 Levha → Opt: 1 Levha/)).toBeInTheDocument();
    expect(screen.getByText(/Karşılaştırılamaz — Farklı sipariş kalemleri karşılandı\./)).toBeInTheDocument();

    // Mode filter: Roll1D hides 2D jobs
    fireEvent.change(screen.getByRole('combobox'), { target: { value: 'Roll1D' } });
    expect(screen.getByText(/Naif: 4 Rulo → Opt: 3 Rulo/)).toBeInTheDocument();
    expect(screen.queryByText(/Naif: 2 Levha → Opt: 1 Levha/)).not.toBeInTheDocument();
  });
});
