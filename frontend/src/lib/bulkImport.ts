import { readSheet } from 'read-excel-file/browser';
import type {
  CreateOrderRequest,
  CreateStockItemRequest,
  CuttingMode,
  MaterialTypeDto,
} from '../types/api';

export interface ParsedRow<TPayload> {
  rowNumber: number; // 1-based spreadsheet row (header = row 1, first data row = row 2)
  raw: Record<string, string>;
  errors: Record<string, string>;
  payload: TPayload | null;
}

export interface RowSubmitResult<TPayload> {
  rowNumber: number;
  label: string;
  payload: TPayload;
  status: 'saved' | 'failed';
  errorMessage?: string;
}

function normalizeHeader(h: string): string {
  return h.trim().toLowerCase().replace(/[\s_-]+/g, '');
}

function getField(row: Record<string, string>, ...aliases: string[]): string {
  for (const a of aliases) {
    const key = normalizeHeader(a);
    if (key in row && row[key] !== undefined && row[key] !== null) {
      return String(row[key]).trim();
    }
  }
  return '';
}

function parsePositiveNumber(val: string): number | null {
  if (!val) return null;
  const n = Number(val.replace(',', '.'));
  return Number.isFinite(n) && n > 0 ? n : null;
}

function parseNonNegativeNumber(val: string): number | null {
  if (!val) return null;
  const n = Number(val.replace(',', '.'));
  return Number.isFinite(n) && n >= 0 ? n : null;
}

function parseBool(val: string, defaultVal: boolean): boolean {
  if (!val) return defaultVal;
  const lower = val.toLowerCase();
  if (['true', '1', 'yes', 'evet'].includes(lower)) return true;
  if (['false', '0', 'no', 'hayir', 'hayır'].includes(lower)) return false;
  return defaultVal;
}

function formatUtcCalendarDate(year: number, month1Based: number, day: number): string | null {
  if (!Number.isInteger(year) || !Number.isInteger(month1Based) || !Number.isInteger(day)) return null;
  if (year < 1900 || year > 2200 || month1Based < 1 || month1Based > 12 || day < 1 || day > 31) return null;
  const d = new Date(Date.UTC(year, month1Based - 1, day));
  if (
    d.getUTCFullYear() !== year ||
    d.getUTCMonth() !== month1Based - 1 ||
    d.getUTCDate() !== day
  ) {
    return null;
  }
  return d.toISOString();
}

/**
 * Parses a calendar date value into an exact UTC midnight ISO string without timezone shift.
 * Supports:
 * - ISO dates: YYYY-MM-DD (or YYYY-MM-DDTHH:mm:ss...)
 * - Turkish / EU dotted dates: DD.MM.YYYY
 * - Excel serial date numbers (e.g. 46397 -> 2027-01-10)
 */
export function parseDueDateUtc(rawVal: string): string | null {
  const val = rawVal.trim();
  if (!val) return null;

  // 1. ISO YYYY-MM-DD (optionally followed by T...)
  const isoMatch = /^(\d{4})-(\d{1,2})-(\d{1,2})(?:[T\s].*)?$/.exec(val);
  if (isoMatch) {
    return formatUtcCalendarDate(Number(isoMatch[1]), Number(isoMatch[2]), Number(isoMatch[3]));
  }

  // 2. DD.MM.YYYY
  const dotMatch = /^(\d{1,2})\.(\d{1,2})\.(\d{4})$/.exec(val);
  if (dotMatch) {
    return formatUtcCalendarDate(Number(dotMatch[3]), Number(dotMatch[2]), Number(dotMatch[1]));
  }

  // 3. Excel serial date number (e.g. 46397 -> 2027-01-10)
  if (/^\d{4,6}(?:\.\d+)?$/.test(val)) {
    const serial = Number(val);
    if (Number.isFinite(serial) && serial >= 1 && serial <= 100000) {
      // Excel epoch is 1899-12-30 UTC (accounts for Excel's 1900 leap-year bug)
      const ms = Date.UTC(1899, 11, 30) + Math.floor(serial) * 86_400_000;
      const d = new Date(ms);
      return formatUtcCalendarDate(d.getUTCFullYear(), d.getUTCMonth() + 1, d.getUTCDate());
    }
  }

  return null;
}

