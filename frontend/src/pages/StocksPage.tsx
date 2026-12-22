import React, { useCallback, useEffect, useState } from 'react';
import { AlertCircle, Edit2, Plus, Upload } from 'lucide-react';
import { useAuth } from '../context/AuthContext';
import { apiRequest, formatApiError } from '../lib/apiClient';
import { canManageStocksAndOrders } from '../lib/rbac';
import { validateStockRows } from '../lib/bulkImport';
import { BulkImportModal } from '../components/BulkImportModal';
import type {
  CreateStockItemRequest,
  CuttingMode,
  MaterialTypeDto,
  StockItemDto,
  StockStatus,
} from '../types/api';

export const StocksPage: React.FC = () => {
  const { user } = useAuth();
  const canEdit = canManageStocksAndOrders(user?.role);

  const [stocks, setStocks] = useState<StockItemDto[]>([]);
  const [materials, setMaterials] = useState<MaterialTypeDto[]>([]);
  const [tab, setTab] = useState<'all' | 'main' | 'remnant'>('all');
  const [modeFilter, setModeFilter] = useState<'all' | CuttingMode>('all');
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  const [showForm, setShowForm] = useState(false);
  const [editing, setEditing] = useState<StockItemDto | null>(null);
  const [showImport, setShowImport] = useState(false);

  // Form state
  const [code, setCode] = useState('');
  const [materialTypeId, setMaterialTypeId] = useState('');
  const [mode, setMode] = useState<CuttingMode>('Roll1D');
  const [widthMm, setWidthMm] = useState('1600');
  const [heightMm, setHeightMm] = useState('2100');
  const [rollLengthM, setRollLengthM] = useState('2000');
  const [quantity, setQuantity] = useState('10');
  const [unitCost, setUnitCost] = useState('450');
  const [isRemnant, setIsRemnant] = useState(false);
  const [status, setStatus] = useState<StockStatus>('Available');

  const loadData = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const [s, m] = await Promise.all([
        apiRequest<StockItemDto[]>('/api/stocks'),
        apiRequest<MaterialTypeDto[]>('/api/materials'),
      ]);
      setStocks(s);
      setMaterials(m);
      if (m.length > 0 && !materialTypeId) setMaterialTypeId(m[0].id);
    } catch (err) {
      setError(formatApiError(err));
    } finally {
      setLoading(false);
    }
  }, [materialTypeId]);

  useEffect(() => {
    void loadData();
  }, [loadData]);

  const openCreate = () => {
    setEditing(null);
    setCode('');
    setMaterialTypeId(materials[0]?.id ?? '');
    setMode('Roll1D');
    setWidthMm('1600');
    setHeightMm('2100');
    setRollLengthM('2000');
    setQuantity('10');
    setUnitCost('450');
    setIsRemnant(false);
    setStatus('Available');
    setShowForm(true);
  };

  const openEdit = (s: StockItemDto) => {
    setEditing(s);
    setCode(s.code);
    setMaterialTypeId(s.materialTypeId);
    setMode(s.mode);
    setWidthMm(String(s.widthMm));
    setHeightMm(s.heightMm !== null ? String(s.heightMm) : '');
    setRollLengthM(s.rollLengthM !== null ? String(s.rollLengthM) : '');
    setQuantity(String(s.quantity));
    setUnitCost(String(s.unitCost));
    setIsRemnant(s.isRemnant);
    setStatus(s.status);
    setShowForm(true);
  };

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    try {
      if (editing) {
        await apiRequest(`/api/stocks/${editing.id}`, {
          method: 'PUT',
          body: JSON.stringify({
            widthMm: Number(widthMm),
            heightMm: mode === 'Sheet2D' ? Number(heightMm) : null,
            rollLengthM: mode === 'Roll1D' ? Number(rollLengthM) : null,
            quantity: Number(quantity),
            unitCost: Number(unitCost),
            isRemnant,
            status,
          }),
        });
      } else {
        const payload: CreateStockItemRequest = {
          code: code.trim(),
          materialTypeId,
          mode,
          widthMm: Number(widthMm),
          heightMm: mode === 'Sheet2D' ? Number(heightMm) : null,
          rollLengthM: mode === 'Roll1D' ? Number(rollLengthM) : null,
          quantity: Number(quantity),
          unitCost: Number(unitCost),
          isRemnant,
          status,
        };
        await apiRequest('/api/stocks', {
          method: 'POST',
          body: JSON.stringify(payload),
        });
      }
      setShowForm(false);
      await loadData();
    } catch (err) {
      setError(formatApiError(err));
    }
  };

  const filtered = stocks.filter((s) => {
    if (tab === 'main' && s.isRemnant) return false;
    if (tab === 'remnant' && !s.isRemnant) return false;
    if (modeFilter !== 'all' && s.mode !== modeFilter) return false;
    return true;
  });

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h1 className="text-2xl font-bold text-slate-900">Stok &amp; Artık Parça Yönetimi</h1>
          <p className="text-sm text-slate-500">1D ana rulolar, 2D levhalar ve yeniden kullanılabilir artık stoklar</p>
        </div>
        {canEdit && (
          <div className="flex items-center gap-2">
            <button
              type="button"
              onClick={() => setShowImport(true)}
              className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-slate-300 bg-white text-sm font-semibold text-slate-700 hover:bg-slate-50"
            >
              <Upload className="w-4 h-4" /> Toplu Yükle (CSV/XLSX)
            </button>
            <button
              type="button"
              onClick={openCreate}
              className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-indigo-600 text-white text-sm font-semibold hover:bg-indigo-700"
            >
              <Plus className="w-4 h-4" /> Yeni Stok
            </button>
          </div>
        )}
      </div>

      {error && (
        <div className="p-3 rounded-lg bg-red-50 border border-red-200 text-red-700 text-sm flex items-start gap-2">
          <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
          <span>{error}</span>
        </div>
      )}

      {/* Filters */}
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="inline-flex rounded-lg border border-slate-200 bg-white p-1">
          {([
            ['all', 'Tümü'],
            ['main', 'Ana Stoklar'],
            ['remnant', 'Artık (Remnant)'],
          ] as const).map(([key, label]) => (
            <button
              key={key}
              type="button"
              onClick={() => setTab(key)}
              className={`px-3 py-1.5 rounded-md text-xs font-semibold ${
                tab === key ? 'bg-indigo-600 text-white' : 'text-slate-600 hover:bg-slate-50'
              }`}
            >
              {label}
            </button>
          ))}
        </div>

        <select
          value={modeFilter}
          onChange={(e) => setModeFilter(e.target.value as 'all' | CuttingMode)}
          className="px-3 py-1.5 rounded-lg border border-slate-300 bg-white text-xs font-medium"
        >
          <option value="all">Tüm Modlar (1D &amp; 2D)</option>
          <option value="Roll1D">1D Rulo</option>
          <option value="Sheet2D">2D Levha</option>
        </select>
      </div>

      {/* Create/Edit Form */}
      {showForm && canEdit && (
        <form onSubmit={(e) => void handleSave(e)} className="bg-white border border-slate-200 rounded-xl p-5 space-y-4 shadow-sm">
          <h2 className="font-semibold text-slate-900">{editing ? `Stok Düzenle: ${editing.code}` : 'Yeni Stok Kaydı'}</h2>
          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
            <div>
              <label className="block text-xs font-medium text-slate-700 mb-1">Stok Kodu</label>
              <input
                type="text"
                required
                disabled={!!editing}
                value={code}
                onChange={(e) => setCode(e.target.value)}
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm disabled:bg-slate-100"
              />
            </div>
            <div>
              <label className="block text-xs font-medium text-slate-700 mb-1">Malzeme</label>
              <select
                disabled={!!editing}
                value={materialTypeId}
                onChange={(e) => setMaterialTypeId(e.target.value)}
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm disabled:bg-slate-100"
              >
                {materials.map((m) => (
                  <option key={m.id} value={m.id}>
                    {m.code} — {m.name}
                  </option>
                ))}
              </select>
            </div>
            <div>
              <label className="block text-xs font-medium text-slate-700 mb-1">Kesim Modu</label>
              <select
                disabled={!!editing}
                value={mode}
                onChange={(e) => setMode(e.target.value as CuttingMode)}
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm disabled:bg-slate-100"
              >
                <option value="Roll1D">1D Rulo (Roll1D)</option>
                <option value="Sheet2D">2D Levha (Sheet2D)</option>
              </select>
            </div>
            <div>
              <label className="block text-xs font-medium text-slate-700 mb-1">En (WidthMm)</label>
              <input
                type="number"
                step="0.01"
                required
                value={widthMm}
                onChange={(e) => setWidthMm(e.target.value)}
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm"
              />
            </div>

            {mode === 'Roll1D' ? (
              <div>
                <label className="block text-xs font-medium text-slate-700 mb-1">Rulo Boyu (RollLengthM — metre)</label>
                <input
                  type="number"
                  step="0.01"
                  required
                  value={rollLengthM}
                  onChange={(e) => setRollLengthM(e.target.value)}
                  className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm"
                />
              </div>
            ) : (
              <div>
                <label className="block text-xs font-medium text-slate-700 mb-1">Levha Yüksekliği (HeightMm — mm)</label>
                <input
                  type="number"
                  step="0.01"
                  required
                  value={heightMm}
                  onChange={(e) => setHeightMm(e.target.value)}
                  className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm"
                />
              </div>
            )}

            <div>
              <label className="block text-xs font-medium text-slate-700 mb-1">Adet</label>
              <input
                type="number"
                required
                min={1}
                value={quantity}
                onChange={(e) => setQuantity(e.target.value)}
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm"
              />
            </div>
            <div>
              <label className="block text-xs font-medium text-slate-700 mb-1">Birim Maliyet</label>
              <input
                type="number"
                step="0.01"
                required
                min={0}
                value={unitCost}
                onChange={(e) => setUnitCost(e.target.value)}
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm"
              />
            </div>
            <div className="flex items-end pb-2">
              <label className="inline-flex items-center gap-2 text-sm text-slate-700 cursor-pointer">
                <input
                  type="checkbox"
                  checked={isRemnant}
                  onChange={(e) => setIsRemnant(e.target.checked)}
                  className="rounded border-slate-300"
                />
                <span>Artık Parça (Remnant)</span>
              </label>
            </div>
          </div>

          <div className="flex justify-end gap-2">
            <button
              type="button"
              onClick={() => setShowForm(false)}
              className="px-4 py-2 rounded-lg border border-slate-300 text-sm text-slate-700 hover:bg-slate-50"
            >
              İptal
            </button>
            <button
              type="submit"
              className="px-4 py-2 rounded-lg bg-indigo-600 text-white text-sm font-semibold hover:bg-indigo-700"
            >
              Kaydet
            </button>
          </div>
        </form>
      )}

      {/* Table */}
      <div className="bg-white border border-slate-200 rounded-xl overflow-hidden shadow-sm">
        <div className="overflow-x-auto">
          <table className="min-w-full text-sm">
            <thead className="bg-slate-50 text-xs uppercase text-slate-600">
              <tr>
                <th className="px-4 py-3 text-left">Kod</th>
                <th className="px-4 py-3 text-left">Malzeme</th>
                <th className="px-4 py-3 text-left">Mod</th>
                <th className="px-4 py-3 text-left">Ölçü</th>
                <th className="px-4 py-3 text-right">Adet</th>
                <th className="px-4 py-3 text-right">Maliyet</th>
                <th className="px-4 py-3 text-left">Tip</th>
                {canEdit && <th className="px-4 py-3 text-right">İşlem</th>}
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-200">
              {loading ? (
                <tr>
                  <td colSpan={8} className="px-4 py-8 text-center text-slate-500">
                    Yükleniyor...
                  </td>
                </tr>
              ) : filtered.length === 0 ? (
                <tr>
                  <td colSpan={8} className="px-4 py-8 text-center text-slate-500">
                    Kayıt bulunamadı.
                  </td>
                </tr>
              ) : (
                filtered.map((s) => (
                  <tr key={s.id} className="hover:bg-slate-50">
                    <td className="px-4 py-3 font-mono font-semibold text-slate-900">{s.code}</td>
                    <td className="px-4 py-3 text-slate-700">{s.materialTypeName}</td>
                    <td className="px-4 py-3">
                      <span className="px-2 py-0.5 rounded bg-slate-100 text-slate-700 text-xs font-semibold">
                        {s.mode === 'Roll1D' ? '1D Rulo' : '2D Levha'}
                      </span>
                    </td>
                    <td className="px-4 py-3 font-mono text-slate-700">
                      {s.mode === 'Roll1D'
                        ? `${s.widthMm} mm × ${s.rollLengthM} m`
                        : `${s.widthMm} × ${s.heightMm} mm`}
                    </td>
                    <td className="px-4 py-3 text-right font-semibold">{s.quantity}</td>
                    <td className="px-4 py-3 text-right font-mono">{s.unitCost.toLocaleString('tr-TR')} ₺</td>
                    <td className="px-4 py-3">
                      {s.isRemnant ? (
                        <div className="space-y-0.5">
                          <span className="px-2 py-0.5 rounded-full bg-emerald-50 text-emerald-700 text-xs font-semibold">
                            Artık
                          </span>
                          {s.sourceCuttingJobId && (
                            <div className="text-[10px] font-mono text-slate-500" title={`Kaynak İş: ${s.sourceCuttingJobId}`}>
                              İş: {s.sourceCuttingJobId.slice(0, 8)}…
                            </div>
                          )}
                        </div>
                      ) : (
                        <span className="px-2 py-0.5 rounded-full bg-blue-50 text-blue-700 text-xs font-semibold">
                          Ana Stok
                        </span>
                      )}
                    </td>
                    {canEdit && (
                      <td className="px-4 py-3 text-right">
                        <button
                          type="button"
                          onClick={() => openEdit(s)}
                          className="inline-flex items-center gap-1 px-2.5 py-1 rounded border border-slate-200 text-xs font-medium text-slate-700 hover:bg-slate-100"
                        >
                          <Edit2 className="w-3.5 h-3.5" /> Düzenle
                        </button>
                      </td>
                    )}
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>

      {showImport && (
        <BulkImportModal
          title="Toplu Stok Yükleme (CSV / Excel)"
          templateHint="Code, MaterialCode, Mode (Roll1D|Sheet2D), WidthMm, HeightMm (2D), RollLengthM (1D), Quantity, UnitCost, IsRemnant"
          onClose={() => setShowImport(false)}
          validateRows={(rows) => validateStockRows(rows, materials)}
          getRowLabel={(p) =>
            `${p.code} (${p.mode === 'Roll1D' ? `${p.widthMm}mm × ${p.rollLengthM}m` : `${p.widthMm}×${p.heightMm}mm`}, ${p.quantity} adet)`
          }
          submitOne={async (payload) => {
            await apiRequest('/api/stocks', { method: 'POST', body: JSON.stringify(payload) });
          }}
          onComplete={() => void loadData()}
        />
      )}
    </div>
  );
};
