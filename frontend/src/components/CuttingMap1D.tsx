import React, { useState } from 'react';
import { RotateCcw, ZoomIn, ZoomOut } from 'lucide-react';
import type { CuttingPatternDto, Layout1D, Remnant1D, StripCut1D } from '../types/api';

const STRIP_COLORS = [
  '#3b82f6',
  '#8b5cf6',
  '#06b6d4',
  '#f59e0b',
  '#ec4899',
  '#6366f1',
  '#14b8a6',
  '#f97316',
];

function colorForOrder(orderId: string): string {
  let hash = 0;
  for (let i = 0; i < orderId.length; i++) {
    hash = (hash * 31 + orderId.charCodeAt(i)) | 0;
  }
  return STRIP_COLORS[Math.abs(hash) % STRIP_COLORS.length];
}

export const CuttingMap1D: React.FC<{ patterns: CuttingPatternDto[] }> = ({ patterns }) => {
  const [zoom, setZoom] = useState(1);
  const [pan, setPan] = useState({ x: 0, y: 0 });
  const [dragging, setDragging] = useState(false);
  const [dragStart, setDragStart] = useState({ x: 0, y: 0 });
  const [hoverInfo, setHoverInfo] = useState<string | null>(null);

  if (patterns.length === 0) {
    return (
      <div className="p-6 text-center text-sm text-slate-500 border border-dashed border-slate-300 rounded-xl">
        Görüntülenecek 1D dilimleme deseni bulunmuyor.
      </div>
    );
  }

  const maxStockW = Math.max(...patterns.map((p) => p.stockWidthMm), 1);
  const svgWidth = 960;
  const barWidth = 860;
  const barHeight = 58;
  const rowGap = 96;
  const startX = 50;
  const startY = 32;
  const svgHeight = startY + patterns.length * (barHeight + rowGap) + 20;

  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex flex-wrap items-center gap-3 text-xs text-slate-600">
          <span className="inline-flex items-center gap-1.5">
            <span className="w-3 h-3 rounded bg-blue-500 inline-block" /> Sipariş Şeridi
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="w-3 h-3 rounded bg-emerald-500 inline-block" /> Yeniden Kullanılabilir Artık
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="w-3 h-3 rounded bg-slate-400 inline-block" /> Kenar Trim / Fire
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="w-3 border-t-2 border-dashed border-red-600 inline-block" /> Bıçak Konumu
          </span>
        </div>

        <div className="flex items-center gap-1.5">
          <button
            type="button"
            onClick={() => setZoom((z) => Math.min(3, +(z + 0.25).toFixed(2)))}
            className="p-1.5 rounded-lg border border-slate-200 bg-white hover:bg-slate-50"
            title="Yakınlaştır"
          >
            <ZoomIn className="w-4 h-4" />
          </button>
          <button
            type="button"
            onClick={() => setZoom((z) => Math.max(0.5, +(z - 0.25).toFixed(2)))}
            className="p-1.5 rounded-lg border border-slate-200 bg-white hover:bg-slate-50"
            title="Uzaklaştır"
          >
            <ZoomOut className="w-4 h-4" />
          </button>
          <button
            type="button"
            onClick={() => {
              setZoom(1);
              setPan({ x: 0, y: 0 });
            }}
            className="p-1.5 rounded-lg border border-slate-200 bg-white hover:bg-slate-50"
            title="Sıfırla"
          >
            <RotateCcw className="w-4 h-4" />
          </button>
        </div>
      </div>

      {hoverInfo && (
        <div className="px-3 py-2 rounded-lg bg-slate-900 text-white text-xs font-medium">
          {hoverInfo}
        </div>
      )}

      <div
        className="border border-slate-200 rounded-xl bg-white overflow-hidden cursor-grab active:cursor-grabbing select-none"
        onMouseDown={(e) => {
          setDragging(true);
          setDragStart({ x: e.clientX - pan.x, y: e.clientY - pan.y });
        }}
        onMouseMove={(e) => {
          if (!dragging) return;
          setPan({ x: e.clientX - dragStart.x, y: e.clientY - dragStart.y });
        }}
        onMouseUp={() => setDragging(false)}
        onMouseLeave={() => {
          setDragging(false);
          setHoverInfo(null);
        }}
      >
        <svg viewBox={`0 0 ${svgWidth} ${svgHeight}`} className="w-full h-auto max-h-[520px]">
          <defs>
            <pattern id="scrapHatch1D" width="8" height="8" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
              <rect width="8" height="8" fill="#f1f5f9" />
              <line x1="0" y1="0" x2="0" y2="8" stroke="#94a3b8" strokeWidth="2" />
            </pattern>
          </defs>

          <g transform={`translate(${pan.x}, ${pan.y}) scale(${zoom})`}>
            {patterns.map((pat, pIdx) => {
              const layout = pat.layout as Layout1D;
              const strips: StripCut1D[] = Array.isArray(layout?.strips) ? layout.strips : [];
              const knives: number[] = Array.isArray(layout?.knife_positions_mm) ? layout.knife_positions_mm : [];
              const remnants = (pat.remnants as Remnant1D[]) ?? [];
              const trimL = layout?.edge_trim_left_mm ?? 0;
              const trimR = layout?.edge_trim_right_mm ?? 0;

              const scale = barWidth / maxStockW;
              const rollPx = pat.stockWidthMm * scale;
              const y = startY + pIdx * (barHeight + rowGap);

              return (
                <g key={pat.id}>
                  {/* Header */}
                  <text x={startX} y={y - 10} className="fill-slate-800 text-[12px] font-semibold">
                    Desen #{pat.patternIndex} — {pat.stockCode} ({pat.stockWidthMm} mm × {pat.stockLengthM ?? '-'} m)
                    {' '}• Tekrar: {pat.repeatCount}× • Bıçak: {pat.knivesUsed ?? knives.length} • Fire: %{pat.wastePercent.toFixed(2)}
                  </text>

                  {/* Roll background (hatched scrap) */}
                  <rect
                    x={startX}
                    y={y}
                    width={rollPx}
                    height={barHeight}
                    fill="url(#scrapHatch1D)"
                    stroke="#334155"
                    strokeWidth="1.5"
                    rx="4"
                  />

                  {/* Left edge trim */}
                  {trimL > 0 && (
                    <rect
                      x={startX}
                      y={y}
                      width={trimL * scale}
                      height={barHeight}
                      fill="#64748b"
                      opacity="0.65"
                      onMouseEnter={() => setHoverInfo(`Sol Kenar Trim: 0 – ${trimL} mm`)}
                    />
                  )}

                  {/* Right edge trim */}
                  {trimR > 0 && (
                    <rect
                      x={startX + (pat.stockWidthMm - trimR) * scale}
                      y={y}
                      width={trimR * scale}
                      height={barHeight}
                      fill="#64748b"
                      opacity="0.65"
                      onMouseEnter={() =>
                        setHoverInfo(`Sağ Kenar Trim: ${pat.stockWidthMm - trimR} – ${pat.stockWidthMm} mm`)
                      }
                    />
                  )}

                  {/* Child Roll Strips */}
                  {strips.map((s, sIdx) => {
                    const sx = startX + s.x_start_mm * scale;
                    const sw = s.width_mm * scale;
                    return (
                      <g
                        key={`${pat.id}-strip-${sIdx}`}
                        onMouseEnter={() =>
                          setHoverInfo(
                            `Şerit: ${s.label} (${s.width_mm} mm) | Aralık: [${s.x_start_mm} – ${s.x_end_mm} mm] | Rulo Boyu: ${pat.stockLengthM ?? '-'} m`
                          )
                        }
                      >
                        <rect
                          x={sx}
                          y={y + 2}
                          width={Math.max(1, sw)}
                          height={barHeight - 4}
                          fill={colorForOrder(s.order_item_id)}
                          stroke="#ffffff"
                          strokeWidth="1"
                          rx="2"
                        />
                        {sw > 36 && (
                          <text
                            x={sx + sw / 2}
                            y={y + barHeight / 2 + 4}
                            textAnchor="middle"
                            className="fill-white text-[11px] font-semibold pointer-events-none"
                          >
                            {s.width_mm} mm
                          </text>
                        )}
                      </g>
                    );
                  })}

                  {/* Physical Reusable Remnants */}
                  {remnants.map((rem, rIdx) => {
                    const rx = startX + rem.x_start_mm * scale;
                    const rw = rem.width_mm * scale;
                    return (
                      <g
                        key={`${pat.id}-rem-${rIdx}`}
                        onMouseEnter={() =>
                          setHoverInfo(
                            `Yeniden Kullanılabilir Artık: ${rem.width_mm} mm | Aralık: [${rem.x_start_mm} – ${rem.x_end_mm} mm]`
                          )
                        }
                      >
                        <rect
                          x={rx}
                          y={y + 2}
                          width={Math.max(1, rw)}
                          height={barHeight - 4}
                          fill="#10b981"
                          fillOpacity="0.85"
                          stroke="#065f46"
                          strokeWidth="1"
                          rx="2"
                        />
                        {rw > 42 && (
                          <text
                            x={rx + rw / 2}
                            y={y + barHeight / 2 + 4}
                            textAnchor="middle"
                            className="fill-white text-[10px] font-semibold pointer-events-none"
                          >
                            Artık {rem.width_mm}
                          </text>
                        )}
                      </g>
                    );
                  })}

                  {/* Knife Positions */}
                  {knives.map((kp, kIdx) => {
                    const kx = startX + kp * scale;
                    return (
                      <g key={`${pat.id}-knife-${kIdx}`}>
                        <line
                          x1={kx}
                          y1={y - 6}
                          x2={kx}
                          y2={y + barHeight + 8}
                          stroke="#dc2626"
                          strokeWidth="1.5"
                          strokeDasharray="4 2"
                        />
                        <text
                          x={kx}
                          y={y + barHeight + 20}
                          textAnchor="middle"
                          className="fill-red-700 text-[9px] font-mono"
                        >
                          {kp}
                        </text>
                      </g>
                    );
                  })}
                </g>
              );
            })}
          </g>
        </svg>
      </div>
    </div>
  );
};