function cellToString(cell: unknown): string {
  if (cell === null || cell === undefined) return '';
  if (cell instanceof Date) {
    if (Number.isNaN(cell.getTime())) return 'INVALID_DATE';
    const y = cell.getUTCFullYear();
    const m = String(cell.getUTCMonth() + 1).padStart(2, '0');
    const d = String(cell.getUTCDate()).padStart(2, '0');
    return `${y}-${m}-${d}`;
  }
  return String(cell).trim();
}

/**
 * RFC-4180 compliant CSV parser (supports quoted fields, escaped quotes, comma/semicolon delimiters, UTF-8 BOM).
 */
export function parseCsvText(text: string): string[][] {
  const clean = text.replace(/^\uFEFF/, '');
  const firstLine = clean.split(/\r?\n/, 1)[0] ?? '';
  const delimiter = (firstLine.match(/;/g)?.length ?? 0) > (firstLine.match(/,/g)?.length ?? 0) ? ';' : ',';

  const rows: string[][] = [];
  let row: string[] = [];
  let field = '';
  let inQuotes = false;

  for (let i = 0; i < clean.length; i++) {
    const ch = clean[i];
    if (inQuotes) {
      if (ch === '"') {
        if (clean[i + 1] === '"') {
          field += '"';
          i++;
        } else {
          inQuotes = false;
        }
      } else {
        field += ch;
      }
    } else if (ch === '"') {
      inQuotes = true;
    } else if (ch === delimiter) {
      row.push(field.trim());
      field = '';
    } else if (ch === '\r' || ch === '\n') {
      if (ch === '\r' && clean[i + 1] === '\n') i++;
      row.push(field.trim());
      if (row.some((c) => c.length > 0)) rows.push(row);
      row = [];
      field = '';
    } else {
      field += ch;
    }
  }
  row.push(field.trim());
  if (row.some((c) => c.length > 0)) rows.push(row);

  return rows;
}

function matrixToNormalizedRows(matrix: unknown[][]): Record<string, string>[] {
  if (matrix.length < 2) return [];
  const headers = matrix[0].map((h) => normalizeHeader(cellToString(h)));
  const out: Record<string, string>[] = [];

  for (let r = 1; r < matrix.length; r++) {
    const rawRow = matrix[r];
    if (!rawRow || rawRow.every((c) => cellToString(c) === '')) continue;
    const obj: Record<string, string> = {};
    for (let c = 0; c < headers.length; c++) {
      if (!headers[c]) continue;
      obj[headers[c]] = cellToString(rawRow[c]);
    }
    out.push(obj);
  }
  return out;
}

async function readFileAsArrayBuffer(file: File): Promise<ArrayBuffer> {
  if (typeof file.arrayBuffer === 'function') {
    return file.arrayBuffer();
  }
  return new Promise<ArrayBuffer>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => {
      if (reader.result instanceof ArrayBuffer) resolve(reader.result);
      else reject(new Error('Dosya binary olarak okunamadı.'));
    };
    reader.onerror = () => reject(reader.error ?? new Error('Dosya okuma hatası.'));
    reader.readAsArrayBuffer(file);
  });
}

async function readFileAsText(file: File): Promise<string> {
  if (typeof file.text === 'function') {
    return file.text();
  }
  return new Promise<string>((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(typeof reader.result === 'string' ? reader.result : '');
    reader.onerror = () => reject(reader.error ?? new Error('Dosya okuma hatası.'));
    reader.readAsText(file, 'utf-8');
  });
}

export async function readSpreadsheetRows(file: File): Promise<Record<string, string>[]> {
  const lowerName = file.name.toLowerCase();
  if (lowerName.endsWith('.csv')) {
    const text = await readFileAsText(file);
    const matrix = parseCsvText(text);
    return matrixToNormalizedRows(matrix);
  }

  if (lowerName.endsWith('.xlsx')) {
    const buffer = await readFileAsArrayBuffer(file);
    const matrix = await readSheet(buffer);
    return matrixToNormalizedRows(matrix);
  }

  throw new Error("Desteklenmeyen dosya uzantısı. Yalnızca '.csv' ve '.xlsx' dosyaları desteklenir.");
}

