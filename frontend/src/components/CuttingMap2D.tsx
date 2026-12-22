import React, { useMemo, useState } from 'react';
import { RotateCcw, Scissors, ZoomIn, ZoomOut } from 'lucide-react';
import type { CuttingPatternDto, GuillotineCutStep, Layout2D, PlacedPiece2D, Remnant2D } from '../types/api';

export interface SubSheetRect {
  x: number;
  y: number;
  w: number;
  h: number;
}

/**
 * Replays sequential guillotine cut steps starting from root sheet S0 (0, 0, stockW, stockH)
 * to recover the exact physical bounds (x, y, w, h) of every parent_node_id sub-sheet.
 */
export function computeSubSheetBounds(
  stockW: number,
  stockH: number,
  cutSteps: GuillotineCutStep[]
): Map<number, SubSheetRect> {
  const nodes = new Map<string, SubSheetRect>([['S0', { x: 0, y: 0, w: stockW, h: stockH }]]);
  const parentBoundsByStep = new Map<number, SubSheetRect>();

  for (const step of cutSteps) {
    const parent = nodes.get(step.parent_node_id);
    if (!parent) continue;
    parentBoundsByStep.set(step.step_index, parent);

    if (step.axis === 'vertical') {
      const aW = step.child_a_width_mm || step.offset_mm;
      const aH = step.child_a_height_mm || parent.h;
      nodes.set(step.child_a_id, { x: parent.x, y: parent.y, w: aW, h: aH });
      if (step.child_b_id) {
        const bX = parent.x + step.offset_mm + step.kerf_mm;
        const bW = step.child_b_width_mm ?? Math.max(0, parent.w - step.offset_mm - step.kerf_mm);
        const bH = step.child_b_height_mm ?? parent.h;
        nodes.set(step.child_b_id, { x: bX, y: parent.y, w: bW, h: bH });
      }
    } else {
      const aW = step.child_a_width_mm || parent.w;
      const aH = step.child_a_height_mm || step.offset_mm;
      nodes.set(step.child_a_id, { x: parent.x, y: parent.y, w: aW, h: aH });
      if (step.child_b_id) {
        const bY = parent.y + step.offset_mm + step.kerf_mm;
        const bW = step.child_b_width_mm ?? parent.w;
        const bH = step.child_b_height_mm ?? Math.max(0, parent.h - step.offset_mm - step.kerf_mm);
        nodes.set(step.child_b_id, { x: parent.x, y: bY, w: bW, h: bH });
      }
    }
  }

  return parentBoundsByStep;
}

const PIECE_COLORS = [
  '#3b82f6',
  '#8b5cf6',
  '#06b6d4',
  '#f59e0b',
  '#ec4899',
  '#6366f1',
  '#0ea5e9',
  '#f97316',
];

function colorForPiece(orderItemId: string): string {
  let hash = 0;
  for (let i = 0; i < orderItemId.length; i++) {
    hash = (hash * 31 + orderItemId.charCodeAt(i)) | 0;
  }
  return PIECE_COLORS[Math.abs(hash) % PIECE_COLORS.length];
}

