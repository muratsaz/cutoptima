import { describe, expect, it } from 'vitest';
import { validateOrderRows, validateStockRows } from '../lib/bulkImport';
import type { MaterialTypeDto } from '../types/api';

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

  it('preserves 1D requiredLengthM and 2D allowRotation=false on order rows', () => {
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
    ];

    const parsed = validateOrderRows(rows, MATERIALS);
    expect(parsed[0].payload).not.toBeNull();
    expect(parsed[0].payload?.items[0].allowRotation).toBe(false);
    expect(parsed[0].payload?.items[0].heightMm).toBe(900);
    expect(parsed[0].payload?.items[0].requiredLengthM).toBeNull();
  });
});
