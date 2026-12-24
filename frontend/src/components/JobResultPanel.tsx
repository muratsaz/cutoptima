import React, { useState } from 'react';
import { AlertCircle, AlertTriangle, CheckCircle2, CheckSquare, FileDown, Info, RotateCcw, ShieldCheck } from 'lucide-react';
import { StatusBadge } from './StatusBadge';
import { CuttingMap1D } from './CuttingMap1D';
import { CuttingMap2D } from './CuttingMap2D';
import { apiDownloadBlob, apiRequest, formatApiError } from '../lib/apiClient';
import { canApprovePlan, canCompletePlan, canDownloadPdf } from '../lib/rbac';
import type { CuttingJobDto, ProductionStatus, UserRole } from '../types/api';

interface JobResultPanelProps {
  job: CuttingJobDto;
  userRole?: UserRole | null;
  onJobUpdated?: (updated: CuttingJobDto) => void;
}

const PRODUCTION_BADGE: Record<ProductionStatus, { label: string; cls: string }> = {
  Draft: { label: 'Taslak (Onay Bekliyor)', cls: 'bg-slate-100 text-slate-700 border-slate-300' },
  Approved: { label: 'Onaylandı (Stok Rezerve)', cls: 'bg-indigo-100 text-indigo-800 border-indigo-300' },
  Executed: { label: 'Tamamlandı (Tüketildi)', cls: 'bg-emerald-100 text-emerald-800 border-emerald-300' },
};