export function validateStockRows(
  rows: Record<string, string>[],
  materials: MaterialTypeDto[]
): ParsedRow<CreateStockItemRequest>[] {
  const matByCode = new Map(materials.map((m) => [m.code.toLowerCase(), m]));

  return rows.map((raw, idx) => {
    const rowNumber = idx + 2;
    const errors: Record<string, string> = {};

    const code = getField(raw, 'code', 'stockcode', 'kod');
    if (!code) errors.code = 'Stok kodu zorunludur.';

    const materialCode = getField(raw, 'materialcode', 'material', 'malzemekodu');
    const material = matByCode.get(materialCode.toLowerCase());
    if (!materialCode) errors.materialCode = 'Malzeme kodu zorunludur.';
    else if (!material) errors.materialCode = `Bilinmeyen malzeme kodu: '${materialCode}'.`;

    const modeRaw = getField(raw, 'mode', 'cuttingmode', 'mod');
    let mode: CuttingMode | null = null;
    if (modeRaw.toLowerCase() === 'roll1d' || modeRaw === '1d') mode = 'Roll1D';
    else if (modeRaw.toLowerCase() === 'sheet2d' || modeRaw === '2d') mode = 'Sheet2D';
    else errors.mode = "Mod 'Roll1D' veya 'Sheet2D' olmalıdır.";

    const widthMm = parsePositiveNumber(getField(raw, 'widthmm', 'width', 'en'));
    if (widthMm === null) errors.widthMm = 'WidthMm > 0 olmalıdır.';

    const heightStr = getField(raw, 'heightmm', 'height', 'boy');
    const rollLenStr = getField(raw, 'rolllengthm', 'lengthm', 'ruloboyu');
    let heightMm: number | null = null;
    let rollLengthM: number | null = null;

    if (mode === 'Roll1D') {
      rollLengthM = parsePositiveNumber(rollLenStr);
      if (rollLengthM === null) errors.rollLengthM = '1D rulo için RollLengthM > 0 zorunludur.';
      if (heightStr) errors.heightMm = '1D rulo için HeightMm boş olmalıdır.';
    } else if (mode === 'Sheet2D') {
      heightMm = parsePositiveNumber(heightStr);
      if (heightMm === null) errors.heightMm = '2D levha için HeightMm > 0 zorunludur.';
      if (rollLenStr) errors.rollLengthM = '2D levha için RollLengthM boş olmalıdır.';
    }

    const qtyRaw = parsePositiveNumber(getField(raw, 'quantity', 'qty', 'adet'));
    const quantity = qtyRaw !== null && Number.isInteger(qtyRaw) ? qtyRaw : null;
    if (quantity === null) errors.quantity = 'Adet tam sayı ve >= 1 olmalıdır.';

    const unitCost = parseNonNegativeNumber(getField(raw, 'unitcost', 'cost', 'maliyet') || '0');
    if (unitCost === null) errors.unitCost = 'Birim maliyet >= 0 olmalıdır.';

    const isRemnant = parseBool(getField(raw, 'isremnant', 'remnant', 'artik'), false);

    const payload: CreateStockItemRequest | null =
      Object.keys(errors).length === 0 && material && mode && widthMm !== null && quantity !== null && unitCost !== null
        ? {
            code,
            materialTypeId: material.id,
            mode,
            widthMm,
            heightMm,
            rollLengthM,
            quantity,
            unitCost,
            isRemnant,
            status: 'Available',
          }
        : null;

    return { rowNumber, raw, errors, payload };
  });
}

