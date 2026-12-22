import React, { useEffect, useState } from 'react';
import { AlertCircle, Eye } from 'lucide-react';
import { apiRequest, formatApiError } from '../lib/apiClient';
import { useAuth } from '../context/AuthContext';
import { StatusBadge } from '../components/StatusBadge';
import { JobResultPanel } from '../components/JobResultPanel';
import type { CuttingJobDto, CuttingMode } from '../types/api';

export const JobHistoryPage: React.FC = () => {
  const { user } = useAuth();
  const [jobs, setJobs] = useState<CuttingJobDto[]>([]);
  const [modeFilter, setModeFilter] = useState<'all' | CuttingMode>('all');
  const [selectedJob, setSelectedJob] = useState<CuttingJobDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const load = async () => {
      setLoading(true);
      try {
        const list = await apiRequest<CuttingJobDto[]>('/api/cutting-jobs');
        setJobs(list);
      } catch (err) {
        setError(formatApiError(err));
      } finally {
        setLoading(false);
      }
    };
    void load();
  }, []);

  const openJob = async (id: string) => {
    setError(null);
    try {
      const fresh = await apiRequest<CuttingJobDto>(`/api/cutting-jobs/${id}`);
      setSelectedJob(fresh);
    } catch (err) {
      setError(formatApiError(err));
    }
  };

  const filtered = jobs.filter((j) => modeFilter === 'all' || j.mode === modeFilter);

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h1 className="text-2xl font-bold text-slate-900">Kesim İş Geçmişi &amp; Haritalar</h1>
          <p className="text-sm text-slate-500">Kaydedilmiş 1D ve 2D optimizasyon planlarını yeniden açıp inceleyin</p>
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

      <div className="bg-white border border-slate-200 rounded-xl overflow-hidden shadow-sm">
        <div className="overflow-x-auto">
          <table className="min-w-full text-sm">
            <thead className="bg-slate-50 text-xs uppercase text-slate-600">
              <tr>
                <th className="px-4 py-3 text-left">İş No</th>
                <th className="px-4 py-3 text-left">Mod</th>
                <th className="px-4 py-3 text-left">Durum</th>
                <th className="px-4 py-3 text-right">Stok</th>
                <th className="px-4 py-3 text-right">Fire %</th>
                <th className="px-4 py-3 text-right">Fire Farkı (yp)</th>
                <th className="px-4 py-3 text-right">Tasarruf</th>
                <th className="px-4 py-3 text-right">İncele</th>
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
                    Henüz kaydedilmiş kesim işi bulunmuyor.
                  </td>
                </tr>
              ) : (
                filtered.map((j) => (
                  <tr
                    key={j.id}
                    className={`hover:bg-slate-50 ${selectedJob?.id === j.id ? 'bg-indigo-50/40' : ''}`}
                  >
                    <td className="px-4 py-3 font-mono text-xs font-semibold text-slate-900">{j.jobNumber}</td>
                    <td className="px-4 py-3 text-xs">{j.mode === 'Roll1D' ? '1D Rulo' : '2D Levha'}</td>
                    <td className="px-4 py-3">
                      <StatusBadge status={j.solverStatus} timeLimitReached={j.timeLimitReached} />
                    </td>
                    <td className="px-4 py-3 text-right font-mono">{j.totalStockUsed}</td>
                    <td className="px-4 py-3 text-right font-mono">%{j.totalWastePercent.toFixed(2)}</td>
                    <td className="px-4 py-3 text-right font-mono">
                      {j.baselineComparable && j.wasteReductionPercent !== null ? (
                        <span className="text-emerald-700 font-semibold">
                          {j.wasteReductionPercent >= 0 ? '+' : ''}
                          {j.wasteReductionPercent.toFixed(2)} yp
                        </span>
                      ) : (
                        <span className="text-amber-700 text-xs" title={j.baselineIncomparableReason ?? undefined}>
                          Karşılaştırılamaz
                        </span>
                      )}
                    </td>
                    <td className="px-4 py-3 text-right font-mono">
                      {j.baselineComparable && j.costSavings !== null ? (
                        <span className="text-emerald-700 font-semibold">
                          {j.costSavings.toLocaleString('tr-TR')} ₺
                        </span>
                      ) : (
                        <span className="text-slate-400">—</span>
                      )}
                    </td>
                    <td className="px-4 py-3 text-right">
                      <button
                        type="button"
                        onClick={() => void openJob(j.id)}
                        className="inline-flex items-center gap-1 px-2.5 py-1 rounded-lg border border-indigo-200 bg-indigo-50 text-indigo-700 text-xs font-semibold hover:bg-indigo-100"
                      >
                        <Eye className="w-3.5 h-3.5" /> Aç
                      </button>
                    </td>
                  </tr>
                ))
              )}
            </tbody>
          </table>
        </div>
      </div>

      {selectedJob && (
        <JobResultPanel
          job={selectedJob}
          userRole={user?.role}
          onJobUpdated={(updated) => {
            setSelectedJob(updated);
            setJobs((prev) => prev.map((j) => (j.id === updated.id ? updated : j)));
          }}
        />
      )}
    </div>
  );
};
