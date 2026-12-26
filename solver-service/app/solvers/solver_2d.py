from __future__ import annotations

import asyncio
from bisect import bisect_left
import sys
import threading
import time
from dataclasses import dataclass, field
from typing import Literal
import anyio

from rectpack import (
    GuillotineBafMaxas,
    GuillotineBafSas,
    GuillotineBlsfSas,
    GuillotineBssfLas,
    GuillotineBssfSas,
    PackingBin,
    PackingMode,
    SORT_AREA,
    SORT_LSIDE,
    SORT_PERI,
    newPacker,
)

from app.models.common import (
    BaselineComparison,
    OptimizationMode,
    SanityCheckResult,
    SolveStatus,
    UnfulfilledOrder,
)
from app.models.cutting_2d import (
    CuttingPattern2D,
    GuillotineCutStep,
    MachineConstraints2D,
    OrderItem2D,
    PlacedPiece2D,
    Remnant2D,
    Solve2DRequest,
    Solve2DResponse,
    StockSheet2D,
    StrategySummary,
)
from app.validators.sanity_check import validate_2d_solution

SCALE = 1000  # 0.001 mm (micrometer) integer precision
RECTPACK_MAX_ITEMS = 5000

# Serialize pure-Python CPU-bound 2D solves in-process so concurrent callers queue
# cleanly instead of thrashing the GIL and inflating each other's solve_time_ms.
# Capture the real monotonic clock at import time so unit tests monkeypatching
# `solver_2d.time.perf_counter` keep deterministic control over solve deadlines.
_SOLVE_2D_LOCK = threading.Lock()
_QUEUE_CLOCK = time.perf_counter


@dataclass
class _ValidatedCandidate:
    strategy_name: str
    patterns: list[CuttingPattern2D]
    remnants_generated: list[Remnant2D]
    fulfilled_by_item: dict[str, int]
    unfulfilled_orders: list[UnfulfilledOrder]
    sheets_used: int
    fulfilled_qty: int
    total_scrap_area: float
    total_remnant_area: float
    total_waste_pct: float
    total_eff_pct: float
    total_cost: float
    sanity_check: SanityCheckResult
    rank: tuple[int, float, float, int, float]


def _to_int(val_mm: float) -> int:
    return int(round(val_mm * SCALE))


def _from_int(val_scaled: int) -> float:
    return round(val_scaled / SCALE, 4)


def _objective_priority_text(mode: OptimizationMode) -> str:
    if mode == OptimizationMode.MIN_WASTE:
        return (
            "1) Maximize demand fulfillment, "
            "2) Minimize scrap waste percentage (excluding reusable remnants), "
            "3) Tie-break by lowest total cost, fewest sheets used, and lowest scrap area."
        )
    if mode == OptimizationMode.MIN_SETUPS:
        return (
            "1) Maximize demand fulfillment, "
            "2) Minimize total sheets used, "
            "3) Tie-break by lowest total cost and lowest scrap waste percentage."
        )
    return (
        "1) Maximize demand fulfillment, "
        "2) Minimize total material cost & sheets used, "
        "3) Tie-break by lowest scrap waste percentage."
    )


@dataclass(frozen=True)
class _ItemSpec:
    order_item_id: str
    label: str
    w: int  # scaled mm
    h: int  # scaled mm
    quantity: int
    allow_rotation: bool
    priority: int


@dataclass
class _FreeRect:
    node_id: str
    x: int
    y: int
    w: int
    h: int


class _NodeIdGen:
    def __init__(self) -> None:
        self._counter = 0

    def next_id(self) -> str:
        self._counter += 1
        return f"N{self._counter}"


def _apply_perimeter_trim_cuts(
    stock_w: int,
    stock_h: int,
    trim: int,
    kerf: int,
    id_gen: _NodeIdGen,
    steps: list[GuillotineCutStep],
) -> _FreeRect | None:
    cur = _FreeRect("S0", 0, 0, stock_w, stock_h)
    if trim <= 0:
        return cur

    left_cut = (trim - kerf) if trim > kerf else trim
    eff_trim = left_cut + kerf
    usable_w = stock_w - 2 * eff_trim
    usable_h = stock_h - 2 * eff_trim
    if usable_w <= 0 or usable_h <= 0:
        return None

    # 1. Left trim cut (vertical)
    a_id, b_id = id_gen.next_id(), id_gen.next_id()
    rem_w = cur.w - left_cut - kerf
    steps.append(
        GuillotineCutStep(
            step_index=len(steps) + 1,
            parent_node_id=cur.node_id,
            axis="vertical",
            offset_mm=_from_int(left_cut),
            position_mm=_from_int(cur.x + left_cut),
            kerf_mm=_from_int(kerf),
            child_a_id=a_id,
            child_b_id=b_id,
            child_a_width_mm=_from_int(left_cut),
            child_a_height_mm=_from_int(cur.h),
            child_b_width_mm=_from_int(rem_w),
            child_b_height_mm=_from_int(cur.h),
        )
    )
    cur = _FreeRect(b_id, cur.x + left_cut + kerf, cur.y, rem_w, cur.h)

    # 2. Right trim cut (vertical)
    a_id, b_id = id_gen.next_id(), id_gen.next_id()
    right_rem = cur.w - usable_w - kerf
    steps.append(
        GuillotineCutStep(
            step_index=len(steps) + 1,
            parent_node_id=cur.node_id,
            axis="vertical",
            offset_mm=_from_int(usable_w),
            position_mm=_from_int(cur.x + usable_w),
            kerf_mm=_from_int(kerf),
            child_a_id=a_id,
            child_b_id=b_id if right_rem > 0 else None,
            child_a_width_mm=_from_int(usable_w),
            child_a_height_mm=_from_int(cur.h),
            child_b_width_mm=_from_int(right_rem) if right_rem > 0 else None,
            child_b_height_mm=_from_int(cur.h) if right_rem > 0 else None,
        )
    )
    cur = _FreeRect(a_id, cur.x, cur.y, usable_w, cur.h)

    # 3. Bottom trim cut (horizontal)
    a_id, b_id = id_gen.next_id(), id_gen.next_id()
    rem_h = cur.h - left_cut - kerf
    steps.append(
        GuillotineCutStep(
            step_index=len(steps) + 1,
            parent_node_id=cur.node_id,
            axis="horizontal",
            offset_mm=_from_int(left_cut),
            position_mm=_from_int(cur.y + left_cut),
            kerf_mm=_from_int(kerf),
            child_a_id=a_id,
            child_b_id=b_id,
            child_a_width_mm=_from_int(cur.w),
            child_a_height_mm=_from_int(left_cut),
            child_b_width_mm=_from_int(cur.w),
            child_b_height_mm=_from_int(rem_h),
        )
    )
    cur = _FreeRect(b_id, cur.x, cur.y + left_cut + kerf, cur.w, rem_h)

    # 4. Top trim cut (horizontal)
    a_id, b_id = id_gen.next_id(), id_gen.next_id()
    top_rem = cur.h - usable_h - kerf
    steps.append(
        GuillotineCutStep(
            step_index=len(steps) + 1,
            parent_node_id=cur.node_id,
            axis="horizontal",
            offset_mm=_from_int(usable_h),
            position_mm=_from_int(cur.y + usable_h),
            kerf_mm=_from_int(kerf),
            child_a_id=a_id,
            child_b_id=b_id if top_rem > 0 else None,
            child_a_width_mm=_from_int(cur.w),
            child_a_height_mm=_from_int(usable_h),
            child_b_width_mm=_from_int(cur.w) if top_rem > 0 else None,
            child_b_height_mm=_from_int(top_rem) if top_rem > 0 else None,
        )
    )
    return _FreeRect(a_id, cur.x, cur.y, cur.w, usable_h)


