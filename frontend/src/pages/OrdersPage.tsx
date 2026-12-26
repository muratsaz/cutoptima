import React, { useCallback, useEffect, useState } from 'react';
import { AlertCircle, Edit2, Plus, Trash2, Upload } from 'lucide-react';
import { useAuth } from '../context/AuthContext';
import { apiRequest, formatApiError } from '../lib/apiClient';
import { canManageStocksAndOrders } from '../lib/rbac';
import { validateOrderRows } from '../lib/bulkImport';
import { BulkImportModal } from '../components/BulkImportModal';
import type {
  CreateOrderItemRequest,
  CreateOrderRequest,
  CuttingMode,
  MaterialTypeDto,
  OrderDto,
} from '../types/api';

export const OrdersPage: React.FC = () => {
  const { user } = useAuth();
  const canEdit = canManageStocksAndOrders(user?.role);

  const [orders, setOrders] = useState<OrderDto[]>([]);
  const [materials, setMaterials] = useState<MaterialTypeDto[]>([]);
  const [modeFilter, setModeFilter] = useState<'all' | CuttingMode>('all');
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  const [showForm, setShowForm] = useState(false);
  const [editingOrder, setEditingOrder] = useState<OrderDto | null>(null);
  const [formError, setFormError] = useState<string | null>(null);
  const [showImport, setShowImport] = useState(false);

  const [orderNumber, setOrderNumber] = useState('');
  const [customerName, setCustomerName] = useState('');
  const [materialTypeId, setMaterialTypeId] = useState('');
  const [mode, setMode] = useState<CuttingMode>('Roll1D');
  const [notes, setNotes] = useState('');
  const [dueDate, setDueDate] = useState(() => new Date(Date.now() + 7 * 86400_000).toISOString().slice(0, 10));
  const [items, setItems] = useState<CreateOrderItemRequest[]>([
    { label: 'Parça A', widthMm: 400, heightMm: null, requiredLengthM: 2000, quantity: 4, allowRotation: true, priority: 1 },
  ]);

  const loadData = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const [o, m] = await Promise.all([
        apiRequest<OrderDto[]>('/api/orders'),
        apiRequest<MaterialTypeDto[]>('/api/materials'),
      ]);
      setOrders(o);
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

  const handleModeSwitch = (nextMode: CuttingMode) => {
    setMode(nextMode);
    setItems(
      items.map((it) => ({
        ...it,
        heightMm: nextMode === 'Sheet2D' ? it.heightMm ?? 500 : null,
        requiredLengthM: nextMode === 'Roll1D' ? it.requiredLengthM ?? 2000 : null,
      }))
    );
  };

  const openCreate = () => {
    setEditingOrder(null);
    setFormError(null);
    setOrderNumber('');
    setCustomerName('');
    setMaterialTypeId(materials[0]?.id ?? '');
    setMode('Roll1D');
    setNotes('');
    setDueDate(new Date(Date.now() + 7 * 86400_000).toISOString().slice(0, 10));
    setItems([
      { label: 'Parça A', widthMm: 400, heightMm: null, requiredLengthM: 2000, quantity: 4, allowRotation: true, priority: 1 },
    ]);
    setShowForm(true);
  };

  const openEdit = (o: OrderDto) => {
    setEditingOrder(o);
    setFormError(null);
    setOrderNumber(o.orderNumber);
    setCustomerName(o.customerName);
    setMaterialTypeId(o.materialTypeId);
    setMode(o.mode);
    setNotes(o.notes ?? '');
    setDueDate(o.dueDateUtc.slice(0, 10));
    setItems(
      o.items.map((it) => ({
        label: it.label,
        widthMm: it.widthMm,
        heightMm: it.heightMm,
        requiredLengthM: it.requiredLengthM,
        quantity: it.quantity,
        allowRotation: it.allowRotation,
        priority: it.priority,
      }))
    );
    setShowForm(true);
  };

  const handleSave = async (e: React.FormEvent) => {
    e.preventDefault();
    setFormError(null);
    setError(null);
    const normalizedItems = items.map((i) => ({
      ...i,
      heightMm: mode === 'Sheet2D' ? i.heightMm : null,
      requiredLengthM: mode === 'Roll1D' ? i.requiredLengthM : null,
    }));
    const [y, m, d] = dueDate.split('-').map(Number);
    const dueDateIso = new Date(Date.UTC(y, m - 1, d)).toISOString();

    try {
      if (editingOrder) {
        await apiRequest(`/api/orders/${editingOrder.id}`, {
          method: 'PUT',
          body: JSON.stringify({
            customerName: customerName.trim(),
            dueDateUtc: dueDateIso,
            notes: notes.trim() || null,
            items: normalizedItems,
          }),
        });
      } else {
        const payload: CreateOrderRequest = {
          orderNumber: orderNumber.trim(),
          customerName: customerName.trim(),
          dueDateUtc: dueDateIso,
          materialTypeId,
          mode,
          notes: notes.trim() || null,
          items: normalizedItems,
        };
        await apiRequest('/api/orders', { method: 'POST', body: JSON.stringify(payload) });
      }
      setShowForm(false);
      setEditingOrder(null);
      await loadData();
    } catch (err) {
      setFormError(formatApiError(err));
    }
  };

  const filtered = orders.filter((o) => modeFilter === 'all' || o.mode === modeFilter);

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h1 className="text-2xl font-bold text-slate-900">Müşteri Siparişleri</h1>
          <p className="text-sm text-slate-500">1D rulo boyu (requiredLengthM) ve 2D lif yönü kilidi (allowRotation) destekli</p>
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
              <Plus className="w-4 h-4" /> Yeni Sipariş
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

      {showForm && canEdit && (
        <form onSubmit={(e) => void handleSave(e)} className="bg-white border border-slate-200 rounded-xl p-5 space-y-4 shadow-sm">
          <h2 className="font-semibold text-slate-900">
            {editingOrder ? `Sipariş Düzenle: ${editingOrder.orderNumber}` : 'Yeni Sipariş Oluştur'}
          </h2>
          {formError && (
            <div className="p-3 rounded-lg bg-red-50 border border-red-200 text-red-700 text-xs flex items-start gap-2" role="alert">
              <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
              <span>{formError}</span>
            </div>
          )}
          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-5 gap-3">
            <div>
              <label className="block text-xs font-medium text-slate-700 mb-1">Sipariş No</label>
              <input
                type="text"
                required
                disabled={!!editingOrder}
                value={orderNumber}
                onChange={(e) => setOrderNumber(e.target.value)}
                placeholder="ORD-2026-010"
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm disabled:bg-slate-100"
              />
            </div>
            <div>
              <label className="block text-xs font-medium text-slate-700 mb-1">Müşteri</label>
              <input
                type="text"
                required
                value={customerName}
                onChange={(e) => setCustomerName(e.target.value)}
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm"
              />
            </div>
            <div>
              <label className="block text-xs font-medium text-slate-700 mb-1">Malzeme</label>
              <select
                disabled={!!editingOrder}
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
              <label className="block text-xs font-medium text-slate-700 mb-1">Mod</label>
              <select
                disabled={!!editingOrder}
                value={mode}
                onChange={(e) => handleModeSwitch(e.target.value as CuttingMode)}
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm disabled:bg-slate-100"
              >
                <option value="Roll1D">1D Rulo</option>
                <option value="Sheet2D">2D Levha</option>
              </select>
            </div>
            <div>
              <label className="block text-xs font-medium text-slate-700 mb-1">Termin</label>
              <input
                type="date"
                required
                value={dueDate}
                onChange={(e) => setDueDate(e.target.value)}
                className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm"
              />
            </div>
          </div>

          <div className="space-y-2">
            <div className="flex items-center justify-between">
              <span className="text-xs font-semibold uppercase text-slate-600">Sipariş Kalemleri</span>
              <button
                type="button"
                onClick={() =>
                  setItems([
                    ...items,
                    {
                      label: `Parça ${items.length + 1}`,
                      widthMm: 350,
                      heightMm: mode === 'Sheet2D' ? 400 : null,
                      requiredLengthM: mode === 'Roll1D' ? 2000 : null,
                      quantity: 2,
                      allowRotation: true,
                      priority: 1,
                    },
                  ])
                }
                className="text-xs font-semibold text-indigo-600 hover:underline"
              >
                + Kalem Ekle
              </button>
            </div>

            {items.map((it, idx) => (
              <div key={idx} className="grid grid-cols-2 sm:grid-cols-6 gap-2 items-end bg-slate-50 p-3 rounded-lg">
                <div>
                  <label className="block text-[11px] text-slate-600">Etiket</label>
                  <input
                    type="text"
                    required
                    value={it.label}
                    onChange={(e) => {
                      const next = [...items];
                      next[idx] = { ...it, label: e.target.value };
                      setItems(next);
                    }}
                    className="w-full px-2 py-1.5 rounded border border-slate-300 text-xs bg-white"
                  />
                </div>
                <div>
                  <label className="block text-[11px] text-slate-600">En (mm)</label>
                  <input
                    type="number"
                    step="0.01"
                    required
                    value={it.widthMm}
                    onChange={(e) => {
                      const next = [...items];
                      next[idx] = { ...it, widthMm: Number(e.target.value) };
                      setItems(next);
                    }}
                    className="w-full px-2 py-1.5 rounded border border-slate-300 text-xs bg-white"
                  />
                </div>
                {mode === 'Roll1D' ? (
                  <div>
                    <label className="block text-[11px] text-slate-600">Gerekli Rulo Boyu (m)</label>
                    <input
                      type="number"
                      step="0.01"
                      value={it.requiredLengthM ?? ''}
                      onChange={(e) => {
                        const next = [...items];
                        next[idx] = { ...it, requiredLengthM: e.target.value ? Number(e.target.value) : null };
                        setItems(next);
                      }}
                      className="w-full px-2 py-1.5 rounded border border-slate-300 text-xs bg-white"
                    />
                  </div>
                ) : (
                  <div>
                    <label className="block text-[11px] text-slate-600">Yükseklik (mm)</label>
                    <input
                      type="number"
                      step="0.01"
                      required
                      value={it.heightMm ?? ''}
                      onChange={(e) => {
                        const next = [...items];
                        next[idx] = { ...it, heightMm: Number(e.target.value) };
                        setItems(next);
                      }}
                      className="w-full px-2 py-1.5 rounded border border-slate-300 text-xs bg-white"
                    />
                  </div>
                )}
                <div>
                  <label className="block text-[11px] text-slate-600">Adet</label>
                  <input
                    type="number"
                    min={1}
                    required
                    value={it.quantity}
                    onChange={(e) => {
                      const next = [...items];
                      next[idx] = { ...it, quantity: Number(e.target.value) };
                      setItems(next);
                    }}
                    className="w-full px-2 py-1.5 rounded border border-slate-300 text-xs bg-white"
                  />
                </div>
                {mode === 'Sheet2D' ? (
                  <label className="inline-flex items-center gap-1.5 text-xs text-slate-700 pb-1.5">
                    <input
                      type="checkbox"
                      checked={it.allowRotation}
                      onChange={(e) => {
                        const next = [...items];
                        next[idx] = { ...it, allowRotation: e.target.checked };
                        setItems(next);
                      }}
                    />
                    <span>90° Dönüş İzni</span>
                  </label>
                ) : (
                  <div />
                )}
                <div className="text-right">
                  {items.length > 1 && (
                    <button
                      type="button"
                      onClick={() => setItems(items.filter((_, i) => i !== idx))}
                      className="p-1.5 text-rose-600 hover:bg-rose-50 rounded"
                    >
                      <Trash2 className="w-4 h-4" />
                    </button>
                  )}
                </div>
              </div>
            ))}
          </div>

          <div className="flex justify-end gap-2">
            <button
              type="button"
              onClick={() => setShowForm(false)}
              className="px-4 py-2 rounded-lg border border-slate-300 text-sm text-slate-700"
            >
              İptal
            </button>
            <button
              type="submit"
              className="px-4 py-2 rounded-lg bg-indigo-600 text-white text-sm font-semibold hover:bg-indigo-700"
            >
              Siparişi Kaydet
            </button>
          </div>
        </form>
      )}

      <div className="flex justify-end">
        <select
          value={modeFilter}
          onChange={(e) => setModeFilter(e.target.value as 'all' | CuttingMode)}
          className="px-3 py-1.5 rounded-lg border border-slate-300 bg-white text-xs font-medium"
        >
          <option value="all">Tüm Siparişler</option>
          <option value="Roll1D">1D Rulo Siparişleri</option>
          <option value="Sheet2D">2D Levha Siparişleri</option>
        </select>
      </div>

      <div className="space-y-3">
        {loading ? (
          <div className="bg-white border border-slate-200 rounded-xl p-8 text-center text-slate-500 text-sm">
            Yükleniyor...
          </div>
        ) : filtered.length === 0 ? (
          <div className="bg-white border border-slate-200 rounded-xl p-8 text-center text-slate-500 text-sm">
            Sipariş bulunamadı.
          </div>
        ) : (
          filtered.map((o) => (
            <div key={o.id} className="bg-white border border-slate-200 rounded-xl p-4 shadow-sm space-y-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div>
                  <span className="font-mono font-bold text-slate-900">{o.orderNumber}</span>
                  <span className="mx-2 text-slate-300">|</span>
                  <span className="text-sm font-medium text-slate-700">{o.customerName}</span>
                </div>
                <div className="flex items-center gap-2 text-xs">
                  <span className="px-2 py-0.5 rounded bg-slate-100 font-semibold text-slate-700">
                    {o.mode === 'Roll1D' ? '1D Rulo' : '2D Levha'}
                  </span>
                  <span className="text-slate-500">{o.materialTypeName}</span>
                  <span className="text-slate-400 font-mono">Termin: {o.dueDateUtc.slice(0, 10)}</span>
                  {canEdit && (
                    <button
                      type="button"
                      onClick={() => openEdit(o)}
                      className="inline-flex items-center gap-1 px-2.5 py-1 rounded border border-slate-200 text-xs font-medium text-slate-700 hover:bg-slate-100"
                    >
                      <Edit2 className="w-3.5 h-3.5" /> Düzenle
                    </button>
                  )}
                </div>
              </div>

              <div className="overflow-x-auto">
                <table className="min-w-full text-xs">
                  <thead className="bg-slate-50 text-slate-600">
                    <tr>
                      <th className="px-3 py-1.5 text-left">Kalem</th>
                      <th className="px-3 py-1.5 text-left">Ölçü</th>
                      <th className="px-3 py-1.5 text-right">Adet</th>
                      <th className="px-3 py-1.5 text-left">{o.mode === 'Roll1D' ? 'Gerekli Boy' : 'Lif Yönü'}</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100">
                    {o.items.map((it) => (
                      <tr key={it.id}>
                        <td className="px-3 py-1.5 font-medium text-slate-800">{it.label}</td>
                        <td className="px-3 py-1.5 font-mono">
                          {o.mode === 'Roll1D' ? `${it.widthMm} mm` : `${it.widthMm} × ${it.heightMm} mm`}
                        </td>
                        <td className="px-3 py-1.5 text-right font-semibold">{it.quantity}</td>
                        <td className="px-3 py-1.5">
                          {o.mode === 'Roll1D'
                            ? it.requiredLengthM !== null
                              ? `${it.requiredLengthM} m`
                              : 'Tek boy (varsayılan)'
                            : it.allowRotation
                              ? '90° Serbest'
                              : 'Lif Yönü Kilitli'}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          ))
        )}
      </div>

      {showImport && (
        <BulkImportModal
          title="Toplu Sipariş Yükleme (CSV / Excel)"
          templateHint="OrderNumber, CustomerName, MaterialCode, Mode (Roll1D|Sheet2D), Label, WidthMm, HeightMm (2D), RequiredLengthM (1D), Quantity, AllowRotation, Priority, DueDate"
          onClose={() => setShowImport(false)}
          validateRows={(rows) => validateOrderRows(rows, materials)}
          getRowLabel={(p) => `${p.orderNumber} — ${p.customerName} (${p.items[0].label})`}
          submitOne={async (payload) => {
            await apiRequest('/api/orders', { method: 'POST', body: JSON.stringify(payload) });
          }}
          onComplete={() => void loadData()}
        />
      )}
    </div>
  );
};
