import React from 'react';
import type { SolverOutcomeStatus } from '../types/api';

const STATUS_STYLES: Record<SolverOutcomeStatus, { label: string; cls: string }> = {
  Pending: { label: 'Bekliyor', cls: 'bg-slate-100 text-slate-700 border-slate-200' },
  Optimal: { label: 'Optimal (Tam Plan)', cls: 'bg-emerald-50 text-emerald-800 border-emerald-200' },
  Feasible: { label: 'Geçerli Tam Plan', cls: 'bg-teal-50 text-teal-800 border-teal-200' },
  Partial: { label: 'Kısmi Plan (Eksik Talep)', cls: 'bg-amber-50 text-amber-800 border-amber-200' },
  Infeasible: { label: 'Kanıtlanmış Çözümsüzlük', cls: 'bg-rose-50 text-rose-800 border-rose-200' },
  NoSolutionWithinTimeLimit: { label: 'Süre Doldu (Plan Yok)', cls: 'bg-orange-50 text-orange-800 border-orange-200' },
  NoSolutionFound: { label: 'Sezgisel Sonuç Bulunamadı', cls: 'bg-yellow-50 text-yellow-800 border-yellow-200' },
  Invalid: { label: 'Geçersiz Plan', cls: 'bg-red-100 text-red-900 border-red-300' },
  TransportTimeout: { label: 'Taşıma Zaman Aşımı (504)', cls: 'bg-red-50 text-red-800 border-red-200' },
  TransportUnavailable: { label: 'Çözücüye Ulaşılamadı (503)', cls: 'bg-red-50 text-red-800 border-red-200' },
  TransportError: { label: 'Çözücü Yanıt Hatası (502)', cls: 'bg-red-50 text-red-800 border-red-200' },
  Cancelled: { label: 'İstemci Tarafından İptal Edildi', cls: 'bg-slate-200 text-slate-800 border-slate-300' },
};

export const StatusBadge: React.FC<{
  status: SolverOutcomeStatus;
  timeLimitReached?: boolean;
}> = ({ status, timeLimitReached }) => {
  const cfg = STATUS_STYLES[status] ?? {
    label: status,
    cls: 'bg-slate-100 text-slate-700 border-slate-200',
  };

  return (
    <span className="inline-flex flex-wrap items-center gap-1.5">
      <span className={`inline-flex items-center px-2.5 py-0.5 rounded-full text-xs font-semibold border ${cfg.cls}`}>
        {cfg.label}
      </span>
      {timeLimitReached && (
        <span className="inline-flex items-center px-2 py-0.5 rounded-full text-xs font-medium bg-indigo-50 text-indigo-700 border border-indigo-200">
          Süre Sınırında Durdu
        </span>
      )}
    </span>
  );
};