@dataclass
class _CustomBin:
    stock: StockSheet2D
    trim: int
    kerf: int
    id_gen: _NodeIdGen = field(default_factory=_NodeIdGen)
    cut_steps: list[GuillotineCutStep] = field(default_factory=list)
    free_rects: list[_FreeRect] = field(default_factory=list)
    pieces: list[PlacedPiece2D] = field(default_factory=list)

    def __post_init__(self) -> None:
        usable = _apply_perimeter_trim_cuts(
            _to_int(self.stock.width_mm),
            _to_int(self.stock.height_mm),
            self.trim,
            self.kerf,
            self.id_gen,
            self.cut_steps,
        )
        self.free_rects = [usable] if usable is not None else []

    def try_place(
        self,
        spec: _ItemSpec,
        fit_rule: Literal["bssf", "baf"],
        split_rule: Literal["sas", "las", "maxas"],
    ) -> bool:
        best_s0 = -1
        best_s1 = -1
        best_idx = -1
        best_pw = 0
        best_ph = 0
        best_rot = False

        sw = spec.w
        sh = spec.h
        can_rot = spec.allow_rotation and sw != sh
        is_bssf = fit_rule == "bssf"
        piece_area = sw * sh

        for r_idx, rect in enumerate(self.free_rects):
            rw = rect.w
            rh = rect.h
            if sw <= rw and sh <= rh:
                rem_w = rw - sw
                rem_h = rh - sh
                if is_bssf:
                    if rem_w <= rem_h:
                        s0, s1 = rem_w, rem_h
                    else:
                        s0, s1 = rem_h, rem_w
                else:  # baf
                    s0 = rw * rh - piece_area
                    s1 = rem_w if rem_w <= rem_h else rem_h

                if best_idx == -1 or s0 < best_s0 or (s0 == best_s0 and s1 < best_s1):
                    best_s0 = s0
                    best_s1 = s1
                    best_idx = r_idx
                    best_pw = sw
                    best_ph = sh
                    best_rot = False
                    if s0 == 0 and s1 == 0:
                        break

            if can_rot and sh <= rw and sw <= rh:
                rem_w = rw - sh
                rem_h = rh - sw
                if is_bssf:
                    if rem_w <= rem_h:
                        s0, s1 = rem_w, rem_h
                    else:
                        s0, s1 = rem_h, rem_w
                else:  # baf
                    s0 = rw * rh - piece_area
                    s1 = rem_w if rem_w <= rem_h else rem_h

                if best_idx == -1 or s0 < best_s0 or (s0 == best_s0 and s1 < best_s1):
                    best_s0 = s0
                    best_s1 = s1
                    best_idx = r_idx
                    best_pw = sh
                    best_ph = sw
                    best_rot = True
                    if s0 == 0 and s1 == 0:
                        break

        if best_idx == -1:
            return False

        r_idx, pw, ph, rotated = best_idx, best_pw, best_ph, best_rot
        rect = self.free_rects.pop(r_idx)

        right_w = rect.w - pw - self.kerf
        top_h = rect.h - ph - self.kerf

        if split_rule == "sas":
            split_horizontal = rect.w <= rect.h
        elif split_rule == "las":
            split_horizontal = rect.w > rect.h
        else:  # maxas
            horiz_max = max(max(0, right_w) * ph, rect.w * max(0, top_h))
            vert_max = max(max(0, right_w) * rect.h, pw * max(0, top_h))
            split_horizontal = horiz_max >= vert_max

        cur_node_id = rect.node_id
        cur_w = rect.w
        cur_h = rect.h

        if split_horizontal:
            if ph < cur_h:
                a_id = self.id_gen.next_id()
                b_id = self.id_gen.next_id() if top_h > 0 else None
                self.cut_steps.append(
                    GuillotineCutStep(
                        step_index=len(self.cut_steps) + 1,
                        parent_node_id=cur_node_id,
                        axis="horizontal",
                        offset_mm=_from_int(ph),
                        position_mm=_from_int(rect.y + ph),
                        kerf_mm=_from_int(self.kerf),
                        child_a_id=a_id,
                        child_b_id=b_id,
                        child_a_width_mm=_from_int(cur_w),
                        child_a_height_mm=_from_int(ph),
                        child_b_width_mm=_from_int(cur_w) if b_id else None,
                        child_b_height_mm=_from_int(top_h) if b_id else None,
                    )
                )
                if b_id is not None:
                    self.free_rects.append(_FreeRect(b_id, rect.x, rect.y + ph + self.kerf, cur_w, top_h))
                cur_node_id = a_id
                cur_h = ph

            if pw < cur_w:
                a_id = self.id_gen.next_id()
                b_id = self.id_gen.next_id() if right_w > 0 else None
                self.cut_steps.append(
                    GuillotineCutStep(
                        step_index=len(self.cut_steps) + 1,
                        parent_node_id=cur_node_id,
                        axis="vertical",
                        offset_mm=_from_int(pw),
                        position_mm=_from_int(rect.x + pw),
                        kerf_mm=_from_int(self.kerf),
                        child_a_id=a_id,
                        child_b_id=b_id,
                        child_a_width_mm=_from_int(pw),
                        child_a_height_mm=_from_int(cur_h),
                        child_b_width_mm=_from_int(right_w) if b_id else None,
                        child_b_height_mm=_from_int(cur_h) if b_id else None,
                    )
                )
                if b_id is not None:
                    self.free_rects.append(_FreeRect(b_id, rect.x + pw + self.kerf, rect.y, right_w, cur_h))
                cur_node_id = a_id
        else:
            if pw < cur_w:
                a_id = self.id_gen.next_id()
                b_id = self.id_gen.next_id() if right_w > 0 else None
                self.cut_steps.append(
                    GuillotineCutStep(
                        step_index=len(self.cut_steps) + 1,
                        parent_node_id=cur_node_id,
                        axis="vertical",
                        offset_mm=_from_int(pw),
                        position_mm=_from_int(rect.x + pw),
                        kerf_mm=_from_int(self.kerf),
                        child_a_id=a_id,
                        child_b_id=b_id,
                        child_a_width_mm=_from_int(pw),
                        child_a_height_mm=_from_int(cur_h),
                        child_b_width_mm=_from_int(right_w) if b_id else None,
                        child_b_height_mm=_from_int(cur_h) if b_id else None,
                    )
                )
                if b_id is not None:
                    self.free_rects.append(_FreeRect(b_id, rect.x + pw + self.kerf, rect.y, right_w, cur_h))
                cur_node_id = a_id
                cur_w = pw

            if ph < cur_h:
                a_id = self.id_gen.next_id()
                b_id = self.id_gen.next_id() if top_h > 0 else None
                self.cut_steps.append(
                    GuillotineCutStep(
                        step_index=len(self.cut_steps) + 1,
                        parent_node_id=cur_node_id,
                        axis="horizontal",
                        offset_mm=_from_int(ph),
                        position_mm=_from_int(rect.y + ph),
                        kerf_mm=_from_int(self.kerf),
                        child_a_id=a_id,
                        child_b_id=b_id,
                        child_a_width_mm=_from_int(cur_w),
                        child_a_height_mm=_from_int(ph),
                        child_b_width_mm=_from_int(cur_w) if b_id else None,
                        child_b_height_mm=_from_int(top_h) if b_id else None,
                    )
                )
                if b_id is not None:
                    self.free_rects.append(_FreeRect(b_id, rect.x, rect.y + ph + self.kerf, cur_w, top_h))
                cur_node_id = a_id

        self.pieces.append(
            PlacedPiece2D(
                order_item_id=spec.order_item_id,
                label=spec.label,
                node_id=cur_node_id,
                x_mm=_from_int(rect.x),
                y_mm=_from_int(rect.y),
                width_mm=_from_int(pw),
                height_mm=_from_int(ph),
                rotated=rotated,
            )
        )
        return True


@dataclass
class _RawPlaced:
    order_item_id: str
    label: str
    x: int
    y: int
    w: int
    h: int
    rotated: bool