export function validateOrderRows(
  rows: Record<string, string>[],
  materials: MaterialTypeDto[]
): ParsedRow<CreateOrderRequest>[] {
  const matByCode = new Map(materials.map((m) => [m.code.toLowerCase(), m]));

  return rows.map((raw, idx) => {
    const rowNumber = idx + 2;
    const errors: Record<string, string> = {};

    const orderNumber = getField(raw, 'ordernumber', 'siparisno');
    if (!orderNumber) errors.orderNumber = 'Sipariş numarası zorunludur.';

    const customerName = getField(raw, 'customername', 'customer', 'musteri');
    if (!customerName) errors.customerName = 'Müşteri adı zorunludur.';

    const materialCode = getField(raw, 'materialcode', 'material', 'malzemekodu');
    const material = matByCode.get(materialCode.toLowerCase());
    if (!materialCode) errors.materialCode = 'Malzeme kodu zorunludur.';
    else if (!material) errors.materialCode = `Bilinmeyen malzeme kodu: '${materialCode}'.`;

    const modeRaw = getField(raw, 'mode', 'cuttingmode', 'mod');
    let mode: CuttingMode | null = null;
    if (modeRaw.toLowerCase() === 'roll1d' || modeRaw === '1d') mode = 'Roll1D';
    else if (modeRaw.toLowerCase() === 'sheet2d' || modeRaw === '2d') mode = 'Sheet2D';
    else errors.mode = "Mod 'Roll1D' veya 'Sheet2D' olmalıdır.";

    const label = getField(raw, 'label', 'itemlabel', 'parcaadi');
    if (!label) errors.label = 'Parça etiketi zorunludur.';

    const widthMm = parsePositiveNumber(getField(raw, 'widthmm', 'width', 'en'));
    if (widthMm === null) errors.widthMm = 'WidthMm > 0 olmalıdır.';

    const heightStr = getField(raw, 'heightmm', 'height', 'boy');
    const reqLenStr = getField(raw, 'requiredlengthm', 'rolllengthm', 'ruloboyu');
    let heightMm: number | null = null;
    let requiredLengthM: number | null = null;

    if (mode === 'Roll1D') {
      if (heightStr) errors.heightMm = '1D sipariş kalemi için HeightMm boş olmalıdır.';
      if (reqLenStr) {
        requiredLengthM = parsePositiveNumber(reqLenStr);
        if (requiredLengthM === null) errors.requiredLengthM = 'RequiredLengthM > 0 olmalıdır.';
      }
    } else if (mode === 'Sheet2D') {
      heightMm = parsePositiveNumber(heightStr);
      if (heightMm === null) errors.heightMm = '2D sipariş kalemi için HeightMm > 0 zorunludur.';
      if (reqLenStr) errors.requiredLengthM = '2D sipariş kalemi için RequiredLengthM boş olmalıdır.';
    }

    const qtyRaw = parsePositiveNumber(getField(raw, 'quantity', 'qty', 'adet'));
    const quantity = qtyRaw !== null && Number.isInteger(qtyRaw) ? qtyRaw : null;
    if (quantity === null) errors.quantity = 'Adet tam sayı ve >= 1 olmalıdır.';

    const allowRotation = parseBool(getField(raw, 'allowrotation', 'rotation', 'dondurme'), true);

    const priorityStr = getField(raw, 'priority', 'oncelik', 'öncelik');
    let priority: number | null = 1;
    if (priorityStr) {
      const priorityRaw = parsePositiveNumber(priorityStr);
      priority = priorityRaw !== null && Number.isInteger(priorityRaw) ? priorityRaw : null;
      if (priority === null) errors.priority = 'Öncelik tam sayı ve >= 1 olmalıdır.';
    }

    const dueStr = getField(raw, 'duedate', 'duedateutc', 'termin');
    let dueDateIso: string | null;
    if (dueStr) {
      dueDateIso = parseDueDateUtc(dueStr);
      if (!dueDateIso) errors.dueDate = `Geçersiz termin tarihi: '${dueStr}'.`;
    } else {
      const def = new Date(Date.now() + 7 * 86_400_000);
      dueDateIso = formatUtcCalendarDate(def.getUTCFullYear(), def.getUTCMonth() + 1, def.getUTCDate());
    }

    const payload: CreateOrderRequest | null =
      Object.keys(errors).length === 0 &&
      material &&
      mode &&
      widthMm !== null &&
      quantity !== null &&
      priority !== null &&
      dueDateIso
        ? {
            orderNumber,
            customerName,
            dueDateUtc: dueDateIso,
            materialTypeId: material.id,
            mode,
            notes: getField(raw, 'notes', 'not') || null,
            items: [
              {
                label,
                widthMm,
                heightMm,
                requiredLengthM,
                quantity,
                allowRotation,
                priority,
              },
            ],
          }
        : null;

    return { rowNumber, raw, errors, payload };
  });
}