export const CuttingMap2D: React.FC<{ patterns: CuttingPatternDto[] }> = ({ patterns }) => {
  const [selectedIdx, setSelectedIdx] = useState(0);
  const [selectedStep, setSelectedStep] = useState<number | null>(null);
  const [zoom, setZoom] = useState(1);
  const [pan, setPan] = useState({ x: 0, y: 0 });
  const [dragging, setDragging] = useState(false);
  const [dragStart, setDragStart] = useState({ x: 0, y: 0 });
  const [hoverInfo, setHoverInfo] = useState<string | null>(null);

  if (patterns.length === 0) {
    return (
      <div className="p-6 text-center text-sm text-slate-500 border border-dashed border-slate-300 rounded-xl">
        Görüntülenecek 2D levha kesim deseni bulunmuyor.
      </div>
    );
  }

  const pat = patterns[Math.min(selectedIdx, patterns.length - 1)];
  const layout = pat.layout as Layout2D;
  const pieces: PlacedPiece2D[] = Array.isArray(layout?.pieces) ? layout.pieces : [];
  const remnants: Remnant2D[] = (pat.remnants as Remnant2D[]) ?? [];
  const cutSteps = pat.cutSteps ?? [];

  const stockW = pat.stockWidthMm;
  const stockH = pat.stockHeightMm ?? 1000;

  const canvasW = 780;
  const canvasH = 480;
  const pad = 28;
  const scale = Math.min((canvasW - pad * 2) / stockW, (canvasH - pad * 2) / stockH);
  const drawW = stockW * scale;
  const drawH = stockH * scale;
  const originX = (canvasW - drawW) / 2;
  const originY = (canvasH - drawH) / 2;

  // Convert bottom-left sheet coordinates (x_mm, y_mm) to SVG top-left coordinates
  const toSvgX = (xMm: number) => originX + xMm * scale;
  const toSvgY = (yMm: number, hMm = 0) => originY + (stockH - yMm - hMm) * scale;

  const stepParentBounds = useMemo(
    () => computeSubSheetBounds(stockW, stockH, cutSteps),
    [stockW, stockH, cutSteps]
  );

  const activeCut = selectedStep !== null ? cutSteps.find((s) => s.step_index === selectedStep) : null;
  const activeParentRect = activeCut ? stepParentBounds.get(activeCut.step_index) ?? null : null;

  return (
    <div className="space-y-4">
      {/* Sheet selector + Zoom controls */}
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="flex flex-wrap items-center gap-1.5">
          {patterns.map((p, idx) => (
            <button
              key={p.id}
              type="button"
              onClick={() => {
                setSelectedIdx(idx);
                setSelectedStep(null);
              }}
              className={`px-3 py-1.5 rounded-lg text-xs font-semibold border transition-colors ${
                idx === selectedIdx
                  ? 'bg-indigo-600 text-white border-indigo-600'
                  : 'bg-white text-slate-700 border-slate-200 hover:bg-slate-50'
              }`}
            >
              Levha #{p.patternIndex} ({p.stockCode}) • Fire %{p.wastePercent.toFixed(2)}
            </button>
          ))}
        </div>

        <div className="flex items-center gap-1.5">
          <button
            type="button"
            onClick={() => setZoom((z) => Math.min(3.5, +(z + 0.25).toFixed(2)))}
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

      {/* Legend & Hover Tooltip */}
      <div className="flex flex-wrap items-center justify-between gap-2 text-xs text-slate-600">
        <div className="flex flex-wrap items-center gap-3">
          <span className="inline-flex items-center gap-1.5">
            <span className="w-3 h-3 rounded bg-blue-500 inline-block" /> Parça ({pieces.length})
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="w-3 h-3 rounded bg-emerald-500 inline-block" /> Kullanılabilir Artık ({remnants.length})
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="w-3 h-3 rounded bg-slate-300 border border-slate-400 inline-block" /> Taralı Fire
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span className="w-3 border-t-2 border-dashed border-red-600 inline-block" /> Seçili Giyotin Kesimi
          </span>
        </div>
        <div className="font-mono text-slate-500">
          {stockW} × {stockH} mm • Verimlilik %{pat.efficiencyPercent.toFixed(2)}
        </div>
      </div>

      {hoverInfo && (
        <div className="px-3 py-2 rounded-lg bg-slate-900 text-white text-xs font-medium">
          {hoverInfo}
        </div>
      )}

      <div className="grid grid-cols-1 xl:grid-cols-3 gap-4">
        {/* Interactive SVG Canvas */}
        <div
          className="xl:col-span-2 border border-slate-200 rounded-xl bg-white overflow-hidden cursor-grab active:cursor-grabbing select-none"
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
          <svg viewBox={`0 0 ${canvasW} ${canvasH}`} className="w-full h-auto">
            <defs>
              <pattern id="scrapHatch2D" width="8" height="8" patternUnits="userSpaceOnUse" patternTransform="rotate(45)">
                <rect width="8" height="8" fill="#f1f5f9" />
                <line x1="0" y1="0" x2="0" y2="8" stroke="#94a3b8" strokeWidth="1.5" />
              </pattern>
            </defs>

            <g transform={`translate(${pan.x}, ${pan.y}) scale(${zoom})`}>
              {/* Sheet outer frame with hatched scrap background */}
              <rect
                x={originX}
                y={originY}
                width={drawW}
                height={drawH}
                fill="url(#scrapHatch2D)"
                stroke="#1e293b"
                strokeWidth="2"
              />

              {/* Physical Reusable Remnants */}
              {remnants.map((rem, idx) => {
                const rx = toSvgX(rem.x_mm);
                const ry = toSvgY(rem.y_mm, rem.height_mm);
                const rw = rem.width_mm * scale;
                const rh = rem.height_mm * scale;
                return (
                  <g
                    key={`rem-${rem.node_id || idx}`}
                    onMouseEnter={() =>
                      setHoverInfo(
                        `Artık (${rem.node_id}): ${rem.width_mm} × ${rem.height_mm} mm | Konum: (${rem.x_mm}, ${rem.y_mm}) | Alan: ${(rem.area_mm2 / 1e6).toFixed(3)} m²`
                      )
                    }
                  >
                    <rect
                      x={rx}
                      y={ry}
                      width={Math.max(1, rw)}
                      height={Math.max(1, rh)}
                      fill="#10b981"
                      fillOpacity="0.28"
                      stroke="#059669"
                      strokeWidth="1.5"
                      strokeDasharray="4 2"
                    />
                    {rw > 48 && rh > 22 && (
                      <text
                        x={rx + rw / 2}
                        y={ry + rh / 2 + 4}
                        textAnchor="middle"
                        className="fill-emerald-900 text-[10px] font-semibold pointer-events-none"
                      >
                        Artık {rem.width_mm}×{rem.height_mm}
                      </text>
                    )}
                  </g>
                );
              })}

              {/* Placed Pieces */}
              {pieces.map((pc, idx) => {
                const px = toSvgX(pc.x_mm);
                const py = toSvgY(pc.y_mm, pc.height_mm);
                const pw = pc.width_mm * scale;
                const ph = pc.height_mm * scale;
                return (
                  <g
                    key={`piece-${pc.node_id || idx}`}
                    onMouseEnter={() =>
                      setHoverInfo(
                        `Parça: ${pc.label} (${pc.width_mm} × ${pc.height_mm} mm) | Konum: (${pc.x_mm}, ${pc.y_mm}) | ${
                          pc.rotated ? '90° Döndürüldü' : 'Orijinal Yön'
                        } | Düğüm: ${pc.node_id}`
                      )
                    }
                  >
                    <rect
                      x={px}
                      y={py}
                      width={Math.max(1, pw)}
                      height={Math.max(1, ph)}
                      fill={colorForPiece(pc.order_item_id)}
                      fillOpacity="0.9"
                      stroke="#ffffff"
                      strokeWidth="1.2"
                      rx="2"
                    />
                    {pw > 45 && ph > 24 && (
                      <text
                        x={px + pw / 2}
                        y={py + ph / 2 + 4}
                        textAnchor="middle"
                        className="fill-white text-[10px] font-semibold pointer-events-none"
                      >
                        {pc.width_mm}×{pc.height_mm}
                        {pc.rotated ? ' ↻' : ''}
                      </text>
                    )}
                  </g>
                );
              })}

              {/* Highlighted Guillotine Cut Line strictly bounded to parent_node_id sub-sheet */}
              {activeCut && activeParentRect && (
                activeCut.axis === 'vertical' ? (
                  <line
                    data-testid="active-guillotine-cut"
                    x1={toSvgX(activeCut.position_mm)}
                    y1={toSvgY(activeParentRect.y + activeParentRect.h)}
                    x2={toSvgX(activeCut.position_mm)}
                    y2={toSvgY(activeParentRect.y)}
                    stroke="#dc2626"
                    strokeWidth="2.5"
                    strokeDasharray="6 3"
                  />
                ) : (
                  <line
                    data-testid="active-guillotine-cut"
                    x1={toSvgX(activeParentRect.x)}
                    y1={toSvgY(activeCut.position_mm)}
                    x2={toSvgX(activeParentRect.x + activeParentRect.w)}
                    y2={toSvgY(activeCut.position_mm)}
                    stroke="#dc2626"
                    strokeWidth="2.5"
                    strokeDasharray="6 3"
                  />
                )
              )}
            </g>
          </svg>
        </div>

        {/* Sequential Guillotine Cut Steps Sidebar */}
        <div className="border border-slate-200 rounded-xl bg-white p-4 flex flex-col max-h-[480px]">
          <div className="flex items-center justify-between mb-3">
            <h4 className="text-sm font-semibold text-slate-900 flex items-center gap-1.5">
              <Scissors className="w-4 h-4 text-indigo-600" />
              Sıralı Giyotin Kesimleri ({cutSteps.length})
            </h4>
            {selectedStep !== null && (
              <button
                type="button"
                onClick={() => setSelectedStep(null)}
                className="text-xs text-indigo-600 hover:underline"
              >
                Temizle
              </button>
            )}
          </div>
          <div className="overflow-y-auto space-y-1.5 flex-1 pr-1">
            {cutSteps.length === 0 ? (
              <div className="text-xs text-slate-500">Kesim adımı yok (tam levha eşleşmesi).</div>
            ) : (
              cutSteps.map((step) => (
                <button
                  key={step.step_index}
                  type="button"
                  onClick={() => setSelectedStep(step.step_index === selectedStep ? null : step.step_index)}
                  className={`w-full text-left p-2 rounded-lg border text-xs transition-colors ${
                    selectedStep === step.step_index
                      ? 'bg-red-50 border-red-300 text-red-900'
                      : 'bg-slate-50 border-slate-200 text-slate-700 hover:bg-slate-100'
                  }`}
                >
                  <div className="font-semibold flex items-center justify-between">
                    <span>
                      #{step.step_index} {step.axis === 'vertical' ? 'Dikey' : 'Yatay'} @ {step.position_mm} mm
                    </span>
                    <span className="font-mono text-[10px] text-slate-500">Kerf {step.kerf_mm}mm</span>
                  </div>
                  <div className="text-[11px] text-slate-500 mt-0.5 font-mono">
                    {step.parent_node_id} → {step.child_a_id} ({step.child_a_width_mm}×{step.child_a_height_mm})
                    {step.child_b_id ? ` + ${step.child_b_id} (${step.child_b_width_mm}×${step.child_b_height_mm})` : ''}
                  </div>
                </button>
              ))
            )}
          </div>
        </div>
      </div>
    </div>
  );
};