def _reconstruct_guillotine_cuts(
    region: _FreeRect,
    pieces: list[_RawPlaced],
    kerf: int,
    id_gen: _NodeIdGen,
    steps: list[GuillotineCutStep],
    placed_out: list[PlacedPiece2D],
    offcuts_out: list[_FreeRect],
    deadline: float | None = None,
    _call_counter: list[int] | None = None,
) -> bool:
    if _call_counter is None:
        _call_counter = [0]
    _call_counter[0] += 1
    if deadline is not None and _call_counter[0] % 16 == 1 and time.perf_counter() >= deadline:
        return False

    if not pieces:
        offcuts_out.append(region)
        return True

    if len(pieces) == 1:
        p = pieces[0]
        cur = region
        if p.x > cur.x:
            offset = p.x - cur.x - kerf
            if offset <= 0:
                return False
            a_id, b_id = id_gen.next_id(), id_gen.next_id()
            rem_w = cur.w - offset - kerf
            steps.append(
                GuillotineCutStep(
                    step_index=len(steps) + 1,
                    parent_node_id=cur.node_id,
                    axis="vertical",
                    offset_mm=_from_int(offset),
                    position_mm=_from_int(cur.x + offset),
                    kerf_mm=_from_int(kerf),
                    child_a_id=a_id,
                    child_b_id=b_id,
                    child_a_width_mm=_from_int(offset),
                    child_a_height_mm=_from_int(cur.h),
                    child_b_width_mm=_from_int(rem_w),
                    child_b_height_mm=_from_int(cur.h),
                )
            )
            offcuts_out.append(_FreeRect(a_id, cur.x, cur.y, offset, cur.h))
            cur = _FreeRect(b_id, cur.x + offset + kerf, cur.y, rem_w, cur.h)

        if p.y > cur.y:
            offset = p.y - cur.y - kerf
            if offset <= 0:
                return False
            a_id, b_id = id_gen.next_id(), id_gen.next_id()
            rem_h = cur.h - offset - kerf
            steps.append(
                GuillotineCutStep(
                    step_index=len(steps) + 1,
                    parent_node_id=cur.node_id,
                    axis="horizontal",
                    offset_mm=_from_int(offset),
                    position_mm=_from_int(cur.y + offset),
                    kerf_mm=_from_int(kerf),
                    child_a_id=a_id,
                    child_b_id=b_id,
                    child_a_width_mm=_from_int(cur.w),
                    child_a_height_mm=_from_int(offset),
                    child_b_width_mm=_from_int(cur.w),
                    child_b_height_mm=_from_int(rem_h),
                )
            )
            offcuts_out.append(_FreeRect(a_id, cur.x, cur.y, cur.w, offset))
            cur = _FreeRect(b_id, cur.x, cur.y + offset + kerf, cur.w, rem_h)

        if p.w < cur.w:
            a_id = id_gen.next_id()
            rem_w = cur.w - p.w - kerf
            b_id = id_gen.next_id() if rem_w > 0 else None
            steps.append(
                GuillotineCutStep(
                    step_index=len(steps) + 1,
                    parent_node_id=cur.node_id,
                    axis="vertical",
                    offset_mm=_from_int(p.w),
                    position_mm=_from_int(cur.x + p.w),
                    kerf_mm=_from_int(kerf),
                    child_a_id=a_id,
                    child_b_id=b_id,
                    child_a_width_mm=_from_int(p.w),
                    child_a_height_mm=_from_int(cur.h),
                    child_b_width_mm=_from_int(rem_w) if b_id else None,
                    child_b_height_mm=_from_int(cur.h) if b_id else None,
                )
            )
            if b_id is not None:
                offcuts_out.append(_FreeRect(b_id, cur.x + p.w + kerf, cur.y, rem_w, cur.h))
            cur = _FreeRect(a_id, cur.x, cur.y, p.w, cur.h)

        if p.h < cur.h:
            a_id = id_gen.next_id()
            rem_h = cur.h - p.h - kerf
            b_id = id_gen.next_id() if rem_h > 0 else None
            steps.append(
                GuillotineCutStep(
                    step_index=len(steps) + 1,
                    parent_node_id=cur.node_id,
                    axis="horizontal",
                    offset_mm=_from_int(p.h),
                    position_mm=_from_int(cur.y + p.h),
                    kerf_mm=_from_int(kerf),
                    child_a_id=a_id,
                    child_b_id=b_id,
                    child_a_width_mm=_from_int(cur.w),
                    child_a_height_mm=_from_int(p.h),
                    child_b_width_mm=_from_int(cur.w) if b_id else None,
                    child_b_height_mm=_from_int(rem_h) if b_id else None,
                )
            )
            if b_id is not None:
                offcuts_out.append(_FreeRect(b_id, cur.x, cur.y + p.h + kerf, cur.w, rem_h))
            cur = _FreeRect(a_id, cur.x, cur.y, cur.w, p.h)

        if cur.x != p.x or cur.y != p.y or cur.w != p.w or cur.h != p.h:
            return False

        placed_out.append(
            PlacedPiece2D(
                order_item_id=p.order_item_id,
                label=p.label,
                node_id=cur.node_id,
                x_mm=_from_int(p.x),
                y_mm=_from_int(p.y),
                width_mm=_from_int(p.w),
                height_mm=_from_int(p.h),
                rotated=p.rotated,
            )
        )
        return True

    x_candidates = sorted({p.x + p.w for p in pieces if region.x < p.x + p.w < region.x + region.w})
    for x_cut in x_candidates:
        if deadline is not None and time.perf_counter() >= deadline:
            return False
        left_p: list[_RawPlaced] = []
        right_p: list[_RawPlaced] = []
        valid = True
        for p in pieces:
            if p.x + p.w <= x_cut:
                left_p.append(p)
            elif p.x >= x_cut + kerf:
                right_p.append(p)
            else:
                valid = False
                break
        if valid and left_p and right_p:
            offset = x_cut - region.x
            rem_w = region.w - offset - kerf
            if rem_w <= 0:
                continue
            a_id, b_id = id_gen.next_id(), id_gen.next_id()
            snap_steps = len(steps)
            snap_placed = len(placed_out)
            snap_offcuts = len(offcuts_out)
            steps.append(
                GuillotineCutStep(
                    step_index=len(steps) + 1,
                    parent_node_id=region.node_id,
                    axis="vertical",
                    offset_mm=_from_int(offset),
                    position_mm=_from_int(x_cut),
                    kerf_mm=_from_int(kerf),
                    child_a_id=a_id,
                    child_b_id=b_id,
                    child_a_width_mm=_from_int(offset),
                    child_a_height_mm=_from_int(region.h),
                    child_b_width_mm=_from_int(rem_w),
                    child_b_height_mm=_from_int(region.h),
                )
            )
            ok_a = _reconstruct_guillotine_cuts(
                _FreeRect(a_id, region.x, region.y, offset, region.h),
                left_p,
                kerf,
                id_gen,
                steps,
                placed_out,
                offcuts_out,
                deadline,
                _call_counter,
            )
            ok_b = ok_a and _reconstruct_guillotine_cuts(
                _FreeRect(b_id, x_cut + kerf, region.y, rem_w, region.h),
                right_p,
                kerf,
                id_gen,
                steps,
                placed_out,
                offcuts_out,
                deadline,
                _call_counter,
            )
            if ok_b:
                return True
            del steps[snap_steps:]
            del placed_out[snap_placed:]
            del offcuts_out[snap_offcuts:]

    y_candidates = sorted({p.y + p.h for p in pieces if region.y < p.y + p.h < region.y + region.h})
    for y_cut in y_candidates:
        if deadline is not None and time.perf_counter() >= deadline:
            return False
        bot_p: list[_RawPlaced] = []
        top_p: list[_RawPlaced] = []
        valid = True
        for p in pieces:
            if p.y + p.h <= y_cut:
                bot_p.append(p)
            elif p.y >= y_cut + kerf:
                top_p.append(p)
            else:
                valid = False
                break
        if valid and bot_p and top_p:
            offset = y_cut - region.y
            rem_h = region.h - offset - kerf
            if rem_h <= 0:
                continue
            a_id, b_id = id_gen.next_id(), id_gen.next_id()
            snap_steps = len(steps)
            snap_placed = len(placed_out)
            snap_offcuts = len(offcuts_out)
            steps.append(
                GuillotineCutStep(
                    step_index=len(steps) + 1,
                    parent_node_id=region.node_id,
                    axis="horizontal",
                    offset_mm=_from_int(offset),
                    position_mm=_from_int(y_cut),
                    kerf_mm=_from_int(kerf),
                    child_a_id=a_id,
                    child_b_id=b_id,
                    child_a_width_mm=_from_int(region.w),
                    child_a_height_mm=_from_int(offset),
                    child_b_width_mm=_from_int(region.w),
                    child_b_height_mm=_from_int(rem_h),
                )
            )
            ok_a = _reconstruct_guillotine_cuts(
                _FreeRect(a_id, region.x, region.y, region.w, offset),
                bot_p,
                kerf,
                id_gen,
                steps,
                placed_out,
                offcuts_out,
                deadline,
                _call_counter,
            )
            ok_b = ok_a and _reconstruct_guillotine_cuts(
                _FreeRect(b_id, region.x, y_cut + kerf, region.w, rem_h),
                top_p,
                kerf,
                id_gen,
                steps,
                placed_out,
                offcuts_out,
                deadline,
                _call_counter,
            )
            if ok_b:
                return True
            del steps[snap_steps:]
            del placed_out[snap_placed:]
            del offcuts_out[snap_offcuts:]

    return False