export const JobResultPanel: React.FC<JobResultPanelProps> = ({ job, userRole, onJobUpdated }) => {
  const [busyAction, setBusyAction] = useState<'approve' | 'cancel' | 'complete' | 'pdf' | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [actionSuccess, setActionSuccess] = useState<string | null>(null);

  const hasPatterns = job.patterns && job.patterns.length > 0;
  const prodStatus: ProductionStatus = job.productionStatus ?? 'Draft';
  const prodBadge = PRODUCTION_BADGE[prodStatus];

  const isApprovableSolverStatus =
    job.solverStatus === 'Optimal' || job.solverStatus === 'Feasible' || job.solverStatus === 'Partial';
  const canApproveNow =
    canApprovePlan(userRole) &&
    prodStatus === 'Draft' &&
    job.jobStatus === 'Completed' &&
    job.sanityCheckPassed &&
    isApprovableSolverStatus &&
    hasPatterns;

  const canCompleteNow = canCompletePlan(userRole) && prodStatus === 'Approved';
  const canCancelNow = canApprovePlan(userRole) && prodStatus === 'Approved';
  const canDownloadPdfNow =
    canDownloadPdf(userRole) && (prodStatus === 'Approved' || prodStatus === 'Executed');

  const handleCancelApproval = async () => {
    setBusyAction('cancel');
    setActionError(null);
    setActionSuccess(null);
    try {
      const updated = await apiRequest<CuttingJobDto>(`/api/cutting-jobs/${job.id}/cancel`, {
        method: 'POST',
      });
      setActionSuccess('Plan onayı iptal edildi ve rezerve edilen stoklar kullanılabilir envantere iade edildi.');
      onJobUpdated?.(updated);
    } catch (err) {
      setActionError(formatApiError(err));
    } finally {
      setBusyAction(null);
    }
  };

  const handleApprove = async () => {
    setBusyAction('approve');
    setActionError(null);
    setActionSuccess(null);
    try {
      const updated = await apiRequest<CuttingJobDto>(`/api/cutting-jobs/${job.id}/approve`, {
        method: 'POST',
      });
      setActionSuccess('Plan onaylandı ve gerekli stok miktarı başarıyla rezerve edildi.');
      onJobUpdated?.(updated);
    } catch (err) {
      setActionError(formatApiError(err));
    } finally {
      setBusyAction(null);
    }
  };

  const handleComplete = async () => {
    setBusyAction('complete');
    setActionError(null);
    setActionSuccess(null);
    try {
      const updated = await apiRequest<CuttingJobDto>(`/api/cutting-jobs/${job.id}/complete`, {
        method: 'POST',
      });
      const remCreated = (updated.stockMovements ?? []).filter((m) => m.movementType === 'RemnantCreated').length;
      setActionSuccess(
        remCreated > 0
          ? `Kesim tamamlandı, rezervasyon tüketime dönüştürüldü ve ${remCreated} artık grubu envantere eklendi.`
          : 'Kesim tamamlandı ve rezerve edilen stoklar tüketime dönüştürüldü.'
      );
      onJobUpdated?.(updated);
    } catch (err) {
      setActionError(formatApiError(err));
    } finally {
      setBusyAction(null);
    }
  };

  const handleDownloadPdf = async () => {
    setBusyAction('pdf');
    setActionError(null);
    try {
      await apiDownloadBlob(`/api/cutting-jobs/${job.id}/pdf`, `${job.jobNumber}-CutSheet.pdf`);
    } catch (err) {
      setActionError(formatApiError(err));
    } finally {
      setBusyAction(null);
    }
  };

  return (
    <div className="space-y-5">
      {/* Header Banner */}
      <div className="bg-white border border-slate-200 rounded-xl p-5 shadow-sm space-y-3">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div>
            <div className="flex flex-wrap items-center gap-2">
              <h3 className="text-lg font-bold font-mono text-slate-900">{job.jobNumber}</h3>
              <StatusBadge status={job.solverStatus} timeLimitReached={job.timeLimitReached} />
              <span
                data-testid="production-status-badge"
                className={`inline-flex items-center px-2.5 py-0.5 rounded-full text-xs font-semibold border ${prodBadge.cls}`}
              >
                {prodBadge.label}
              </span>
            </div>
            <p className="text-xs text-slate-500 mt-1">
              Makine: <strong>{job.machineProfileName}</strong> • Mod:{' '}
              <strong>{job.mode === 'Roll1D' ? '1D Rulo Dilimleme' : '2D Giyotin Levha'}</strong> • Strateji:{' '}
              <span className="font-mono">{job.selectedStrategy || '-'}</span> • Süre:{' '}
              <span className="font-mono">{job.solveTimeMs} ms</span>
            </p>
          </div>

          <div className="flex flex-wrap items-center gap-2">
            {canApproveNow && (
              <button
                type="button"
                disabled={busyAction !== null}
                onClick={() => void handleApprove()}
                className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-700 disabled:opacity-50 text-white text-xs font-semibold shadow-sm"
              >
                <ShieldCheck className="w-4 h-4" />
                {busyAction === 'approve' ? 'Onaylanıyor...' : 'Planı Onayla & Stok Rezerve Et'}
              </button>
            )}

            {canCancelNow && (
              <button
                type="button"
                disabled={busyAction !== null}
                onClick={() => void handleCancelApproval()}
                className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-amber-300 bg-amber-50 hover:bg-amber-100 disabled:opacity-50 text-amber-900 text-xs font-semibold"
              >
                <RotateCcw className="w-4 h-4" />
                {busyAction === 'cancel' ? 'İptal Ediliyor...' : 'Onayı İptal Et'}
              </button>
            )}

            {canCompleteNow && (
              <button
                type="button"
                disabled={busyAction !== null}
                onClick={() => void handleComplete()}
                className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-emerald-600 hover:bg-emerald-700 disabled:opacity-50 text-white text-xs font-semibold shadow-sm"
              >
                <CheckSquare className="w-4 h-4" />
                {busyAction === 'complete' ? 'Tamamlanıyor...' : 'Kesimi Tamamla & Artıkları Al'}
              </button>
            )}

            {canDownloadPdfNow && (
              <button
                type="button"
                disabled={busyAction !== null}
                onClick={() => void handleDownloadPdf()}
                className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg border border-slate-300 bg-white hover:bg-slate-50 disabled:opacity-50 text-slate-800 text-xs font-semibold"
              >
                <FileDown className="w-4 h-4 text-indigo-600" />
                {busyAction === 'pdf' ? 'PDF Hazırlanıyor...' : 'Üretim Emri PDF İndir'}
              </button>
            )}

            <div className="text-xs text-right ml-1">
              {job.sanityCheckPassed ? (
                <span className="inline-flex items-center gap-1 text-emerald-700 font-semibold">
                  <CheckCircle2 className="w-4 h-4" /> Geometrik Doğrulama Geçti
                </span>
              ) : (
                <span className="inline-flex items-center gap-1 text-rose-700 font-semibold">
                  <AlertTriangle className="w-4 h-4" /> Doğrulama Hatası
                </span>
              )}
            </div>
          </div>
        </div>

        {actionError && (
          <div role="alert" className="p-3 rounded-lg bg-red-50 border border-red-200 text-red-700 text-xs flex items-start gap-2">
            <AlertCircle className="w-4 h-4 shrink-0 mt-0.5" />
            <span>{actionError}</span>
          </div>
        )}

        {actionSuccess && (
          <div className="p-3 rounded-lg bg-emerald-50 border border-emerald-200 text-emerald-800 text-xs flex items-start gap-2">
            <CheckCircle2 className="w-4 h-4 shrink-0 mt-0.5" />
            <span>{actionSuccess}</span>
          </div>
        )}

        {job.statusReason && (
          <div className="text-xs text-slate-700 bg-slate-50 border border-slate-200 rounded-lg px-3 py-2">
            {job.statusReason}
          </div>
        )}

        {/* KPI Cards */}
        <div className="grid grid-cols-2 lg:grid-cols-5 gap-3 pt-1">
          <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
            <div className="text-[11px] text-slate-500">Kullanılan Stok (Naif vs. Opt.)</div>
            <div className="text-xl font-bold text-slate-900 mt-0.5">
              {job.totalStockUsed} {job.mode === 'Roll1D' ? 'Rulo' : 'Levha'}
            </div>
            {job.baselineComparable ? (
              <div className="text-[11px] text-slate-600 font-medium">
                Naif: {job.baselineStockUsed} {job.mode === 'Roll1D' ? 'Rulo' : 'Levha'} → Opt: {job.totalStockUsed}{' '}
                {job.mode === 'Roll1D' ? 'Rulo' : 'Levha'}
              </div>
            ) : (
              <div className="text-[11px] text-amber-700">Stok kıyası: Karşılaştırılamaz</div>
            )}
            {job.mode === 'Roll1D' && job.uniqueSetups !== null && (
              <div className="text-[11px] text-slate-500">
                Setup: {job.uniqueSetups} • Bıçak Değişimi: {job.knifeChanges ?? 0}
              </div>
            )}
          </div>

          <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
            <div className="text-[11px] text-slate-500">Atık Fire Oranı</div>
            <div className="text-xl font-bold text-slate-900 mt-0.5">%{job.totalWastePercent.toFixed(2)}</div>
            <div className="text-[11px] text-slate-500">Verimlilik: %{job.totalEfficiencyPercent.toFixed(2)}</div>
          </div>

          <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
            <div className="text-[11px] text-slate-500">Toplam Maliyet</div>
            <div className="text-xl font-bold text-slate-900 mt-0.5">
              {job.totalCost.toLocaleString('tr-TR')} ₺
            </div>
            <div className="text-[11px] text-slate-500">Artık Sayısı: {job.remnantsGenerated.length}</div>
          </div>

          <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
            <div className="text-[11px] text-slate-500">Fire Azalımı (Naif vs. Opt.)</div>
            {job.baselineComparable && job.wasteReductionPercent !== null ? (
              <>
                <div className="text-xl font-bold text-emerald-700 mt-0.5">
                  {job.wasteReductionPercent >= 0 ? '+' : ''}
                  {job.wasteReductionPercent.toFixed(2)} yp
                </div>
                <div className="text-[11px] text-slate-500">
                  Naif: %{job.baselineWastePercent.toFixed(2)} → Opt: %{job.totalWastePercent.toFixed(2)}
                </div>
              </>
            ) : (
              <>
                <div className="text-sm font-semibold text-amber-700 mt-1">Karşılaştırılamaz</div>
                <div className="text-[11px] text-slate-500">Tasarruf hesaplanmadı</div>
              </>
            )}
          </div>

          <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
            <div className="text-[11px] text-slate-500">Maliyet Tasarrufu</div>
            {job.baselineComparable && job.costSavings !== null ? (
              <>
                <div className="text-xl font-bold text-emerald-700 mt-0.5">
                  {job.costSavings.toLocaleString('tr-TR')} ₺
                </div>
                <div className="text-[11px] text-slate-500">
                  Naif: {job.baselineTotalCost.toLocaleString('tr-TR')} ₺
                  {job.costSavingsPercent !== null ? ` (%${job.costSavingsPercent.toFixed(1)})` : ''}
                </div>
              </>
            ) : (
              <>
                <div className="text-sm font-semibold text-amber-700 mt-1">—</div>
                <div className="text-[11px] text-slate-500">Karşılaştırılamaz</div>
              </>
            )}
          </div>
        </div>

        {!job.baselineComparable && job.baselineIncomparableReason && (
          <div className="p-3 rounded-lg bg-amber-50 border border-amber-200 text-amber-900 text-xs flex items-start gap-2">
            <Info className="w-4 h-4 shrink-0 mt-0.5 text-amber-700" />
            <div>
              <strong>Naif Karşılaştırma Yapılamadı:</strong> {job.baselineIncomparableReason}
            </div>
          </div>
        )}
      </div>

      {/* Unfulfilled Orders Table (clearly visible before approving partial plans) */}
      {job.unfulfilledOrders && job.unfulfilledOrders.length > 0 && (
        <div className="bg-amber-50 border border-amber-200 rounded-xl p-4 space-y-2">
          <h4 className="text-sm font-semibold text-amber-900 flex items-center gap-1.5">
            <AlertTriangle className="w-4 h-4 text-amber-700" />
            Karşılanamayan Sipariş Kalemleri ({job.unfulfilledOrders.length})
            {prodStatus === 'Draft' && ' — Onay Öncesi Kontrol'}
          </h4>
          <div className="overflow-x-auto bg-white rounded-lg border border-amber-200">
            <table className="min-w-full text-xs">
              <thead className="bg-amber-100/60 text-amber-900">
                <tr>
                  <th className="px-3 py-2 text-left">Sipariş Kalemi ID</th>
                  <th className="px-3 py-2 text-right">İstenen</th>
                  <th className="px-3 py-2 text-right">Karşılanan</th>
                  <th className="px-3 py-2 text-right">Eksik</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-amber-100">
                {job.unfulfilledOrders.map((u) => (
                  <tr key={u.order_item_id}>
                    <td className="px-3 py-2 font-mono">{u.order_item_id}</td>
                    <td className="px-3 py-2 text-right">{u.requested_quantity}</td>
                    <td className="px-3 py-2 text-right">{u.fulfilled_quantity}</td>
                    <td className="px-3 py-2 text-right font-bold text-rose-700">{u.unfulfilled_quantity}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {/* Stock Reservations & Movements Audit Trail */}
      {((job.reservations && job.reservations.length > 0) || (job.stockMovements && job.stockMovements.length > 0)) && (
        <div className="bg-white border border-slate-200 rounded-xl p-4 shadow-sm space-y-3">
          <h4 className="text-sm font-semibold text-slate-900">Stok Rezervasyonları ve Hareketler</h4>
          {job.reservations && job.reservations.length > 0 && (
            <div className="overflow-x-auto">
              <table className="min-w-full text-xs">
                <thead className="bg-slate-50 text-slate-600">
                  <tr>
                    <th className="px-3 py-2 text-left">Stok Kodu</th>
                    <th className="px-3 py-2 text-right">Miktar</th>
                    <th className="px-3 py-2 text-left">Durum</th>
                    <th className="px-3 py-2 text-left">Rezerve Zamanı</th>
                    <th className="px-3 py-2 text-left">Tüketim Zamanı</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100">
                  {job.reservations.map((r) => (
                    <tr key={r.id}>
                      <td className="px-3 py-2 font-mono font-semibold">{r.stockCode}</td>
                      <td className="px-3 py-2 text-right font-mono">
                        {r.quantity} {job.mode === 'Roll1D' ? 'Rulo' : 'Levha'}
                      </td>
                      <td className="px-3 py-2">
                        <span
                          className={`px-2 py-0.5 rounded-full font-semibold ${
                            r.status === 'Consumed'
                              ? 'bg-emerald-100 text-emerald-800'
                              : 'bg-indigo-100 text-indigo-800'
                          }`}
                        >
                          {r.status === 'Consumed' ? 'Tüketildi' : 'Rezerve'}
                        </span>
                      </td>
                      <td className="px-3 py-2 text-slate-500">{new Date(r.reservedAtUtc).toLocaleString('tr-TR')}</td>
                      <td className="px-3 py-2 text-slate-500">
                        {r.consumedAtUtc ? new Date(r.consumedAtUtc).toLocaleString('tr-TR') : '—'}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          {job.stockMovements && job.stockMovements.length > 0 && (
            <div className="space-y-1 pt-2 border-t border-slate-100">
              <div className="text-[11px] font-semibold text-slate-500 uppercase">Hareket Günlüğü</div>
              {job.stockMovements.map((m) => (
                <div key={m.id} className="text-xs text-slate-700 flex flex-wrap items-center justify-between gap-2 py-1">
                  <span>
                    <strong className="font-mono text-indigo-700">[{m.movementType}]</strong>{' '}
                    <span className="font-mono">{m.stockCode}</span> ({m.quantity} adet) — {m.notes}
                  </span>
                  <span className="text-[11px] text-slate-400">{new Date(m.occurredAtUtc).toLocaleString('tr-TR')}</span>
                </div>
              ))}
            </div>
          )}
        </div>
      )}

      {/* Interactive SVG Map */}
      {hasPatterns && (
        <div className="bg-white border border-slate-200 rounded-xl p-5 shadow-sm space-y-3">
          <h4 className="text-sm font-semibold text-slate-900">
            {job.mode === 'Roll1D' ? 'Etkileşimli 1D Rulo Dilimleme Haritası' : 'Etkileşimli 2D Giyotin Levha Haritası'}
          </h4>
          {job.mode === 'Roll1D' ? (
            <CuttingMap1D patterns={job.patterns} />
          ) : (
            <CuttingMap2D patterns={job.patterns} />
          )}
        </div>
      )}
    </div>
  );
};
