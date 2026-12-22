import React, { useState } from 'react';
import { AlertCircle, CheckCircle2, RefreshCw, Upload, X } from 'lucide-react';
import { readSpreadsheetRows, type ParsedRow, type RowSubmitResult } from '../lib/bulkImport';
import { formatApiError } from '../lib/apiClient';

interface BulkImportModalProps<TPayload> {
  title: string;
  templateHint: string;
  onClose: () => void;
  validateRows: (rows: Record<string, string>[]) => ParsedRow<TPayload>[];
  getRowLabel: (payload: TPayload) => string;
  submitOne: (payload: TPayload) => Promise<void>;
  onComplete: () => void;
}

export function BulkImportModal<TPayload>({
  title,
  templateHint,
  onClose,
  validateRows,
  getRowLabel,
  submitOne,
  onComplete,
}: BulkImportModalProps<TPayload>) {
  const [parsed, setParsed] = useState<ParsedRow<TPayload>[]>([]);
  const [fileError, setFileError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [results, setResults] = useState<RowSubmitResult<TPayload>[] | null>(null);

  const validRows = parsed.filter((r) => r.payload !== null);
  const invalidRows = parsed.filter((r) => r.payload === null);

  const handleFileChange = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    if (!file) return;
    setFileError(null);
    setResults(null);
    try {
      const rawRows = await readSpreadsheetRows(file);
      if (rawRows.length === 0) {
        setFileError('Dosya boş veya geçerli veri satırı bulunamadı.');
        setParsed([]);
        return;
      }
      setParsed(validateRows(rawRows));
    } catch (err) {
      setFileError(`Dosya okunamadı: ${formatApiError(err)}`);
    }
  };

  const runSubmission = async (targets: { rowNumber: number; payload: TPayload }[]) => {
    setSubmitting(true);
    const out: RowSubmitResult<TPayload>[] = [];
    for (const item of targets) {
      try {
        await submitOne(item.payload);
        out.push({
          rowNumber: item.rowNumber,
          label: getRowLabel(item.payload),
          payload: item.payload,
          status: 'saved',
        });
      } catch (err) {
        out.push({
          rowNumber: item.rowNumber,
          label: getRowLabel(item.payload),
          payload: item.payload,
          status: 'failed',
          errorMessage: formatApiError(err),
        });
      }
    }
    setResults((prev) => {
      if (!prev) return out;
      const savedBefore = prev.filter((r) => r.status === 'saved');
      return [...savedBefore, ...out];
    });
    setSubmitting(false);
    if (out.some((r) => r.status === 'saved')) {
      onComplete();
    }
  };

  const handleConfirm = () => {
    const targets = validRows.map((r) => ({ rowNumber: r.rowNumber, payload: r.payload! }));
    void runSubmission(targets);
  };

  const handleRetryFailed = () => {
    if (!results) return;
    const failed = results
      .filter((r) => r.status === 'failed')
      .map((r) => ({ rowNumber: r.rowNumber, payload: r.payload }));
    void runSubmission(failed);
  };

  const savedResults = results?.filter((r) => r.status === 'saved') ?? [];
  const failedResults = results?.filter((r) => r.status === 'failed') ?? [];

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/50 p-4">
      <div className="bg-white rounded-xl shadow-xl border border-slate-200 max-w-4xl w-full max-h-[90vh] flex flex-col">
        <div className="flex items-center justify-between px-5 py-4 border-b border-slate-200">
          <div className="flex items-center gap-2 font-semibold text-slate-900">
            <Upload className="w-5 h-5 text-indigo-600" />
            <span>{title}</span>
          </div>
          <button type="button" onClick={onClose} className="p-1 text-slate-400 hover:text-slate-700">
            <X className="w-5 h-5" />
          </button>
        </div>

        <div className="p-5 overflow-y-auto space-y-4 flex-1">
          <div className="bg-slate-50 border border-slate-200 rounded-lg p-3 text-xs text-slate-600">
            <div className="font-semibold text-slate-800 mb-1">Beklenen Sütunlar (.csv veya .xlsx):</div>
            <code className="block break-all">{templateHint}</code>
          </div>

          <div>
            <input
              type="file"
              accept=".csv,.xlsx"
              onChange={(e) => void handleFileChange(e)}
              className="block w-full text-sm text-slate-600 file:mr-4 file:py-2 file:px-4 file:rounded-lg file:border-0 file:text-sm file:font-semibold file:bg-indigo-50 file:text-indigo-700 hover:file:bg-indigo-100"
            />
          </div>

          {fileError && (
            <div className="p-3 rounded-lg bg-red-50 border border-red-200 text-red-700 text-sm flex items-center gap-2">
              <AlertCircle className="w-4 h-4 shrink-0" />
              <span>{fileError}</span>
            </div>
          )}

          {parsed.length > 0 && !results && (
            <div className="space-y-3">
              <div className="flex flex-wrap items-center gap-3 text-sm">
                <span className="px-2.5 py-1 rounded-full bg-slate-100 text-slate-800 font-medium">
                  Toplam Satır: {parsed.length}
                </span>
                <span className="px-2.5 py-1 rounded-full bg-emerald-50 text-emerald-700 font-medium">
                  Geçerli: {validRows.length}
                </span>
                <span className="px-2.5 py-1 rounded-full bg-rose-50 text-rose-700 font-medium">
                  Hatalı: {invalidRows.length}
                </span>
              </div>

              <div className="overflow-x-auto border border-slate-200 rounded-lg">
                <table className="min-w-full text-xs">
                  <thead className="bg-slate-50 text-slate-600 uppercase">
                    <tr>
                      <th className="px-3 py-2 text-left">Satır</th>
                      <th className="px-3 py-2 text-left">Durum</th>
                      <th className="px-3 py-2 text-left">Özet / Alan Hataları</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-200">
                    {parsed.map((r) => {
                      const errEntries = Object.entries(r.errors);
                      return (
                        <tr key={r.rowNumber} className={errEntries.length > 0 ? 'bg-rose-50/60' : ''}>
                          <td className="px-3 py-2 font-mono font-semibold">#{r.rowNumber}</td>
                          <td className="px-3 py-2">
                            {errEntries.length === 0 ? (
                              <span className="text-emerald-700 font-semibold">Geçerli</span>
                            ) : (
                              <span className="text-rose-700 font-semibold">Hatalı</span>
                            )}
                          </td>
                          <td className="px-3 py-2">
                            {errEntries.length === 0 ? (
                              <span className="text-slate-700">{getRowLabel(r.payload!)}</span>
                            ) : (
                              <ul className="list-disc list-inside text-rose-700 space-y-0.5">
                                {errEntries.map(([field, msg]) => (
                                  <li key={field}>
                                    <span className="font-semibold">{field}:</span> {msg}
                                  </li>
                                ))}
                              </ul>
                            )}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {results && (
            <div className="space-y-3">
              <div className="p-3 rounded-lg border bg-slate-50 flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-3 text-sm">
                  <span className="inline-flex items-center gap-1 text-emerald-700 font-semibold">
                    <CheckCircle2 className="w-4 h-4" /> Kaydedilen: {savedResults.length}
                  </span>
                  <span className="inline-flex items-center gap-1 text-rose-700 font-semibold">
                    <AlertCircle className="w-4 h-4" /> Başarısız: {failedResults.length}
                  </span>
                </div>
                {failedResults.length > 0 && (
                  <button
                    type="button"
                    disabled={submitting}
                    onClick={handleRetryFailed}
                    className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg bg-amber-600 text-white text-xs font-semibold hover:bg-amber-700 disabled:opacity-50"
                  >
                    <RefreshCw className="w-3.5 h-3.5" /> Başarısızları Yeniden Gönder ({failedResults.length})
                  </button>
                )}
              </div>

              <div className="overflow-x-auto border border-slate-200 rounded-lg">
                <table className="min-w-full text-xs">
                  <thead className="bg-slate-50 text-slate-600 uppercase">
                    <tr>
                      <th className="px-3 py-2 text-left">Satır</th>
                      <th className="px-3 py-2 text-left">Kayıt</th>
                      <th className="px-3 py-2 text-left">Sonuç</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-200">
                    {results.map((r) => (
                      <tr key={`${r.rowNumber}-${r.label}`} className={r.status === 'failed' ? 'bg-rose-50/50' : 'bg-emerald-50/30'}>
                        <td className="px-3 py-2 font-mono">#{r.rowNumber}</td>
                        <td className="px-3 py-2 font-medium">{r.label}</td>
                        <td className="px-3 py-2">
                          {r.status === 'saved' ? (
                            <span className="text-emerald-700 font-semibold">Kaydedildi</span>
                          ) : (
                            <span className="text-rose-700">{r.errorMessage}</span>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}
        </div>

        <div className="px-5 py-3.5 border-t border-slate-200 flex items-center justify-end gap-2">
          <button
            type="button"
            onClick={onClose}
            className="px-4 py-2 rounded-lg border border-slate-300 text-sm font-medium text-slate-700 hover:bg-slate-50"
          >
            Kapat
          </button>
          {!results && validRows.length > 0 && (
            <button
              type="button"
              disabled={submitting}
              onClick={handleConfirm}
              className="px-4 py-2 rounded-lg bg-indigo-600 text-white text-sm font-semibold hover:bg-indigo-700 disabled:opacity-50"
            >
              {submitting ? 'Gönderiliyor...' : `Geçerli Satırları Kaydet (${validRows.length})`}
            </button>
          )}
        </div>
      </div>
    </div>
  );
}