def _build_pattern_2d(
    pattern_index: int,
    stock: StockSheet2D,
    pieces: list[PlacedPiece2D],
    cut_steps: list[GuillotineCutStep],
    leaf_offcuts: list[_FreeRect],
    constraints: MachineConstraints2D,
) -> CuttingPattern2D:
    remnants: list[Remnant2D] = []
    min_rw = constraints.min_remnant_width_mm
    min_rh = constraints.min_remnant_height_mm

    for off in leaf_offcuts:
        rw = _from_int(off.w)
        rh = _from_int(off.h)
        if min_rw > 0 and min_rh > 0 and rw >= min_rw - 1e-3 and rh >= min_rh - 1e-3:
            remnants.append(
                Remnant2D(
                    node_id=off.node_id,
                    x_mm=_from_int(off.x),
                    y_mm=_from_int(off.y),
                    width_mm=rw,
                    height_mm=rh,
                    area_mm2=round(rw * rh, 4),
                    source_stock_id=stock.id,
                )
            )

    sheet_area = stock.width_mm * stock.height_mm
    used_area = round(sum(p.width_mm * p.height_mm for p in pieces), 4)
    remnant_area = round(sum(r.area_mm2 for r in remnants), 4)
    scrap_area = round(max(0.0, sheet_area - used_area - remnant_area), 4)
    waste_pct = round((scrap_area / sheet_area) * 100.0, 2) if sheet_area > 0 else 0.0
    eff_pct = round(((used_area + remnant_area) / sheet_area) * 100.0, 2) if sheet_area > 0 else 0.0

    for i, step in enumerate(cut_steps, start=1):
        step.step_index = i

    return CuttingPattern2D(
        pattern_index=pattern_index,
        stock_id=stock.id,
        stock_width_mm=round(stock.width_mm, 4),
        stock_height_mm=round(stock.height_mm, 4),
        is_remnant_stock=stock.is_remnant,
        pieces=pieces,
        cut_steps=cut_steps,
        remnants=remnants,
        used_area_mm2=used_area,
        reusable_remnant_area_mm2=remnant_area,
        scrap_waste_area_mm2=scrap_area,
        waste_percent=waste_pct,
        efficiency_percent=eff_pct,
    )


def _compute_fulfilled_and_unfulfilled(
    request: Solve2DRequest, patterns: list[CuttingPattern2D]
) -> tuple[dict[str, int], list[UnfulfilledOrder]]:
    counts: dict[str, int] = {o.id: 0 for o in request.orders}
    for pat in patterns:
        for p in pat.pieces:
            counts[p.order_item_id] = counts.get(p.order_item_id, 0) + 1
    unfulfilled: list[UnfulfilledOrder] = []
    for o in request.orders:
        got = counts.get(o.id, 0)
        if got < o.quantity:
            unfulfilled.append(
                UnfulfilledOrder(
                    order_item_id=o.id,
                    requested_quantity=o.quantity,
                    fulfilled_quantity=got,
                    unfulfilled_quantity=o.quantity - got,
                )
            )
    return counts, unfulfilled


def _run_custom_guillotine(
    item_specs: list[_ItemSpec],
    stocks_ordered: list[StockSheet2D],
    constraints: MachineConstraints2D,
    fit_rule: Literal["bssf", "baf"],
    split_rule: Literal["sas", "las", "maxas"],
    deadline: float,
) -> list[CuttingPattern2D] | None:
    trim = _to_int(constraints.edge_trim_mm)
    kerf = _to_int(constraints.kerf_mm)
    eff_trim = trim if trim == 0 else ((trim - kerf) + kerf if trim > kerf else trim + kerf)

    # Keep stock pool grouped with precomputed usable dims (never expand huge stock quantities)
    stock_groups: list[list[object]] = []
    for s in stocks_ordered:
        if time.perf_counter() >= deadline:
            return None
        uw = _to_int(s.width_mm) - 2 * eff_trim
        uh = _to_int(s.height_mm) - 2 * eff_trim
        if uw > 0 and uh > 0:
            stock_groups.append([s, s.quantity, uw, uh])

    open_bins: list[_CustomBin] = []
    placement_ticks = 0

    for spec in item_specs:
        sw, sh, can_rot = spec.w, spec.h, spec.allow_rotation
        for _ in range(spec.quantity):
            placement_ticks += 1
            if placement_ticks & 63 == 0:
                # Cooperatively yield GIL so the asyncio event loop can accept/flush concurrent HTTP requests
                time.sleep(0)
            if time.perf_counter() >= deadline:
                return None

            placed = False
            for b_idx, b in enumerate(open_bins):
                if b_idx % 16 == 15 and time.perf_counter() >= deadline:
                    return None
                if b.try_place(spec, fit_rule, split_rule):
                    placed = True
                    break

            if not placed:
                for g_idx, grp in enumerate(stock_groups):
                    if g_idx % 16 == 15 and time.perf_counter() >= deadline:
                        return None
                    rem_qty = int(grp[1])
                    if rem_qty <= 0:
                        continue
                    uw = int(grp[2])
                    uh = int(grp[3])
                    if not ((sw <= uw and sh <= uh) or (can_rot and sh <= uw and sw <= uh)):
                        continue
                    cand_stock: StockSheet2D = grp[0]  # type: ignore[assignment]
                    new_bin = _CustomBin(stock=cand_stock, trim=trim, kerf=kerf)
                    if new_bin.try_place(spec, fit_rule, split_rule):
                        open_bins.append(new_bin)
                        grp[1] = rem_qty - 1
                        placed = True
                        break

    if not open_bins:
        return []

    patterns: list[CuttingPattern2D] = []
    for idx, b in enumerate(open_bins, start=1):
        if time.perf_counter() >= deadline:
            return None
        patterns.append(_build_pattern_2d(idx, b.stock, b.pieces, b.cut_steps, b.free_rects, constraints))
    return patterns


def _run_rectpack_strategy(
    item_specs: list[_ItemSpec],
    total_items: int,
    stocks_ordered: list[StockSheet2D],
    constraints: MachineConstraints2D,
    pack_algo: type,
    sort_algo: object,
    allow_global_rotation: bool,
    deadline: float,
) -> list[CuttingPattern2D] | None:
    if total_items > RECTPACK_MAX_ITEMS or time.perf_counter() >= deadline:
        return None

    trim = _to_int(constraints.edge_trim_mm)
    kerf = _to_int(constraints.kerf_mm)
    eff_trim = trim if trim == 0 else ((trim - kerf) + kerf if trim > kerf else trim + kerf)

    # Use PackingMode.Online + PackingBin.BFF with explicit pre-sorting so packing is
    # bit-for-bit equivalent to Offline BFF while cooperatively checking `deadline`
    # every few rectangles — no uninterruptible pack() work lingers after timeout.
    packer = newPacker(
        mode=PackingMode.Online,
        bin_algo=PackingBin.BFF,
        pack_algo=pack_algo,
        sort_algo=None,
        rotation=allow_global_rotation,
    )

    spec_by_rid: list[_ItemSpec] = []
    rects: list[tuple[int, int, int]] = []
    for spec in item_specs:
        rw = spec.w + kerf
        rh = spec.h + kerf
        for _ in range(spec.quantity):
            if len(spec_by_rid) % 32 == 0 and time.perf_counter() >= deadline:
                return None
            rid = len(spec_by_rid)
            spec_by_rid.append(spec)
            rects.append((rw, rh, rid))

    stock_by_bid: dict[str, StockSheet2D] = {}
    for s_idx, s in enumerate(stocks_ordered):
        if s_idx % 32 == 0 and time.perf_counter() >= deadline:
            return None
        uw = _to_int(s.width_mm) - 2 * eff_trim
        uh = _to_int(s.height_mm) - 2 * eff_trim
        if uw <= 0 or uh <= 0:
            continue
        stock_by_bid[s.id] = s
        packer.add_bin(uw + kerf, uh + kerf, count=min(s.quantity, total_items), bid=s.id)

    if not stock_by_bid or not rects or time.perf_counter() >= deadline:
        return None

    sorted_rects = sort_algo(rects)  # type: ignore[operator]
    if time.perf_counter() >= deadline:
        return None

    for idx, (rw, rh, rid) in enumerate(sorted_rects):
        if idx % 4 == 0 and time.perf_counter() >= deadline:
            return None
        packer.add_rect(rw, rh, rid=rid)

    if time.perf_counter() >= deadline:
        return None

    if not packer.rect_list():
        return []

    patterns: list[CuttingPattern2D] = []
    for bin_idx, abin in enumerate(packer, start=1):
        if time.perf_counter() >= deadline:
            return None
        stock = stock_by_bid[abin.bid]
        id_gen = _NodeIdGen()
        steps: list[GuillotineCutStep] = []
        usable_region = _apply_perimeter_trim_cuts(
            _to_int(stock.width_mm), _to_int(stock.height_mm), trim, kerf, id_gen, steps
        )
        if usable_region is None:
            return None

        raw_pieces: list[_RawPlaced] = []
        for rect in abin:
            spec = spec_by_rid[rect.rid]
            actual_w = rect.width - kerf
            actual_h = rect.height - kerf
            rotated = actual_w == spec.h and actual_h == spec.w and spec.w != spec.h
            raw_pieces.append(
                _RawPlaced(
                    order_item_id=spec.order_item_id,
                    label=spec.label,
                    x=usable_region.x + rect.x,
                    y=usable_region.y + rect.y,
                    w=actual_w,
                    h=actual_h,
                    rotated=rotated,
                )
            )

        placed_out: list[PlacedPiece2D] = []
        offcuts_out: list[_FreeRect] = []
        ok = _reconstruct_guillotine_cuts(
            usable_region, raw_pieces, kerf, id_gen, steps, placed_out, offcuts_out, deadline
        )
        if not ok:
            return None

        patterns.append(_build_pattern_2d(bin_idx, stock, placed_out, steps, offcuts_out, constraints))

    return patterns


