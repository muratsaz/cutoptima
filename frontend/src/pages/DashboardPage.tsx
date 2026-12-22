import React, { useEffect, useState } from 'react';
import {
  Bar,
  BarChart,
  CartesianGrid,
  Legend,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import { AlertCircle, Info } from 'lucide-react';
import { apiRequest, formatApiError } from '../lib/apiClient';
import type { CuttingJobDto, CuttingMode } from '../types/api';

export const DashboardPage: React.FC = () => {
  const [jobs, setJobs] = useState<CuttingJobDto[]>([]);
  const [modeFilter, setModeFilter] = useState<'all' | CuttingMode>('all');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const load = async () => {
      setLoading(true);
      try {
        setJobs(await apiRequest<CuttingJobDto[]>('/api/cutting-jobs'));
      } catch (err) {
        setError(formatApiError(err));
      } finally {
        setLoading(false);
      }
    };
    void load();
  }, []);

  const filtered = jobs.filter((j) => modeFilter === 'all' || j.mode === modeFilter);
  const comparableJobs = filtered.filter(
    (j) => j.baselineComparable && j.wasteReductionPercent !== null && j.costSavings !== null
  );
  const incomparableJobs = filtered.filter((j) => !j.baselineComparable);

  const avgWasteReduction =
    comparableJobs.length > 0
      ? comparableJobs.reduce((acc, j) => acc + (j.wasteReductionPercent ?? 0), 0) / comparableJobs.length
      : null;

  const totalCostSavings =
    comparableJobs.length > 0
      ? comparableJobs.reduce((acc, j) => acc + (j.costSavings ?? 0), 0)
      : null;

  const chartData = comparableJobs.slice(0, 10).map((j) => ({
    name: j.jobNumber.slice(-8),
    naifFire: Number(j.baselineWastePercent.toFixed(2)),
    optimizeFire: Number(j.totalWastePercent.toFixed(2)),
    naifStok: j.baselineStockUsed,
    optimizeStok: j.totalStockUsed,
  }));

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h1 className="text-2xl font-bold text-slate-900">KPI &amp; Tasarruf Dashboard</h1>
          <p className="text-sm text-slate-500">
            Naif sıralı kesim vs. optimize kesim fire oranı (yüzde puan), stok kullanımı ve maliyet tasarrufu
          </p>
        </div>

        <select
          value={modeFilter}
          onChange={(e) => setModeFilter(e.target.value as 'all' | CuttingMode)}
          className="px-3 py-1.5 rounded-lg border border-slate-300 bg-white text-xs font-medium"
        >
          <option value="all">Tüm İşler (1D &amp; 2D)</option>
          <option value="Roll1D">1D Rulo Dilimleme</option>
          <option value="Sheet2D">2D Giyotin Levha</option>
        </select>
      </div>

      {error && (
        <div className="p-3 rounded-lg bg-red-50 border border-red-200 text-red-700 text-sm flex items-start gap-2">
          <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
          <span>{error}</span>
        </div>
      )}

      {/* Summary KPI Cards */}
      <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-4 gap-4">
        <div className="bg-white border border-slate-200 rounded-xl p-5 shadow-sm">
          <div className="text-xs font-medium text-slate-500">Toplam Kesim İşi</div>
          <div className="text-2xl font-bold text-slate-900 mt-1">{filtered.length}</div>
          <div className="text-xs text-slate-500 mt-1">
            Karşılaştırılabilir: {comparableJobs.length} • Karşılaştırılamaz: {incomparableJobs.length}
          </div>
        </div>

        <div className="bg-white border border-slate-200 rounded-xl p-5 shadow-sm">
          <div className="text-xs font-medium text-slate-500">Ort. Fire Azalımı</div>
          <div className="text-2xl font-bold text-emerald-700 mt-1">
            {avgWasteReduction !== null ? `${avgWasteReduction >= 0 ? '+' : ''}${avgWasteReduction.toFixed(2)} yp` : '—'}
          </div>
          <div className="text-xs text-slate-500 mt-1">
            {avgWasteReduction !== null ? 'Yalnızca karşılaştırılabilir işler' : 'Karşılaştırılabilir iş yok'}
          </div>
        </div>

        <div className="bg-white border border-slate-200 rounded-xl p-5 shadow-sm">
          <div className="text-xs font-medium text-slate-500">Toplam Maliyet Tasarrufu</div>
          <div className="text-2xl font-bold text-emerald-700 mt-1">
            {totalCostSavings !== null ? `${totalCostSavings.toLocaleString('tr-TR')} ₺` : '—'}
          </div>
          <div className="text-xs text-slate-500 mt-1">
            {totalCostSavings !== null ? 'Naif plana göre tasarruf' : 'Karşılaştırılabilir iş yok'}
          </div>
        </div>

        <div className="bg-white border border-slate-200 rounded-xl p-5 shadow-sm">
          <div className="text-xs font-medium text-slate-500">Üretilen Fiziksel Artık</div>
          <div className="text-2xl font-bold text-indigo-700 mt-1">
            {filtered.reduce((acc, j) => acc + (j.remnantsGenerated?.length ?? 0), 0)}
          </div>
          <div className="text-xs text-slate-500 mt-1">Eşik üstü yeniden kullanılabilir parça</div>
        </div>
      </div>

      {/* Recharts Comparison Charts */}
      <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
        <div className="bg-white border border-slate-200 rounded-xl p-5 shadow-sm space-y-3">
          <h2 className="text-sm font-semibold text-slate-900">Naif vs. Optimize Fire Oranı (%)</h2>
          {loading ? (
            <div className="h-64 flex items-center justify-center text-sm text-slate-500">Yükleniyor...</div>
          ) : chartData.length === 0 ? (
            <div className="h-64 flex items-center justify-center text-sm text-slate-500 border border-dashed border-slate-200 rounded-lg">
              Karşılaştırılabilir kesim işi bulunmuyor.
            </div>
          ) : (
            <div className="h-64 w-full">
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={chartData}>
                  <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                  <XAxis dataKey="name" tick={{ fontSize: 11 }} />
                  <YAxis unit="%" tick={{ fontSize: 11 }} />
                  <Tooltip />
                  <Legend />
                  <Bar dataKey="naifFire" name="Naif Fire (%)" fill="#94a3b8" radius={[4, 4, 0, 0]} />
                  <Bar dataKey="optimizeFire" name="Optimize Fire (%)" fill="#4f46e5" radius={[4, 4, 0, 0]} />
                </BarChart>
              </ResponsiveContainer>
            </div>
          )}
        </div>

        <div className="bg-white border border-slate-200 rounded-xl p-5 shadow-sm space-y-3">
          <h2 className="text-sm font-semibold text-slate-900">Naif vs. Optimize Stok Kullanımı (Rulo / Levha)</h2>
          {loading ? (
            <div className="h-64 flex items-center justify-center text-sm text-slate-500">Yükleniyor...</div>
          ) : chartData.length === 0 ? (
            <div className="h-64 flex items-center justify-center text-sm text-slate-500 border border-dashed border-slate-200 rounded-lg">
              Karşılaştırılabilir kesim işi bulunmuyor.
            </div>
          ) : (
            <div className="h-64 w-full">
              <ResponsiveContainer width="100%" height="100%">
                <BarChart data={chartData}>
                  <CartesianGrid strokeDasharray="3 3" stroke="#e2e8f0" />
                  <XAxis dataKey="name" tick={{ fontSize: 11 }} />
                  <YAxis allowDecimals={false} tick={{ fontSize: 11 }} />
                  <Tooltip />
                  <Legend />
                  <Bar dataKey="naifStok" name="Naif Stok" fill="#cbd5e1" radius={[4, 4, 0, 0]} />
                  <Bar dataKey="optimizeStok" name="Optimize Stok" fill="#10b981" radius={[4, 4, 0, 0]} />
                </BarChart>
              </ResponsiveContainer>
            </div>
          )}
        </div>
      </div>

      {/* Detailed Job KPI Comparison Table */}
      <div className="bg-white border border-slate-200 rounded-xl overflow-hidden shadow-sm">
        <div className="px-5 py-3.5 border-b border-slate-200">
          <h2 className="text-sm font-semibold text-slate-900">İş Bazlı Stok ve Fire Karşılaştırması</h2>
        </div>
        <div className="overflow-x-auto">
          <table className="min-w-full text-xs">
            <thead className="bg-slate-50 text-slate-600 uppercase">
              <tr>
                <th className="px-4 py-2.5 text-left">İş No</th>
                <th className="px-4 py-2.5 text-left">Mod</th>
                <th className="px-4 py-2.5 text-left">Stok Kullanımı (Naif → Optimize)</th>
                <th className="px-4 py-2.5 text-right">Fire Farkı (yp)</th>
                <th className="px-4 py-2.5 text-right">Maliyet Tasarrufu</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-200">
              {filtered.length === 0 ? (
                <tr>
                  <td colSpan={5} className="px-4 py-6 text-center text-slate-500">
                    Kayıtlı iş bulunmuyor.
                  </td>
                </tr>
              ) : (
                filtered.map((j) => {
                  const unit = j.mode === 'Roll1D' ? 'Rulo' : 'Levha';
                  return (
                    <tr key={j.id} className="hover:bg-slate-50">
                      <td className="px-4 py-2.5 font-mono font-semibold text-slate-900">{j.jobNumber}</td>
                      <td className="px-4 py-2.5">{j.mode === 'Roll1D' ? '1D Rulo' : '2D Levha'}</td>
                      <td className="px-4 py-2.5 font-mono">
                        {j.baselineComparable ? (
                          <span>
                            Naif: {j.baselineStockUsed} {unit} → Opt: {j.totalStockUsed} {unit}
                          </span>
                        ) : (
                          <span className="text-amber-700">
                            Karşılaştırılamaz
                            {j.baselineIncomparableReason ? ` — ${j.baselineIncomparableReason}` : ''}
                          </span>
                        )}
                      </td>
                      <td className="px-4 py-2.5 text-right font-mono">
                        {j.baselineComparable && j.wasteReductionPercent !== null ? (
                          <span className="text-emerald-700 font-semibold">
                            {j.wasteReductionPercent >= 0 ? '+' : ''}
                            {j.wasteReductionPercent.toFixed(2)} yp
                          </span>
                        ) : (
                          <span className="text-slate-400">—</span>
                        )}
                      </td>
                      <td className="px-4 py-2.5 text-right font-mono">
                        {j.baselineComparable && j.costSavings !== null ? (
                          <span className="text-emerald-700 font-semibold">
                            {j.costSavings.toLocaleString('tr-TR')} ₺
                          </span>
                        ) : (
                          <span className="text-slate-400">—</span>
                        )}
                      </td>
                    </tr>
                  );
                })
              )}
            </tbody>
          </table>
        </div>
      </div>

      {/* Explicit notice for incomparable jobs */}
      {incomparableJobs.length > 0 && (
        <div className="bg-amber-50 border border-amber-200 rounded-xl p-4 space-y-2">
          <div className="flex items-center gap-2 text-sm font-semibold text-amber-900">
            <Info className="w-4 h-4 text-amber-700" />
            <span>Karşılaştırılamayan İşler ({incomparableJobs.length}) — Tasarruf Boş Bırakıldı</span>
          </div>
          <ul className="text-xs text-amber-900 space-y-1 list-disc list-inside">
            {incomparableJobs.slice(0, 5).map((j) => (
              <li key={j.id}>
                <span className="font-mono font-semibold">{j.jobNumber}</span> ({j.solverStatus}):{' '}
                {j.baselineIncomparableReason || 'Karşılanan sipariş kalemleri farklı olduğu için tasarruf hesaplanmadı.'}
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  );
};
