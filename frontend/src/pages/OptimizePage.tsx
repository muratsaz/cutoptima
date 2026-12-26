import React, { useEffect, useMemo, useState } from 'react';
import { AlertCircle, AlertTriangle, Play } from 'lucide-react';
import { ApiError, apiRequest, formatApiError } from '../lib/apiClient';
import { useOptionalAuth } from '../context/AuthContext';
import { JobResultPanel } from '../components/JobResultPanel';
import { StatusBadge } from '../components/StatusBadge';
import type {
  CuttingJobDto,
  MachineProfileDto,
  OptimizationMode,
  OrderDto,
  SolverOutcomeStatus,
  StockItemDto,
} from '../types/api';

export const OptimizePage: React.FC = () => {
  const auth = useOptionalAuth();
  const [machines, setMachines] = useState<MachineProfileDto[]>([]);
  const [stocks, setStocks] = useState<StockItemDto[]>([]);
  const [orders, setOrders] = useState<OrderDto[]>([]);

  const [machineId, setMachineId] = useState('');
  const [selectedStockIds, setSelectedStockIds] = useState<string[]>([]);
  const [selectedOrderIds, setSelectedOrderIds] = useState<string[]>([]);
  const [optMode, setOptMode] = useState<OptimizationMode>('MinWaste');
  const [maxSeconds, setMaxSeconds] = useState('10');
  const [maxAllowedSeconds, setMaxAllowedSeconds] = useState<number>(120);

  const [running, setRunning] = useState(false);
  const [error, setError] = useState<{ message: string; solverStatus?: SolverOutcomeStatus; jobId?: string } | null>(null);
  const [resultJob, setResultJob] = useState<CuttingJobDto | null>(null);

  useEffect(() => {
    const load = async () => {
      try {
        const [m, s, o, limits] = await Promise.all([
          apiRequest<MachineProfileDto[]>('/api/machine-profiles'),
          apiRequest<StockItemDto[]>('/api/stocks'),
          apiRequest<OrderDto[]>('/api/orders'),
          apiRequest<{ minSolveSeconds: number; maxSolveSeconds: number }>('/api/cutting-jobs/limits').catch(() => null),
        ]);
        if (limits && Number.isFinite(limits.maxSolveSeconds) && limits.maxSolveSeconds > 0) {
          setMaxAllowedSeconds(limits.maxSolveSeconds);
        }
        setMachines(m);
        setStocks(s.filter((st) => st.status === 'Available' && st.quantity > 0));
        setOrders(o);
        if (m.length > 0) setMachineId(m[0].id);
      } catch (err) {
        setError({ message: formatApiError(err) });
      }
    };
    void load();
  }, []);

  const selectedMachine = machines.find((m) => m.id === machineId) ?? null;

  // Live compatibility validation warnings (mode + MaterialTypeId)
  const validationWarnings = useMemo(() => {
    const warns: string[] = [];
    if (!selectedMachine) return warns;

    const chosenOrders = orders.filter((o) => selectedOrderIds.includes(o.id));
    const chosenStocks = stocks.filter((s) => selectedStockIds.includes(s.id));

    const wrongModeOrders = chosenOrders.filter((o) => o.mode !== selectedMachine.mode);
    if (wrongModeOrders.length > 0) {
      warns.push(`Makine modu (${selectedMachine.mode}) ile uyumsuz sipariş seçili: ${wrongModeOrders.map((o) => o.orderNumber).join(', ')}`);
    }

    const wrongModeStocks = chosenStocks.filter((s) => s.mode !== selectedMachine.mode);
    if (wrongModeStocks.length > 0) {
      warns.push(`Makine modu (${selectedMachine.mode}) ile uyumsuz stok seçili: ${wrongModeStocks.map((s) => s.code).join(', ')}`);
    }

    const orderMats = [...new Set(chosenOrders.map((o) => o.materialTypeId))];
    if (orderMats.length > 1) {
      warns.push('Seçilen siparişler farklı malzeme türlerine ait; tek iş yalnızca tek malzeme türüyle çalışır.');
    } else if (orderMats.length === 1) {
      const mismatchedStocks = chosenStocks.filter((s) => s.materialTypeId !== orderMats[0]);
      if (mismatchedStocks.length > 0) {
        warns.push(
          `Sipariş malzemesiyle uyumsuz stok seçili: ${mismatchedStocks.map((s) => `${s.code} (${s.materialTypeName})`).join(', ')}`
        );
      }
    }

    return warns;
  }, [selectedMachine, orders, stocks, selectedOrderIds, selectedStockIds]);

  const toggleId = (list: string[], id: string, setter: (v: string[]) => void) => {
    setter(list.includes(id) ? list.filter((x) => x !== id) : [...list, id]);
  };

  const parsedMaxSeconds = Number(maxSeconds.replace(',', '.'));
  const maxSecondsError =
    !maxSeconds.trim() || !Number.isFinite(parsedMaxSeconds) || parsedMaxSeconds <= 0 || parsedMaxSeconds > maxAllowedSeconds
      ? `Çözüm süresi 0 ile ${maxAllowedSeconds} saniye arasında olmalıdır (örn. 0.05 veya 10).`
      : null;

  const handleRun = async (e: React.FormEvent) => {
    e.preventDefault();
    if (maxSecondsError) return;
    setError(null);
    setResultJob(null);
    setRunning(true);
    try {
      const job = await apiRequest<CuttingJobDto>('/api/cutting-jobs/optimize', {
        method: 'POST',
        body: JSON.stringify({
          machineProfileId: machineId,
          stockItemIds: selectedStockIds,
          orderIds: selectedOrderIds,
          optimizationMode: optMode,
          maxSolveSeconds: parsedMaxSeconds,
        }),
      });
      setResultJob(job);
    } catch (err) {
      if (err instanceof ApiError && err.problem?.solverStatus) {
        setError({
          message: formatApiError(err),
          solverStatus: err.problem.solverStatus as SolverOutcomeStatus,
          jobId: err.problem.jobId,
        });
      } else {
        setError({ message: formatApiError(err) });
      }
    } finally {
      setRunning(false);
    }
  };

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-slate-900">Kesim Optimizasyonu Çalıştır</h1>
        <p className="text-sm text-slate-500">
          Makine profili, stok ve sipariş seçip Python çözücü üzerinden 1D/2D kesim planı üretin (envanter miktarları değiştirilmez).
        </p>
      </div>

      <form onSubmit={(e) => void handleRun(e)} className="bg-white border border-slate-200 rounded-xl p-5 shadow-sm space-y-5">
        <div className="grid grid-cols-1 sm:grid-cols-3 gap-4">
          <div>
            <label className="block text-xs font-semibold text-slate-700 mb-1">Makine Profili</label>
            <select
              value={machineId}
              onChange={(e) => {
                setMachineId(e.target.value);
                setSelectedStockIds([]);
                setSelectedOrderIds([]);
              }}
              className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm"
            >
              {machines.map((m) => (
                <option key={m.id} value={m.id}>
                  {m.name} ({m.mode === 'Roll1D' ? '1D Rulo' : '2D Levha'})
                </option>
              ))}
            </select>
          </div>

          <div>
            <label className="block text-xs font-semibold text-slate-700 mb-1">Optimizasyon Hedefi</label>
            <select
              value={optMode}
              onChange={(e) => setOptMode(e.target.value as OptimizationMode)}
              className="w-full px-3 py-2 rounded-lg border border-slate-300 text-sm"
            >
              <option value="MinWaste">En Az Fire (MinWaste)</option>
              <option value="MinSetups">En Az Setup / Levha (MinSetups)</option>
              <option value="Balanced">Dengeli (Balanced)</option>
            </select>
          </div>

          <div>
            <label htmlFor="max-solve-seconds" className="block text-xs font-semibold text-slate-700 mb-1">
              Maks. Çözüm Süresi (sn)
            </label>
            <input
              id="max-solve-seconds"
              type="number"
              step="any"
              min="0.001"
              max={maxAllowedSeconds}
              value={maxSeconds}
              onChange={(e) => setMaxSeconds(e.target.value)}
              aria-invalid={!!maxSecondsError}
              className={`w-full px-3 py-2 rounded-lg border text-sm ${
                maxSecondsError ? 'border-rose-400 bg-rose-50/40' : 'border-slate-300'
              }`}
            />
            {maxSecondsError && (
              <p className="text-xs text-rose-700 mt-1" role="alert">
                {maxSecondsError}
              </p>
            )}
          </div>
        </div>

        <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
          {/* Stocks */}
          <div className="border border-slate-200 rounded-lg p-3 space-y-2">
            <div className="text-xs font-semibold uppercase text-slate-600">
              Stoklar ({selectedStockIds.length} seçili)
            </div>
            <div className="max-h-52 overflow-y-auto space-y-1.5">
              {stocks.map((s) => {
                const modeMismatch = selectedMachine && s.mode !== selectedMachine.mode;
                const checked = selectedStockIds.includes(s.id);
                return (
                  <label
                    key={s.id}
                    className={`flex items-center justify-between gap-2 p-2 rounded-lg border text-xs cursor-pointer ${
                      checked
                        ? modeMismatch
                          ? 'bg-rose-50 border-rose-300'
                          : 'bg-indigo-50 border-indigo-300'
                        : 'bg-slate-50 border-slate-200 hover:bg-slate-100'
                    }`}
                  >
                    <div className="flex items-center gap-2 min-w-0">
                      <input
                        type="checkbox"
                        checked={checked}
                        onChange={() => toggleId(selectedStockIds, s.id, setSelectedStockIds)}
                      />
                      <div className="truncate">
                        <span className="font-mono font-semibold text-slate-900">{s.code}</span>{' '}
                        <span className="text-slate-600">({s.materialTypeName})</span>
                        {s.isRemnant && (
                          <span className="ml-1.5 px-1.5 py-0.5 rounded bg-emerald-100 text-emerald-800 text-[10px] font-semibold">
                            Artık
                          </span>
                        )}
                      </div>
                    </div>
                    <span className="font-mono text-slate-600 shrink-0">
                      {s.mode === 'Roll1D' ? `${s.widthMm}mm×${s.rollLengthM}m` : `${s.widthMm}×${s.heightMm}mm`} ({s.quantity})
                    </span>
                  </label>
                );
              })}
            </div>
          </div>

          {/* Orders */}
          <div className="border border-slate-200 rounded-lg p-3 space-y-2">
            <div className="text-xs font-semibold uppercase text-slate-600">
              Siparişler ({selectedOrderIds.length} seçili)
            </div>
            <div className="max-h-52 overflow-y-auto space-y-1.5">
              {orders.map((o) => {
                const modeMismatch = selectedMachine && o.mode !== selectedMachine.mode;
                const checked = selectedOrderIds.includes(o.id);
                return (
                  <label
                    key={o.id}
                    className={`flex items-center justify-between gap-2 p-2 rounded-lg border text-xs cursor-pointer ${
                      checked
                        ? modeMismatch
                          ? 'bg-rose-50 border-rose-300'
                          : 'bg-indigo-50 border-indigo-300'
                        : 'bg-slate-50 border-slate-200 hover:bg-slate-100'
                    }`}
                  >
                    <div className="flex items-center gap-2 min-w-0">
                      <input
                        type="checkbox"
                        checked={checked}
                        onChange={() => toggleId(selectedOrderIds, o.id, setSelectedOrderIds)}
                      />
                      <div className="truncate">
                        <span className="font-mono font-semibold text-slate-900">{o.orderNumber}</span>{' '}
                        <span className="text-slate-600">— {o.customerName} ({o.materialTypeName})</span>
                      </div>
                    </div>
                    <span className="text-slate-500 shrink-0">{o.items.length} kalem</span>
                  </label>
                );
              })}
            </div>
          </div>
        </div>

        {validationWarnings.length > 0 && (
          <div className="p-3 rounded-lg bg-amber-50 border border-amber-200 text-amber-900 text-xs space-y-1">
            {validationWarnings.map((w, i) => (
              <div key={i} className="flex items-start gap-2">
                <AlertTriangle className="w-4 h-4 shrink-0 mt-0.5 text-amber-700" />
                <span>{w}</span>
              </div>
            ))}
          </div>
        )}

        <div className="flex justify-end">
          <button
            type="submit"
            disabled={
              running ||
              !!maxSecondsError ||
              !machineId ||
              selectedStockIds.length === 0 ||
              selectedOrderIds.length === 0
            }
            className="inline-flex items-center gap-2 px-5 py-2.5 rounded-lg bg-indigo-600 text-white text-sm font-semibold hover:bg-indigo-700 disabled:opacity-50"
          >
            <Play className="w-4 h-4" />
            {running ? 'Optimizasyon Çalışıyor...' : 'Optimizasyonu Çalıştır'}
          </button>
        </div>
      </form>

      {error && (
        <div className="p-4 rounded-xl bg-red-50 border border-red-200 text-red-800 space-y-2">
          <div className="flex flex-wrap items-center gap-2">
            <AlertCircle className="w-5 h-5 text-red-600" />
            <span className="font-semibold text-sm">Optimizasyon Hatası</span>
            {error.solverStatus && <StatusBadge status={error.solverStatus} />}
          </div>
          <p className="text-sm">{error.message}</p>
          {error.jobId && (
            <p className="text-xs font-mono text-red-700">Kaydedilen İş Kimliği (Job ID): {error.jobId}</p>
          )}
        </div>
      )}

      {resultJob && (
        <JobResultPanel
          job={resultJob}
          userRole={auth?.user?.role}
          onJobUpdated={setResultJob}
        />
      )}
    </div>
  );
};