_DEFAULT_RECTPACK_STRATEGY = _run_rectpack_strategy


def _run_rectpack_with_budget(
    item_specs: list[_ItemSpec],
    total_items: int,
    stocks_ordered: list[StockSheet2D],
    constraints: MachineConstraints2D,
    pack_algo: type,
    sort_algo: object,
    allow_global_rotation: bool,
    deadline: float,
) -> tuple[list[CuttingPattern2D] | None, bool]:
    """
    Runs the rectpack strategy within `deadline`.
    - For the default cooperatively-interruptible `_run_rectpack_strategy`, executes
      inline on the current thread so it stops immediately at `deadline` with ZERO
      lingering background threads or post-timeout GIL contention.
    - If `_run_rectpack_strategy` has been monkeypatched/replaced with a potentially
      blocking implementation, isolates it on a daemon thread bounded by `remaining`
      so the response still returns promptly at `deadline`.
    """
    remaining = deadline - time.perf_counter()
    if remaining <= 0 or total_items > RECTPACK_MAX_ITEMS:
        return None, remaining <= 0

    if _run_rectpack_strategy is _DEFAULT_RECTPACK_STRATEGY:
        patterns = _run_rectpack_strategy(
            item_specs,
            total_items,
            stocks_ordered,
            constraints,
            pack_algo,
            sort_algo,
            allow_global_rotation,
            deadline,
        )
        return patterns, time.perf_counter() >= deadline

    done = threading.Event()
    result_box: dict[str, list[CuttingPattern2D] | None] = {"patterns": None}

    def _worker() -> None:
        try:
            result_box["patterns"] = _run_rectpack_strategy(
                item_specs,
                total_items,
                stocks_ordered,
                constraints,
                pack_algo,
                sort_algo,
                allow_global_rotation,
                deadline,
            )
        finally:
            done.set()

    worker = threading.Thread(target=_worker, daemon=True)
    worker.start()

    finished = done.wait(timeout=max(0.0, remaining))
    if not finished:
        return None, True
    return result_box["patterns"], time.perf_counter() >= deadline


def _compute_metrics(
    patterns: list[CuttingPattern2D], stock_map: dict[str, StockSheet2D]
) -> tuple[int, int, float, float, float, float, float]:
    sheets_used = len(patterns)
    fulfilled_qty = sum(len(p.pieces) for p in patterns)
    total_sheet_area = sum(p.stock_width_mm * p.stock_height_mm for p in patterns)
    total_scrap_area = round(sum(p.scrap_waste_area_mm2 for p in patterns), 4)
    total_remnant_area = round(sum(p.reusable_remnant_area_mm2 for p in patterns), 4)
    total_useful_area = sum(p.used_area_mm2 + p.reusable_remnant_area_mm2 for p in patterns)
    total_cost = round(sum(stock_map[p.stock_id].unit_cost for p in patterns), 2)

    waste_pct = round((total_scrap_area / total_sheet_area) * 100.0, 2) if total_sheet_area > 0 else 0.0
    eff_pct = round((total_useful_area / total_sheet_area) * 100.0, 2) if total_sheet_area > 0 else 0.0
    return sheets_used, fulfilled_qty, total_scrap_area, total_remnant_area, waste_pct, eff_pct, total_cost


def _solve_baseline_naive_2d(
    request: Solve2DRequest, deadline: float
) -> tuple[bool, int, dict[str, int], float, float]:
    """
    Naive sequential shelf guillotine cutting under exact same stock, kerf, trim,
    and physical remnant threshold rules (counts both right-of-shelf and top-of-sheet physical offcuts).
    Respects `deadline` without expanding huge quantities into giant lists.
    """
    c = request.constraints
    trim = _to_int(c.edge_trim_mm)
    kerf = _to_int(c.kerf_mm)
    eff_trim = trim if trim == 0 else ((trim - kerf) + kerf if trim > kerf else trim + kerf)
    min_rw = _to_int(c.min_remnant_width_mm)
    min_rh = _to_int(c.min_remnant_height_mm)

    stock_groups: list[list[object]] = []
    for s in sorted(request.stocks, key=lambda st: (st.is_remnant, -(st.width_mm * st.height_mm))):
        uw = _to_int(s.width_mm) - 2 * eff_trim
        uh = _to_int(s.height_mm) - 2 * eff_trim
        if uw > 0 and uh > 0:
            stock_groups.append([s, s.quantity, uw, uh])

    order_groups: list[list[object]] = [[o, o.quantity] for o in request.orders]
    fulfilled_by_item: dict[str, int] = {o.id: 0 for o in request.orders}

    sheets_used = 0
    total_sheet_area = 0.0
    total_scrap_area = 0.0
    total_cost = 0.0

    o_idx = 0
    ops = 0

    while o_idx < len(order_groups):
        ops += 1
        if ops % 16 == 1 and time.perf_counter() >= deadline:
            return False, sheets_used, fulfilled_by_item, 0.0, round(total_cost, 2)

        cur_order: OrderItem2D = order_groups[o_idx][0]  # type: ignore[assignment]
        cur_rem = int(order_groups[o_idx][1])
        if cur_rem <= 0:
            o_idx += 1
            continue

        ow = _to_int(cur_order.width_mm)
        oh = _to_int(cur_order.height_mm)

        # Find next available stock sheet fitting this item
        chosen_grp = None
        for grp in stock_groups:
            ops += 1
            if ops % 64 == 0 and time.perf_counter() >= deadline:
                return False, sheets_used, fulfilled_by_item, 0.0, round(total_cost, 2)
            if int(grp[1]) <= 0:
                continue
            uw = int(grp[2])
            uh = int(grp[3])
            if ow <= uw and oh <= uh:
                chosen_grp = grp
                break

        if chosen_grp is None:
            o_idx += 1
            continue

        chosen_grp[1] = int(chosen_grp[1]) - 1
        chosen: StockSheet2D = chosen_grp[0]  # type: ignore[assignment]
        uw = _to_int(chosen.width_mm) - 2 * eff_trim
        uh = _to_int(chosen.height_mm) - 2 * eff_trim

        cursor_x = 0
        cursor_y = 0
        shelf_h = 0
        used_area_mm2 = 0.0
        remnant_area_mm2 = 0.0
        placed_on_sheet = 0

        def _account_shelf_right_offcut(cx: int, sh: int) -> float:
            rem_w = uw - cx - kerf if cx > 0 else 0
            if min_rw > 0 and min_rh > 0 and rem_w >= min_rw and sh >= min_rh:
                return _from_int(rem_w) * _from_int(sh)
            return 0.0

        scan_idx = o_idx
        while scan_idx < len(order_groups):
            ops += 1
            if ops % 16 == 1 and time.perf_counter() >= deadline:
                return False, sheets_used, fulfilled_by_item, 0.0, round(total_cost, 2)

            o_item: OrderItem2D = order_groups[scan_idx][0]  # type: ignore[assignment]
            rem_q = int(order_groups[scan_idx][1])
            if rem_q <= 0:
                scan_idx += 1
                continue

            w = _to_int(o_item.width_mm)
            h = _to_int(o_item.height_mm)

            if cursor_x > 0:
                if cursor_x + kerf + w <= uw and cursor_y + h <= uh:
                    cursor_x += kerf + w
                    shelf_h = max(shelf_h, h)
                    used_area_mm2 += _from_int(w) * _from_int(h)
                    placed_on_sheet += 1
                    order_groups[scan_idx][1] = rem_q - 1
                    fulfilled_by_item[o_item.id] += 1
                    continue
                # Close current shelf, account for its physical right-side offcut
                next_y = cursor_y + shelf_h + kerf
                if w <= uw and next_y + h <= uh:
                    remnant_area_mm2 += _account_shelf_right_offcut(cursor_x, shelf_h)
                    cursor_y = next_y
                    cursor_x = w
                    shelf_h = h
                    used_area_mm2 += _from_int(w) * _from_int(h)
                    placed_on_sheet += 1
                    order_groups[scan_idx][1] = rem_q - 1
                    fulfilled_by_item[o_item.id] += 1
                    continue
                break
            else:
                if w <= uw and cursor_y + h <= uh:
                    cursor_x = w
                    shelf_h = h
                    used_area_mm2 += _from_int(w) * _from_int(h)
                    placed_on_sheet += 1
                    order_groups[scan_idx][1] = rem_q - 1
                    fulfilled_by_item[o_item.id] += 1
                    continue
                break

        if placed_on_sheet == 0:
            break

        # Final shelf right-side physical offcut + top-of-sheet physical offcut
        remnant_area_mm2 += _account_shelf_right_offcut(cursor_x, shelf_h)
        rem_h = max(0, uh - (cursor_y + shelf_h + kerf))
        if min_rw > 0 and min_rh > 0 and uw >= min_rw and rem_h >= min_rh:
            remnant_area_mm2 += _from_int(uw) * _from_int(rem_h)

        sheet_area = chosen.width_mm * chosen.height_mm
        scrap_area = max(0.0, sheet_area - used_area_mm2 - remnant_area_mm2)

        sheets_used += 1
        total_sheet_area += sheet_area
        total_scrap_area += scrap_area
        total_cost += chosen.unit_cost

    waste_pct = round((total_scrap_area / total_sheet_area) * 100.0, 2) if total_sheet_area > 0 else 0.0
    return True, sheets_used, fulfilled_by_item, waste_pct, round(total_cost, 2)


