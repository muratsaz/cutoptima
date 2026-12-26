import fs from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import { readSpreadsheetRows, validateOrderRows, validateStockRows } from '../lib/bulkImport';
import type { MaterialTypeDto } from '../types/api';

const TEMPLATES_DIR = path.resolve(__dirname, '../../../docs/templates');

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

describe('bulkImport row and field validation', () => {
  it('validates mixed valid and invalid stock rows with exact row numbers and field errors', () => {
    const rows = [
      {
        code: 'STK-OK-1D',
        materialcode: 'MAT-BOPP-30',
        mode: 'Roll1D',
        widthmm: '1600',
        heightmm: '',
        rolllengthm: '2000',
        quantity: '5',
        unitcost: '450',
        isremnant: 'false',
      },
      {
        code: 'STK-BAD-1D',
        materialcode: 'UNKNOWN-MAT',
        mode: 'Roll1D',
        widthmm: '-50',
        heightmm: '100',
        rolllengthm: '',
        quantity: '0',
        unitcost: '100',
        isremnant: 'false',
      },
    ];

    const parsed = validateStockRows(rows, MATERIALS);
    expect(parsed).toHaveLength(2);
    expect(parsed[0].rowNumber).toBe(2);
    expect(parsed[0].payload).not.toBeNull();
    expect(parsed[0].payload?.rollLengthM).toBe(2000);
    expect(parsed[0].payload?.heightMm).toBeNull();

    expect(parsed[1].rowNumber).toBe(3);
    expect(parsed[1].payload).toBeNull();
    expect(parsed[1].errors.materialCode).toContain('UNKNOWN-MAT');
    expect(parsed[1].errors.widthMm).toBeDefined();
    expect(parsed[1].errors.rollLengthM).toBeDefined();
    expect(parsed[1].errors.heightMm).toBeDefined();
    expect(parsed[1].errors.quantity).toBeDefined();
  });

  it('preserves 1D requiredLengthM, 2D allowRotation=false, and validates Priority on order rows', () => {
    const rows = [
      {
        ordernumber: 'ORD-100',
        customername: 'Acme',
        materialcode: 'MAT-MDF-18',
        mode: 'Sheet2D',
        label: 'Locked Door',
        widthmm: '600',
        heightmm: '900',
        requiredlengthm: '',
        quantity: '2',
        allowrotation: 'false',
      },
      {
        ordernumber: 'ORD-101',
        customername: 'Acme',
        materialcode: 'MAT-BOPP-30',
        mode: 'Roll1D',
        label: 'Bad Priority',
        widthmm: '400',
        heightmm: '',
        requiredlengthm: '2000',
        quantity: '2',
        allowrotation: 'true',
        priority: '0',
      },
    ];

    const parsed = validateOrderRows(rows, MATERIALS);
    expect(parsed[0].payload).not.toBeNull();
    expect(parsed[0].payload?.items[0].allowRotation).toBe(false);
    expect(parsed[0].payload?.items[0].heightMm).toBe(900);
    expect(parsed[0].payload?.items[0].requiredLengthM).toBeNull();
    expect(parsed[0].payload?.items[0].priority).toBe(1);

    expect(parsed[1].payload).toBeNull();
    expect(parsed[1].errors.priority).toBeDefined();
  });

  it('parses and validates the actual docs/templates/sample-orders-1d-2d.csv file with 4 valid and 0 invalid rows', async () => {
    const csvPath = path.join(TEMPLATES_DIR, 'sample-orders-1d-2d.csv');
    const csvText = fs.readFileSync(csvPath, 'utf-8');
    const file = new File([csvText], 'sample-orders-1d-2d.csv', { type: 'text/csv' });

    const rows = await readSpreadsheetRows(file);
    const parsed = validateOrderRows(rows, MATERIALS);

    expect(parsed).toHaveLength(4);
    expect(parsed.filter((r) => r.payload !== null)).toHaveLength(4);
    expect(parsed.filter((r) => Object.keys(r.errors).length > 0)).toHaveLength(0);

    // 1D Order 1
    expect(parsed[0].payload).toEqual({
      orderNumber: 'ORD-1D-IMP-01',
      customerName: 'Ege Ambalaj A.S.',
      dueDateUtc: '2027-01-15T00:00:00.000Z',
      materialTypeId: 'mat-bopp',
      mode: 'Roll1D',
      notes: null,
      items: [
        {
          label: '420mm BOPP Film',
          widthMm: 420,
          heightMm: null,
          requiredLengthM: 2000,
          quantity: 6,
          allowRotation: true,
          priority: 1,
        },
      ],
    });

    // 1D Order 2
    expect(parsed[1].payload).toEqual({
      orderNumber: 'ORD-1D-IMP-02',
      customerName: 'Ege Ambalaj A.S.',
      dueDateUtc: '2027-01-15T00:00:00.000Z',
      materialTypeId: 'mat-bopp',
      mode: 'Roll1D',
      notes: null,
      items: [
        {
          label: '340mm BOPP Film',
          widthMm: 340,
          heightMm: null,
          requiredLengthM: 2000,
          quantity: 4,
          allowRotation: true,
          priority: 2,
        },
      ],
    });

    // 2D Order 1
    expect(parsed[2].payload).toEqual({
      orderNumber: 'ORD-2D-IMP-01',
      customerName: 'Anadolu Mobilya Ltd.',
      dueDateUtc: '2027-01-20T00:00:00.000Z',
      materialTypeId: 'mat-mdf',
      mode: 'Sheet2D',
      notes: null,
      items: [
        {
          label: 'Yan Kapak',
          widthMm: 720,
          heightMm: 560,
          requiredLengthM: null,
          quantity: 4,
          allowRotation: false,
          priority: 1,
        },
      ],
    });

    // 2D Order 2
    expect(parsed[3].payload).toEqual({
      orderNumber: 'ORD-2D-IMP-02',
      customerName: 'Anadolu Mobilya Ltd.',
      dueDateUtc: '2027-01-20T00:00:00.000Z',
      materialTypeId: 'mat-mdf',
      mode: 'Sheet2D',
      notes: null,
      items: [
        {
          label: 'Raf Paneli',
          widthMm: 800,
          heightMm: 400,
          requiredLengthM: null,
          quantity: 6,
          allowRotation: true,
          priority: 2,
        },
      ],
    });
  });

  it('parses and validates the actual docs/templates/sample-stocks-1d-2d.csv file with 4 valid and 0 invalid rows', async () => {
    const csvPath = path.join(TEMPLATES_DIR, 'sample-stocks-1d-2d.csv');
    const csvText = fs.readFileSync(csvPath, 'utf-8');
    const file = new File([csvText], 'sample-stocks-1d-2d.csv', { type: 'text/csv' });

    const rows = await readSpreadsheetRows(file);
    const parsed = validateStockRows(rows, MATERIALS);

    expect(parsed).toHaveLength(4);
    expect(parsed.filter((r) => r.payload !== null)).toHaveLength(4);
    expect(parsed.filter((r) => Object.keys(r.errors).length > 0)).toHaveLength(0);

    expect(parsed.map((r) => ({ code: r.payload?.code, mode: r.payload?.mode, isRemnant: r.payload?.isRemnant }))).toEqual([
      { code: 'STK-BOPP-1600-BATCH2', mode: 'Roll1D', isRemnant: false },
      { code: 'STK-BOPP-REM-520', mode: 'Roll1D', isRemnant: true },
      { code: 'STK-MDF-2800-BATCH2', mode: 'Sheet2D', isRemnant: false },
      { code: 'STK-MDF-REM-1100', mode: 'Sheet2D', isRemnant: true },
    ]);
  });
});
