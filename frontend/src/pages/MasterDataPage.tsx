import React, { useCallback, useEffect, useState } from 'react';
import { AlertCircle, Plus } from 'lucide-react';
import { useAuth } from '../context/AuthContext';
import { apiRequest, formatApiError } from '../lib/apiClient';
import { canManageMasterData } from '../lib/rbac';
import type { MachineProfileDto, MaterialTypeDto } from '../types/api';

export const MasterDataPage: React.FC = () => {
  const { user } = useAuth();
  const isAdmin = canManageMasterData(user?.role);

  const [materials, setMaterials] = useState<MaterialTypeDto[]>([]);
  const [machines, setMachines] = useState<MachineProfileDto[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [showMatForm, setShowMatForm] = useState(false);

  const [code, setCode] = useState('');
  const [name, setName] = useState('');
  const [unitPrice, setUnitPrice] = useState('500');
  const [thickness, setThickness] = useState('18');
  const [unit, setUnit] = useState('mm');

  const load = useCallback(async () => {
    setError(null);
    try {
      const [m, mc] = await Promise.all([
        apiRequest<MaterialTypeDto[]>('/api/materials'),
        apiRequest<MachineProfileDto[]>('/api/machine-profiles'),
      ]);
      setMaterials(m);
      setMachines(mc);
    } catch (err) {
      setError(formatApiError(err));
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  const handleCreateMaterial = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    try {
      await apiRequest('/api/materials', {
        method: 'POST',
        body: JSON.stringify({
          code: code.trim(),
          name: name.trim(),
          unitPrice: Number(unitPrice),
          thicknessOrGrammage: Number(thickness),
          unit: unit.trim(),
          description: null,
        }),
      });
      setShowMatForm(false);
      setCode('');
      setName('');
      await load();
    } catch (err) {
      setError(formatApiError(err));
    }
  };

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-slate-900">Malzeme Türleri &amp; Makine Profilleri</h1>
        <p className="text-sm text-slate-500">
          {isAdmin ? 'Admin yetkisiyle düzenlenebilir.' : 'Salt okunur görünüm (Yalnızca Admin düzenleyebilir).'}
        </p>
      </div>

      {error && (
        <div className="p-3 rounded-lg bg-red-50 border border-red-200 text-red-700 text-sm flex items-start gap-2">
          <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
          <span>{error}</span>
        </div>
      )}

      {/* Materials */}
      <section className="space-y-3">
        <div className="flex items-center justify-between">
          <h2 className="text-lg font-semibold text-slate-900">Malzeme Türleri</h2>
          {isAdmin && (
            <button
              type="button"
              onClick={() => setShowMatForm((v) => !v)}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-indigo-600 text-white text-xs font-semibold hover:bg-indigo-700"
            >
              <Plus className="w-3.5 h-3.5" /> Yeni Malzeme
            </button>
          )}
        </div>

        {showMatForm && isAdmin && (
          <form onSubmit={(e) => void handleCreateMaterial(e)} className="bg-white border border-slate-200 rounded-xl p-4 grid grid-cols-1 sm:grid-cols-5 gap-3 items-end">
            <div>
              <label className="block text-xs text-slate-600 mb-1">Kod</label>
              <input required value={code} onChange={(e) => setCode(e.target.value)} className="w-full px-2.5 py-1.5 border rounded text-sm" />
            </div>
            <div>
              <label className="block text-xs text-slate-600 mb-1">Ad</label>
              <input required value={name} onChange={(e) => setName(e.target.value)} className="w-full px-2.5 py-1.5 border rounded text-sm" />
            </div>
            <div>
              <label className="block text-xs text-slate-600 mb-1">Birim Fiyat</label>
              <input type="number" step="0.01" required value={unitPrice} onChange={(e) => setUnitPrice(e.target.value)} className="w-full px-2.5 py-1.5 border rounded text-sm" />
            </div>
            <div>
              <label className="block text-xs text-slate-600 mb-1">Kalınlık / Gramaj</label>
              <div className="flex gap-1">
                <input type="number" step="0.01" required value={thickness} onChange={(e) => setThickness(e.target.value)} className="w-full px-2 py-1.5 border rounded text-sm" />
                <input required value={unit} onChange={(e) => setUnit(e.target.value)} className="w-16 px-2 py-1.5 border rounded text-sm" />
              </div>
            </div>
            <button type="submit" className="px-3 py-2 rounded-lg bg-indigo-600 text-white text-xs font-semibold">
              Kaydet
            </button>
          </form>
        )}

        <div className="bg-white border border-slate-200 rounded-xl overflow-x-auto shadow-sm">
          <table className="min-w-full text-sm">
            <thead className="bg-slate-50 text-xs uppercase text-slate-600">
              <tr>
                <th className="px-4 py-2.5 text-left">Kod</th>
                <th className="px-4 py-2.5 text-left">Ad</th>
                <th className="px-4 py-2.5 text-left">Kalınlık/Gramaj</th>
                <th className="px-4 py-2.5 text-right">Birim Fiyat</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-200">
              {materials.map((m) => (
                <tr key={m.id}>
                  <td className="px-4 py-2.5 font-mono font-semibold">{m.code}</td>
                  <td className="px-4 py-2.5">{m.name}</td>
                  <td className="px-4 py-2.5 font-mono">{m.thicknessOrGrammage} {m.unit}</td>
                  <td className="px-4 py-2.5 text-right font-mono">{m.unitPrice.toLocaleString('tr-TR')} ₺</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>

      {/* Machine Profiles */}
      <section className="space-y-3">
        <h2 className="text-lg font-semibold text-slate-900">Makine Profilleri</h2>
        <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
          {machines.map((m) => (
            <div key={m.id} className="bg-white border border-slate-200 rounded-xl p-4 shadow-sm space-y-2">
              <div className="flex items-center justify-between">
                <span className="font-semibold text-slate-900">{m.name}</span>
                <span className="px-2 py-0.5 rounded bg-indigo-50 text-indigo-700 text-xs font-semibold">
                  {m.mode === 'Roll1D' ? '1D Rulo Dilimleme' : '2D Giyotin Levha'}
                </span>
              </div>
              <div className="text-xs font-mono text-slate-500">{m.code}</div>
              <div className="grid grid-cols-2 gap-2 text-xs text-slate-700 pt-1">
                <div>Kerf: <strong>{m.kerfMm} mm</strong></div>
                {m.mode === 'Roll1D' ? (
                  <>
                    <div>Sol/Sağ Trim: <strong>{m.edgeTrimLeftMm} / {m.edgeTrimRightMm} mm</strong></div>
                    <div>Maks. Bıçak: <strong>{m.maxKnives}</strong></div>
                    <div>Artık Eşiği: <strong>{m.minRemnantWidthMm} mm</strong></div>
                  </>
                ) : (
                  <>
                    <div>Kenar Trim: <strong>{m.edgeTrim2DMm} mm</strong></div>
                    <div>Artık Eşiği: <strong>{m.minRemnantWidthMm} × {m.minRemnantHeightMm} mm</strong></div>
                  </>
                )}
              </div>
            </div>
          ))}
        </div>
      </section>
    </div>
  );
};