def _build_baseline_comparison(
    baseline_completed: bool,
    base_sheets: int,
    base_fulfilled_by_item: dict[str, int],
    base_waste_pct: float,
    base_cost: float,
    opt_sheets: int,
    opt_fulfilled_by_item: dict[str, int],
    opt_waste_pct: float,
    opt_cost: float,
) -> BaselineComparison:
    base_total = sum(base_fulfilled_by_item.values())
    opt_total = sum(opt_fulfilled_by_item.values())

    if not baseline_completed:
        return BaselineComparison(
            comparable=False,
            incomparable_reason="Time budget expired before baseline calculation completed.",
            baseline_fulfilled_quantity=base_total,
            optimized_fulfilled_quantity=opt_total,
            baseline_fulfilled_by_item=base_fulfilled_by_item,
            optimized_fulfilled_by_item=opt_fulfilled_by_item,
            baseline_stock_used=base_sheets,
            optimized_stock_used=opt_sheets,
            baseline_waste_percent=base_waste_pct,
            optimized_waste_percent=opt_waste_pct,
            waste_reduction_percent=None,
            baseline_total_cost=base_cost,
            optimized_total_cost=opt_cost,
            cost_savings=None,
            cost_savings_percent=None,
        )

    if opt_total == 0 or base_fulfilled_by_item != opt_fulfilled_by_item:
        reason = (
            "Baseline and optimized plans fulfilled different order items or quantities; "
            "savings are omitted."
            if base_fulfilled_by_item != opt_fulfilled_by_item
            else "No demand fulfilled; baseline comparison not applicable."
        )
        return BaselineComparison(
            comparable=False,
            incomparable_reason=reason,
            baseline_fulfilled_quantity=base_total,
            optimized_fulfilled_quantity=opt_total,
            baseline_fulfilled_by_item=base_fulfilled_by_item,
            optimized_fulfilled_by_item=opt_fulfilled_by_item,
            baseline_stock_used=base_sheets,
            optimized_stock_used=opt_sheets,
            baseline_waste_percent=base_waste_pct,
            optimized_waste_percent=opt_waste_pct,
            waste_reduction_percent=None,
            baseline_total_cost=base_cost,
            optimized_total_cost=opt_cost,
            cost_savings=None,
            cost_savings_percent=None,
        )

    waste_reduction = round(base_waste_pct - opt_waste_pct, 2)
    cost_savings = round(base_cost - opt_cost, 2)
    cost_savings_pct = round((cost_savings / base_cost) * 100.0, 2) if base_cost > 0 else 0.0
    return BaselineComparison(
        comparable=True,
        incomparable_reason=None,
        baseline_fulfilled_quantity=base_total,
        optimized_fulfilled_quantity=opt_total,
        baseline_fulfilled_by_item=base_fulfilled_by_item,
        optimized_fulfilled_by_item=opt_fulfilled_by_item,
        baseline_stock_used=base_sheets,
        optimized_stock_used=opt_sheets,
        baseline_waste_percent=base_waste_pct,
        optimized_waste_percent=opt_waste_pct,
        waste_reduction_percent=waste_reduction,
        baseline_total_cost=base_cost,
        optimized_total_cost=opt_cost,
        cost_savings=cost_savings,
        cost_savings_percent=cost_savings_pct,
    )


def _check_any_item_fits_any_sheet(
    stocks: list[StockSheet2D],
    orders: list[OrderItem2D],
    eff_trim_s: int,
    deadline: float,
) -> tuple[bool, bool]:
    """
    Exact O((M + N) log M) initial placeability check using a 2D Pareto skyline of
    usable stock dimensions, strictly bounded by `deadline`.

    Returns `(any_item_fits, timed_out)`.
    When `timed_out` is True, the scan did not complete and infeasibility was NOT proven.
    """
    if time.perf_counter() >= deadline:
        return False, True

    usable_dims: list[tuple[int, int]] = []
    for s in stocks:
        if time.perf_counter() >= deadline:
            return False, True
        uw = _to_int(s.width_mm) - 2 * eff_trim_s
        uh = _to_int(s.height_mm) - 2 * eff_trim_s
        if uw > 0 and uh > 0:
            usable_dims.append((uw, uh))

    if not usable_dims:
        return False, False

    usable_dims.sort(key=lambda d: (-d[0], -d[1]))
    skyline_desc: list[tuple[int, int]] = []
    max_h = 0
    for uw, uh in usable_dims:
        if time.perf_counter() >= deadline:
            return False, True
        if uh > max_h:
            skyline_desc.append((uw, uh))
            max_h = uh

    # Reverse so widths are strictly ascending and heights strictly descending:
    # bisect_left(sky_w, ow) finds the smallest width >= ow, which has the maximum
    # height among all usable stocks with width >= ow.
    skyline_desc.reverse()
    sky_w = [d[0] for d in skyline_desc]
    sky_h = [d[1] for d in skyline_desc]
    n_sky = len(sky_w)

    for order in orders:
        if time.perf_counter() >= deadline:
            return False, True
        ow = _to_int(order.width_mm)
        oh = _to_int(order.height_mm)
        idx = bisect_left(sky_w, ow)
        if idx < n_sky and sky_h[idx] >= oh:
            return True, False
        if order.allow_rotation and ow != oh:
            idx_r = bisect_left(sky_w, oh)
            if idx_r < n_sky and sky_h[idx_r] >= ow:
                return True, False

    return False, False


def _build_queue_timeout_response(
    request: Solve2DRequest,
    queue_time_ms: float,
) -> Solve2DResponse:
    empty_fulfilled = {o.id: 0 for o in request.orders}
    unfulfilled = [
        UnfulfilledOrder(
            order_item_id=o.id,
            requested_quantity=o.quantity,
            fulfilled_quantity=0,
            unfulfilled_quantity=o.quantity,
        )
        for o in request.orders
    ]
    return Solve2DResponse(
        status=SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT,
        status_reason=(
            f"Time budget ({request.max_solve_seconds}s) expired while waiting in the "
            "2D solver queue before optimization could start."
        ),
        time_limit_reached=True,
        selected_strategy="none",
        strategies_evaluated=[],
        optimization_mode=request.optimization_mode,
        objective_priority=_objective_priority_text(request.optimization_mode),
        queue_time_ms=queue_time_ms,
        solve_time_ms=0.0,
        total_sheets_used=0,
        total_scrap_waste_area_mm2=0.0,
        total_reusable_remnant_area_mm2=0.0,
        total_waste_percent=0.0,
        total_efficiency_percent=0.0,
        total_cost=0.0,
        patterns=[],
        remnants_generated=[],
        unfulfilled_orders=unfulfilled,
        baseline_comparison=_build_baseline_comparison(
            False, 0, dict(empty_fulfilled), 0.0, 0.0, 0, dict(empty_fulfilled), 0.0, 0.0
        ),
        sanity_check=SanityCheckResult(passed=True, errors=[]),
    )


