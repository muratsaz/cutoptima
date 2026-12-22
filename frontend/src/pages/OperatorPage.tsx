import React, { useEffect, useState } from 'react';
import { AlertCircle, CheckSquare, Eye, FileDown } from 'lucide-react';
import { apiDownloadBlob, apiRequest, formatApiError } from '../lib/apiClient';
import { useAuth } from '../context/AuthContext';
import { JobResultPanel } from '../components/JobResultPanel';
import type { CuttingJobDto, ProductionStatus } from '../types/api';

export const OperatorPage: React.FC = () => {
  const { user } = useAuth();
  const [jobs, setJobs] = useState<CuttingJobDto[]>([]);
  const [statusFilter, setStatusFilter] = useState<'all' | 'Approved' | 'Executed'>('Approved');
  const [selectedJob, setSelectedJob] = useState<CuttingJobDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const loadJobs = async () => {
    setLoading(true);
    setError(null);
    try {
      const all = await apiRequest<CuttingJobDto[]>('/api/cutting-jobs');
      const operatorVisible = all.filter(
        (j) => j.productionStatus === 'Approved' || j.productionStatus === 'Executed'
      );
      setJobs(operatorVisible);
    } catch (err) {
      setError(formatApiError(err));
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void loadJobs();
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

  const handleJobUpdated = (updated: CuttingJobDto) => {
    setSelectedJob(updated);
    setJobs((prev) => prev.map((j) => (j.id === updated.id ? updated : j)));
  };

  const filtered = jobs.filter((j) => statusFilter === 'all' || j.productionStatus === statusFilter);

  const statusBadge = (status?: ProductionStatus) =>
    status === 'Executed' ? (
      <span className="px-2 py-0.5 rounded-full text-xs font-semibold bg-emerald-100 text-emerald-800">
        Tamamlandı
      </span>
    ) : (
      <span className="px-2 py-0.5 rounded-full text-xs font-semibold bg-indigo-100 text-indigo-800">
        Onaylandı (Kesime Hazır)
      </span>
    );

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div>
          <h1 className="text-2xl font-bold text-slate-900 flex items-center gap-2">
            <CheckSquare className="w-6 h-6 text-indigo-600" />
            Operatör Üretim Ekranı
          </h1>
          <p className="text-sm text-slate-500">
            Onaylanmış kesim planlarını inceleyin, üretim emri PDF’ini indirin ve kesimi tamamlayın.
          </p>
        </div>

        <select
          value={statusFilter}
          onChange={(e) => setStatusFilter(e.target.value as 'all' | 'Approved' | 'Executed')}
          className="px-3 py-1.5 rounded-lg border border-slate-300 bg-white text-xs font-medium"
        >
          <option value="Approved">Kesime Hazır (Onaylı)</option>
          <option value="Executed">Tamamlanmış İşler</option>
          <option value="all">Tüm Onaylı &amp; Tamamlanmış İşler</option>
        </select>
      </div>

      {error && (
        <div role="alert" className="p-3 rounded-lg bg-red-50 border border-red-200 text-red-700 text-sm flex items-start gap-2">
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
                <th className="px-4 py-3 text-left">Makine</th>
                <th className="px-4 py-3 text-left">Üretim Durumu</th>
                <th className="px-4 py-3 text-right">Stok</th>
                <th className="px-4 py-3 text-right">Fire %</th>
                <th className="px-4 py-3 text-right">İşlemler</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-200">
              {loading ? (
                <tr>
                  <td colSpan={7} className="px-4 py-8 text-center text-slate-500">
                    Yükleniyor...
                  </td>
                </tr>
              ) : filtered.length === 0 ? (
                <tr>
                  <td colSpan={7} className="px-4 py-8 text-center text-slate-500">
                    Bu filtrede onaylanmış üretim işi bulunmuyor.
                  </td>
                </tr>
              ) : (
                filtered.map((j) => (
                  <tr key={j.id} className={selectedJob?.id === j.id ? 'bg-indigo-50/40' : 'hover:bg-slate-50'}>
                    <td className="px-4 py-3 font-mono text-xs font-semibold text-slate-900">{j.jobNumber}</td>
                    <td className="px-4 py-3 text-xs">{j.mode === 'Roll1D' ? '1D Rulo' : '2D Levha'}</td>
                    <td className="px-4 py-3 text-xs text-slate-600">{j.machineProfileName}</td>
                    <td className="px-4 py-3">{statusBadge(j.productionStatus)}</td>
                    <td className="px-4 py-3 text-right font-mono">
                      {j.totalStockUsed} {j.mode === 'Roll1D' ? 'Rulo' : 'Levha'}
                    </td>
                    <td className="px-4 py-3 text-right font-mono">%{j.totalWastePercent.toFixed(2)}</td>
                    <td className="px-4 py-3 text-right space-x-2 whitespace-nowrap">
                      <button
                        type="button"
                        onClick={() => void apiDownloadBlob(`/api/cutting-jobs/${j.id}/pdf`, `${j.jobNumber}-CutSheet.pdf`)}
                        className="inline-flex items-center gap-1 px-2.5 py-1 rounded border border-slate-300 text-xs font-medium text-slate-700 hover:bg-slate-100"
                      >
                        <FileDown className="w-3.5 h-3.5 text-indigo-600" /> PDF
                      </button>
                      <button
                        type="button"
                        onClick={() => void openJob(j.id)}
                        className="inline-flex items-center gap-1 px-2.5 py-1 rounded bg-indigo-600 text-white text-xs font-semibold hover:bg-indigo-700"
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
        <JobResultPanel job={selectedJob} userRole={user?.role} onJobUpdated={handleJobUpdated} />
      )}
    </div>
  );
};