def solve_2d_cutting(
    request: Solve2DRequest,
    *,
    enqueue_time: float | None = None,
) -> Solve2DResponse:
    total_budget_s = max(0.0, request.max_solve_seconds)
    if enqueue_time is None:
        queue_start = _QUEUE_CLOCK()
        wait_timeout_s = total_budget_s
    else:
        queue_start = enqueue_time
        elapsed_before_lock = max(0.0, _QUEUE_CLOCK() - queue_start)
        wait_timeout_s = total_budget_s - elapsed_before_lock
        if wait_timeout_s <= 0.0:
            return _build_queue_timeout_response(
                request, round(elapsed_before_lock * 1000.0, 2)
            )

    acquired = _SOLVE_2D_LOCK.acquire(timeout=wait_timeout_s)
    if not acquired:
        queue_time_ms = round(max(0.0, _QUEUE_CLOCK() - queue_start) * 1000.0, 2)
        return _build_queue_timeout_response(request, queue_time_ms)

    try:
        queue_wait_s = max(0.0, _QUEUE_CLOCK() - queue_start)
        queue_time_ms = round(queue_wait_s * 1000.0, 2)
        remaining_budget_s = total_budget_s - queue_wait_s
        if remaining_budget_s <= 0.0:
            return _build_queue_timeout_response(request, queue_time_ms)
        return _solve_2d_cutting_locked(request, queue_time_ms, remaining_budget_s)
    finally:
        _SOLVE_2D_LOCK.release()


async def solve_2d_cutting_async(
    request: Solve2DRequest,
    enqueue_time: float | None = None,
) -> Solve2DResponse:
    """Async API entry point that preserves exact ASGI request arrival time,
    awaits the 2D solver lock without consuming worker threads or restarting the budget,
    and runs the CPU-bound solver in a single worker thread within the remaining budget."""
    total_budget_s = max(0.0, request.max_solve_seconds)
    t_enqueue = _QUEUE_CLOCK() if enqueue_time is None else enqueue_time
    queue_deadline = t_enqueue + total_budget_s

    acquired = _SOLVE_2D_LOCK.acquire(blocking=False)
    while not acquired:
        remaining = queue_deadline - _QUEUE_CLOCK()
        if remaining <= 0.0:
            queue_time_ms = round(max(0.0, _QUEUE_CLOCK() - t_enqueue) * 1000.0, 2)
            return _build_queue_timeout_response(request, queue_time_ms)
        await asyncio.sleep(min(0.002, remaining))
        acquired = _SOLVE_2D_LOCK.acquire(blocking=False)

    try:
        queue_wait_s = max(0.0, _QUEUE_CLOCK() - t_enqueue)
        remaining_budget_s = total_budget_s - queue_wait_s
        if remaining_budget_s <= 0.0:
            return _build_queue_timeout_response(request, round(queue_wait_s * 1000.0, 2))

        def _run_locked_from_enqueue() -> Solve2DResponse:
            effective_queue_s = max(0.0, _QUEUE_CLOCK() - t_enqueue)
            effective_queue_ms = round(effective_queue_s * 1000.0, 2)
            effective_remaining_s = total_budget_s - effective_queue_s
            if effective_remaining_s <= 0.0:
                return _build_queue_timeout_response(request, effective_queue_ms)
            return _solve_2d_cutting_locked(request, effective_queue_ms, effective_remaining_s)

        prev_switch_interval = sys.getswitchinterval()
        if prev_switch_interval > 0.0005:
            sys.setswitchinterval(0.0005)
        try:
            return await anyio.to_thread.run_sync(_run_locked_from_enqueue)
        finally:
            if prev_switch_interval > 0.0005:
                sys.setswitchinterval(prev_switch_interval)
    finally:
        _SOLVE_2D_LOCK.release()


def _solve_2d_cutting_locked(
    request: Solve2DRequest,
    queue_time_ms: float,
    remaining_budget_s: float | None = None,
) -> Solve2DResponse:
    start_time = time.perf_counter()
    budget_s = request.max_solve_seconds if remaining_budget_s is None else max(0.0, remaining_budget_s)
    deadline = start_time + budget_s
    c = request.constraints
    priority_desc = _objective_priority_text(request.optimization_mode)
    empty_fulfilled = {o.id: 0 for o in request.orders}

    # Check proven infeasibility within the shared budget: does ANY order item fit ANY stock sheet?
    trim_s = _to_int(c.edge_trim_mm)
    kerf_s = _to_int(c.kerf_mm)
    eff_trim_s = trim_s if trim_s == 0 else ((trim_s - kerf_s) + kerf_s if trim_s > kerf_s else trim_s + kerf_s)

    any_item_fits_any_sheet, scan_timed_out = _check_any_item_fits_any_sheet(
        request.stocks, request.orders, eff_trim_s, deadline
    )

    if scan_timed_out:
        unfulfilled = [
            UnfulfilledOrder(
                order_item_id=o.id,
                requested_quantity=o.quantity,
                fulfilled_quantity=0,
                unfulfilled_quantity=o.quantity,
            )
            for o in request.orders
        ]
        return Solve2DResponse(
            status=SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT,
            status_reason=(
                f"Time budget ({request.max_solve_seconds}s) expired during initial "
                "placeability scan before infeasibility could be proven."
            ),
            time_limit_reached=True,
            selected_strategy="none",
            strategies_evaluated=[],
            optimization_mode=request.optimization_mode,
            objective_priority=priority_desc,
            queue_time_ms=queue_time_ms,
            solve_time_ms=round((time.perf_counter() - start_time) * 1000.0, 2),
            total_sheets_used=0,
            total_scrap_waste_area_mm2=0.0,
            total_reusable_remnant_area_mm2=0.0,
            total_waste_percent=0.0,
            total_efficiency_percent=0.0,
            total_cost=0.0,
            patterns=[],
            remnants_generated=[],
            unfulfilled_orders=unfulfilled,
            baseline_comparison=_build_baseline_comparison(
                False, 0, dict(empty_fulfilled), 0.0, 0.0, 0, dict(empty_fulfilled), 0.0, 0.0
            ),
            sanity_check=SanityCheckResult(passed=True, errors=[]),
        )

    if not any_item_fits_any_sheet:
        unfulfilled = [
            UnfulfilledOrder(
                order_item_id=o.id,
                requested_quantity=o.quantity,
                fulfilled_quantity=0,
                unfulfilled_quantity=o.quantity,
            )
            for o in request.orders
        ]
        # No item fits any sheet (even with rotation), so naive baseline provably places 0 items.
        return Solve2DResponse(
            status=SolveStatus.INFEASIBLE,
            status_reason="Proven infeasible: no requested piece fits into any available stock sheet under current edge trim and grain direction constraints.",
            time_limit_reached=False,
            selected_strategy="none",
            strategies_evaluated=[],
            optimization_mode=request.optimization_mode,
            objective_priority=priority_desc,
            queue_time_ms=queue_time_ms,
            solve_time_ms=round((time.perf_counter() - start_time) * 1000.0, 2),
            total_sheets_used=0,
            total_scrap_waste_area_mm2=0.0,
            total_reusable_remnant_area_mm2=0.0,
            total_waste_percent=0.0,
            total_efficiency_percent=0.0,
            total_cost=0.0,
            patterns=[],
            remnants_generated=[],
            unfulfilled_orders=unfulfilled,
            baseline_comparison=_build_baseline_comparison(
                True, 0, dict(empty_fulfilled), 0.0, 0.0, 0, dict(empty_fulfilled), 0.0, 0.0
            ),
            sanity_check=SanityCheckResult(passed=True, errors=[]),
        )

    item_specs = [
        _ItemSpec(
            order_item_id=o.id,
            label=o.label or o.id,
            w=_to_int(o.width_mm),
            h=_to_int(o.height_mm),
            quantity=o.quantity,
            allow_rotation=o.allow_rotation,
            priority=o.priority,
        )
        for o in request.orders
    ]
    total_items = sum(s.quantity for s in item_specs)

    stocks_ordered = sorted(
        request.stocks,
        key=lambda s: (not s.is_remnant, -(s.width_mm * s.height_mm), s.unit_cost),
    )
    stock_map = {s.id: s for s in request.stocks}
    all_rotatable = all(o.allow_rotation for o in request.orders)
    has_costs = any(s.unit_cost > 0 for s in request.stocks)

    strategies_evaluated: list[StrategySummary] = []
    best_candidate: _ValidatedCandidate | None = None
    time_limit_reached = False

    def evaluate_candidate(name: str, patterns: list[CuttingPattern2D] | None) -> None:
        nonlocal best_candidate, time_limit_reached
        if not patterns:
            return
        if time.perf_counter() >= deadline:
            time_limit_reached = True
            return

        fulfilled_map, unfulfilled = _compute_fulfilled_and_unfulfilled(request, patterns)
        sanity = validate_2d_solution(request, patterns, unfulfilled, deadline=deadline)
        if not sanity.passed:
            if time.perf_counter() >= deadline:
                time_limit_reached = True
            return

        sheets, fulfilled_qty, scrap_area, rem_area, waste_pct, eff_pct, cost = _compute_metrics(
            patterns, stock_map
        )
        strategies_evaluated.append(
            StrategySummary(
                strategy_name=name,
                sheets_used=sheets,
                fulfilled_quantity=fulfilled_qty,
                waste_percent=waste_pct,
                total_cost=cost,
            )
        )

        # Objective ranking strictly per OptimizationMode
        if request.optimization_mode == OptimizationMode.MIN_WASTE:
            rank = (-fulfilled_qty, waste_pct, float(cost) if has_costs else 0.0, sheets, scrap_area)
        elif request.optimization_mode == OptimizationMode.MIN_SETUPS:
            rank = (-fulfilled_qty, float(sheets), float(cost) if has_costs else 0.0, int(round(waste_pct * 100)), scrap_area)
        else:  # BALANCED
            rank = (-fulfilled_qty, float(cost) if has_costs else float(sheets), float(sheets), int(round(waste_pct * 100)), scrap_area)

        if best_candidate is None or rank < best_candidate.rank:
            best_candidate = _ValidatedCandidate(
                strategy_name=name,
                patterns=patterns,
                remnants_generated=[r for p in patterns for r in p.remnants],
                fulfilled_by_item=fulfilled_map,
                unfulfilled_orders=unfulfilled,
                sheets_used=sheets,
                fulfilled_qty=fulfilled_qty,
                total_scrap_area=scrap_area,
                total_remnant_area=rem_area,
                total_waste_pct=waste_pct,
                total_eff_pct=eff_pct,
                total_cost=cost,
                sanity_check=sanity,
                rank=rank,
            )

    # 1. Per-item-rotation-aware Guillotine BSSF & BAF strategies
    sort_variants: list[tuple[str, list[_ItemSpec]]] = [
        ("AREA", sorted(item_specs, key=lambda i: (-(i.w * i.h), -max(i.w, i.h)))),
        ("MAXSIDE", sorted(item_specs, key=lambda i: (-max(i.w, i.h), -(i.w * i.h)))),
        ("PERI", sorted(item_specs, key=lambda i: (-(i.w + i.h), -(i.w * i.h)))),
    ]
    custom_rules: list[tuple[Literal["bssf", "baf"], Literal["sas", "las", "maxas"]]] = [
        ("bssf", "sas"),
        ("baf", "sas"),
        ("bssf", "las"),
        ("baf", "maxas"),
    ]
    for sort_label, sorted_specs in sort_variants:
        for fit_r, split_r in custom_rules:
            if time.perf_counter() >= deadline:
                time_limit_reached = True
                break
            name = f"guillotine-{fit_r.upper()}-{split_r.upper()}-{sort_label}"
            pats = _run_custom_guillotine(sorted_specs, stocks_ordered, c, fit_r, split_r, deadline)
            if pats is None and time.perf_counter() >= deadline:
                time_limit_reached = True
                break
            evaluate_candidate(name, pats)
            if time_limit_reached:
                break
        if time_limit_reached:
            break

    # 2. rectpack Guillotine BSSF & BAF strategies (cooperatively time-bounded)
    if not time_limit_reached:
        rectpack_configs = [
            ("rectpack-GuillotineBssfSas-AREA", GuillotineBssfSas, SORT_AREA),
            ("rectpack-GuillotineBafSas-AREA", GuillotineBafSas, SORT_AREA),
            ("rectpack-GuillotineBssfLas-LSIDE", GuillotineBssfLas, SORT_LSIDE),
            ("rectpack-GuillotineBafMaxas-PERI", GuillotineBafMaxas, SORT_PERI),
            ("rectpack-GuillotineBlsfSas-AREA", GuillotineBlsfSas, SORT_AREA),
        ]
        for name, algo, sort_algo in rectpack_configs:
            if time.perf_counter() >= deadline:
                time_limit_reached = True
                break
            pats, timed_out = _run_rectpack_with_budget(
                item_specs,
                total_items,
                stocks_ordered,
                c,
                pack_algo=algo,
                sort_algo=sort_algo,
                allow_global_rotation=all_rotatable,
                deadline=deadline,
            )
            if timed_out:
                time_limit_reached = True
                break
            evaluate_candidate(name, pats)
            if time_limit_reached:
                break

    if best_candidate is None:
        unfulfilled = [
            UnfulfilledOrder(
                order_item_id=o.id,
                requested_quantity=o.quantity,
                fulfilled_quantity=0,
                unfulfilled_quantity=o.quantity,
            )
            for o in request.orders
        ]
        b_ok, b_sheets, b_map, b_waste, b_cost = (
            _solve_baseline_naive_2d(request, deadline)
            if not time_limit_reached and time.perf_counter() < deadline
            else (False, 0, dict(empty_fulfilled), 0.0, 0.0)
        )
        final_empty_status = (
            SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT
            if time_limit_reached
            else SolveStatus.NO_SOLUTION_FOUND
        )
        empty_reason = (
            f"Time budget ({request.max_solve_seconds}s) expired before any validated guillotine plan could be found."
            if time_limit_reached
            else "Heuristic strategies completed before time limit without finding a valid guillotine plan (not a proof of infeasibility)."
        )
        return Solve2DResponse(
            status=final_empty_status,
            status_reason=empty_reason,
            time_limit_reached=time_limit_reached,
            selected_strategy="none",
            strategies_evaluated=strategies_evaluated,
            optimization_mode=request.optimization_mode,
            objective_priority=priority_desc,
            queue_time_ms=queue_time_ms,
            solve_time_ms=round((time.perf_counter() - start_time) * 1000.0, 2),
            total_sheets_used=0,
            total_scrap_waste_area_mm2=0.0,
            total_reusable_remnant_area_mm2=0.0,
            total_waste_percent=0.0,
            total_efficiency_percent=0.0,
            total_cost=0.0,
            patterns=[],
            remnants_generated=[],
            unfulfilled_orders=unfulfilled,
            baseline_comparison=_build_baseline_comparison(
                b_ok, b_sheets, b_map, b_waste, b_cost, 0, dict(empty_fulfilled), 0.0, 0.0
            ),
            sanity_check=SanityCheckResult(passed=True, errors=[]),
        )

    # Reuse the already-validated candidate & metrics directly (NO second validation call!)
    if best_candidate.unfulfilled_orders:
        final_status = SolveStatus.PARTIAL
        reason = (
            "Partial validated guillotine plan returned before time limit expired."
            if time_limit_reached
            else "Partial validated guillotine plan produced; remaining demand could not be placed within available stock or heuristic strategies."
        )
    else:
        final_status = SolveStatus.FEASIBLE
        reason = (
            "Complete validated guillotine plan returned before time limit expired."
            if time_limit_reached
            else "Complete validated guillotine plan found by best heuristic strategy."
        )

    # Run naive baseline only within remaining budget; preserve validated optimized plan if baseline cannot finish
    if not time_limit_reached and time.perf_counter() < deadline:
        b_ok, b_sheets, b_map, b_waste, b_cost = _solve_baseline_naive_2d(request, deadline)
        if not b_ok and time.perf_counter() >= deadline:
            time_limit_reached = True
    else:
        b_ok, b_sheets, b_map, b_waste, b_cost = False, 0, dict(empty_fulfilled), 0.0, 0.0

    baseline_cmp = _build_baseline_comparison(
        baseline_completed=b_ok,
        base_sheets=b_sheets,
        base_fulfilled_by_item=b_map,
        base_waste_pct=b_waste,
        base_cost=b_cost,
        opt_sheets=best_candidate.sheets_used,
        opt_fulfilled_by_item=best_candidate.fulfilled_by_item,
        opt_waste_pct=best_candidate.total_waste_pct,
        opt_cost=best_candidate.total_cost,
    )

    elapsed_ms = round((time.perf_counter() - start_time) * 1000.0, 2)

    return Solve2DResponse(
        status=final_status,
        status_reason=reason,
        time_limit_reached=time_limit_reached,
        selected_strategy=best_candidate.strategy_name,
        strategies_evaluated=strategies_evaluated,
        optimization_mode=request.optimization_mode,
        objective_priority=priority_desc,
        queue_time_ms=queue_time_ms,
        solve_time_ms=elapsed_ms,
        total_sheets_used=best_candidate.sheets_used,
        total_scrap_waste_area_mm2=best_candidate.total_scrap_area,
        total_reusable_remnant_area_mm2=best_candidate.total_remnant_area,
        total_waste_percent=best_candidate.total_waste_pct,
        total_efficiency_percent=best_candidate.total_eff_pct,
        total_cost=best_candidate.total_cost,
        patterns=best_candidate.patterns,
        remnants_generated=best_candidate.remnants_generated,
        unfulfilled_orders=best_candidate.unfulfilled_orders,
        baseline_comparison=baseline_cmp,
        sanity_check=best_candidate.sanity_check,
    )
