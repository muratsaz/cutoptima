from __future__ import annotations

import time
from dataclasses import dataclass

from app.models.common import SanityCheckResult, UnfulfilledOrder
from app.models.cutting_2d import CuttingPattern2D, Solve2DRequest
from app.models.slitting_1d import CuttingPattern1D, Solve1DRequest

EPS = 1e-3  # 0.001 mm geometric tolerance (matches SCALE=1000 micrometer precision)
LENGTH_EPS = 1e-3  # 0.001 m tolerance for roll length matching


def count_1d_knives(
    num_strips: int,
    has_left_trim: bool,
    has_right_trim: bool,
    has_leftover: bool,
    separate_remnant: bool,
    edge_trims_count: bool,
) -> int:
    """
    Physical slitter knife count:
    - Interior cuts between adjacent strips: (num_strips - 1)
    - Cut separating last strip from leftover: 1 if has_leftover else 0
    - Left edge trim knife (at trim_l): 1 if (has_left_trim and edge_trims_count) else 0
    - Right edge trim knife (at stock_w - trim_r):
        * Needed when (not has_leftover and has_right_trim) OR (has_leftover and separate_remnant and has_right_trim)
        * Counted toward max_knives only if edge_trims_count is True.
    """
    if num_strips <= 0:
        return 0
    knives = num_strips - 1
    if has_leftover:
        knives += 1
    if edge_trims_count:
        if has_left_trim:
            knives += 1
        if has_right_trim and (not has_leftover or separate_remnant):
            knives += 1
    return knives


def validate_1d_solution(
    request: Solve1DRequest,
    patterns: list[CuttingPattern1D],
    unfulfilled_orders: list[UnfulfilledOrder] | None = None,
) -> SanityCheckResult:
    errors: list[str] = []
    c = request.constraints

    stock_map = {s.id: s for s in request.stocks}
    order_map = {o.id: o for o in request.orders}
    unfulfilled_map = {u.order_item_id: u.unfulfilled_quantity for u in (unfulfilled_orders or [])}

    stock_usage: dict[str, int] = {s.id: 0 for s in request.stocks}
    order_fulfilled: dict[str, int] = {o.id: 0 for o in request.orders}

    for pat in patterns:
        if pat.stock_id not in stock_map:
            errors.append(f"Pattern #{pat.pattern_index}: unknown stock_id '{pat.stock_id}'.")
            continue

        stock = stock_map[pat.stock_id]
        stock_usage[pat.stock_id] += pat.repeat_count

        min_x = c.edge_trim_left_mm
        max_x = stock.width_mm - c.edge_trim_right_mm
        has_left_trim = c.edge_trim_left_mm > EPS
        has_right_trim = c.edge_trim_right_mm > EPS

        sorted_strips = sorted(pat.strips, key=lambda s: s.x_start_mm)
        if not sorted_strips:
            errors.append(f"Pattern #{pat.pattern_index}: pattern has no strips.")
            continue

        knives = sorted(pat.knife_positions_mm)

        def has_knife_at(target_mm: float) -> bool:
            return any(abs(k - target_mm) <= EPS * 5 for k in knives)

        # Verify left trim knife if left trim is configured
        if has_left_trim and not has_knife_at(min_x):
            errors.append(
                f"Pattern #{pat.pattern_index}: missing left edge trim knife at {min_x}mm."
            )

        for idx, strip in enumerate(sorted_strips):
            if strip.order_item_id not in order_map:
                errors.append(
                    f"Pattern #{pat.pattern_index}: unknown order_item_id '{strip.order_item_id}'."
                )
                continue

            order_item = order_map[strip.order_item_id]
            order_fulfilled[strip.order_item_id] += pat.repeat_count

            # Roll length contract check
            if (
                order_item.required_length_m is not None
                and abs(stock.length_m - order_item.required_length_m) > LENGTH_EPS
            ):
                errors.append(
                    f"Pattern #{pat.pattern_index}: order '{order_item.id}' requires roll length "
                    f"{order_item.required_length_m}m but stock '{stock.id}' has {stock.length_m}m."
                )

            if abs(strip.width_mm - order_item.width_mm) > EPS * 5:
                errors.append(
                    f"Pattern #{pat.pattern_index}: strip width {strip.width_mm}mm != "
                    f"order width {order_item.width_mm}mm."
                )
            if abs((strip.x_end_mm - strip.x_start_mm) - strip.width_mm) > EPS * 5:
                errors.append(
                    f"Pattern #{pat.pattern_index}: strip span mismatch [{strip.x_start_mm}, {strip.x_end_mm}]."
                )
            if strip.x_start_mm < min_x - EPS:
                errors.append(
                    f"Pattern #{pat.pattern_index}: strip starts at {strip.x_start_mm}mm "
                    f"inside left edge trim ({min_x}mm)."
                )
            if strip.x_end_mm > max_x + EPS:
                errors.append(
                    f"Pattern #{pat.pattern_index}: strip ends at {strip.x_end_mm}mm "
                    f"exceeding usable bound ({max_x}mm)."
                )

            if idx > 0:
                prev = sorted_strips[idx - 1]
                gap = strip.x_start_mm - prev.x_end_mm
                if gap < c.kerf_mm - EPS:
                    errors.append(
                        f"Pattern #{pat.pattern_index}: overlap or kerf violation between "
                        f"strips (gap={gap:.4f}mm < kerf={c.kerf_mm}mm)."
                    )
                expected_knife = prev.x_end_mm + c.kerf_mm / 2.0
                if not has_knife_at(expected_knife):
                    errors.append(
                        f"Pattern #{pat.pattern_index}: missing separating knife at "
                        f"{expected_knife:.4f}mm between strips."
                    )

        last_end = sorted_strips[-1].x_end_mm
        has_leftover = (max_x - last_end) > EPS

        if has_leftover:
            # Must have a separating knife immediately after the last strip
            after_last_knife = last_end + c.kerf_mm / 2.0
            if not has_knife_at(after_last_knife):
                errors.append(
                    f"Pattern #{pat.pattern_index}: missing separating knife at "
                    f"{after_last_knife:.4f}mm after last strip."
                )

            if pat.remnant is not None:
                expected_rem_start = last_end + c.kerf_mm
                expected_rem_end = max_x
                expected_rem_w = expected_rem_end - expected_rem_start

                if expected_rem_w < c.min_remnant_width_mm - EPS:
                    errors.append(
                        f"Pattern #{pat.pattern_index}: physical remnant width {expected_rem_w:.4f}mm "
                        f"(after kerf) is below threshold {c.min_remnant_width_mm}mm."
                    )
                if (
                    abs(pat.remnant.x_start_mm - expected_rem_start) > EPS * 5
                    or abs(pat.remnant.x_end_mm - expected_rem_end) > EPS * 5
                    or abs(pat.remnant.width_mm - expected_rem_w) > EPS * 5
                ):
                    errors.append(
                        f"Pattern #{pat.pattern_index}: reported remnant "
                        f"[{pat.remnant.x_start_mm}, {pat.remnant.x_end_mm}] (w={pat.remnant.width_mm}mm) "
                        f"does not match physical separated interval "
                        f"[{expected_rem_start:.4f}, {expected_rem_end:.4f}] (w={expected_rem_w:.4f}mm)."
                    )
                if has_right_trim and not has_knife_at(max_x):
                    errors.append(
                        f"Pattern #{pat.pattern_index}: remnant claimed without right edge trim "
                        f"knife at {max_x}mm to physically separate it from right trim."
                    )
        else:
            if has_right_trim and not has_knife_at(max_x):
                errors.append(
                    f"Pattern #{pat.pattern_index}: missing right edge trim knife at {max_x}mm."
                )
            if pat.remnant is not None:
                errors.append(
                    f"Pattern #{pat.pattern_index}: remnant reported despite zero leftover width."
                )

        # Count knives from actual knife_positions_mm against max_knives
        counted_knives = len(knives)
        if not c.edge_trims_count_toward_max_knives:
            if has_left_trim and has_knife_at(min_x):
                counted_knives -= 1
            if has_right_trim and has_knife_at(max_x):
                counted_knives -= 1
        counted_knives = max(0, counted_knives)

        required_knives = count_1d_knives(
            num_strips=len(sorted_strips),
            has_left_trim=has_left_trim,
            has_right_trim=has_right_trim,
            has_leftover=has_leftover,
            separate_remnant=pat.remnant is not None,
            edge_trims_count=c.edge_trims_count_toward_max_knives,
        )
        if counted_knives > c.max_knives or required_knives > c.max_knives or pat.knives_used > c.max_knives:
            errors.append(
                f"Pattern #{pat.pattern_index}: knives (counted={counted_knives}, "
                f"required={required_knives}, reported={pat.knives_used}) "
                f"exceeds max_knives ({c.max_knives})."
            )

        # Independently recalculate used width, remnant width, scrap waste, and percentages
        recalc_used = sum(s.width_mm for s in sorted_strips)
        recalc_rem = pat.remnant.width_mm if pat.remnant is not None else 0.0
        recalc_scrap = max(0.0, stock.width_mm - recalc_used - recalc_rem)
        recalc_waste_pct = round((recalc_scrap / stock.width_mm) * 100.0, 2)
        recalc_eff_pct = round(((recalc_used + recalc_rem) / stock.width_mm) * 100.0, 2)

        if abs(pat.used_width_mm - recalc_used) > 0.05:
            errors.append(
                f"Pattern #{pat.pattern_index}: used_width_mm ({pat.used_width_mm}) != recalculated ({recalc_used:.4f})."
            )
        if abs(pat.reusable_remnant_width_mm - recalc_rem) > 0.05:
            errors.append(
                f"Pattern #{pat.pattern_index}: reusable_remnant_width_mm ({pat.reusable_remnant_width_mm}) != recalculated ({recalc_rem:.4f})."
            )
        if abs(pat.scrap_waste_mm - recalc_scrap) > 0.05:
            errors.append(
                f"Pattern #{pat.pattern_index}: scrap_waste_mm ({pat.scrap_waste_mm}) != recalculated ({recalc_scrap:.4f})."
            )
        if abs(pat.waste_percent - recalc_waste_pct) > 0.05:
            errors.append(
                f"Pattern #{pat.pattern_index}: waste_percent ({pat.waste_percent}) != recalculated ({recalc_waste_pct})."
            )
        if abs(pat.efficiency_percent - recalc_eff_pct) > 0.05:
            errors.append(
                f"Pattern #{pat.pattern_index}: efficiency_percent ({pat.efficiency_percent}) != recalculated ({recalc_eff_pct})."
            )

    for s_id, used in stock_usage.items():
        if used > stock_map[s_id].quantity:
            errors.append(
                f"Stock '{s_id}' over-allocated: used {used} > available {stock_map[s_id].quantity}."
            )

    for o_id, got in order_fulfilled.items():
        needed = order_map[o_id].quantity
        unfulfilled = unfulfilled_map.get(o_id, 0)
        if got > needed:
            errors.append(f"Order '{o_id}' over-fulfilled: got {got} > requested {needed}.")
        elif got + unfulfilled != needed:
            errors.append(
                f"Order '{o_id}' demand accounting mismatch: fulfilled ({got}) + "
                f"unfulfilled ({unfulfilled}) != requested ({needed})."
            )

    return SanityCheckResult(passed=len(errors) == 0, errors=errors)


@dataclass
class _Rect:
    x: float
    y: float
    w: float
    h: float


def _rect_matches(r: _Rect, x: float, y: float, w: float, h: float) -> bool:
    tol = EPS * 5
    return (
        abs(r.x - x) <= tol
        and abs(r.y - y) <= tol
        and abs(r.w - w) <= tol
        and abs(r.h - h) <= tol
    )


def validate_2d_solution(
    request: Solve2DRequest,
    patterns: list[CuttingPattern2D],
    unfulfilled_orders: list[UnfulfilledOrder] | None = None,
    *,
    deadline: float | None = None,
) -> SanityCheckResult:
    errors: list[str] = []
    c = request.constraints

    def _timed_out() -> bool:
        return deadline is not None and time.perf_counter() >= deadline

    if _timed_out():
        return SanityCheckResult(
            passed=False,
            errors=["Validation interrupted: time budget exceeded."],
        )

    stock_map = {s.id: s for s in request.stocks}
    order_map = {o.id: o for o in request.orders}
    unfulfilled_map = {u.order_item_id: u.unfulfilled_quantity for u in (unfulfilled_orders or [])}

    stock_usage: dict[str, int] = {s.id: 0 for s in request.stocks}
    order_fulfilled: dict[str, int] = {o.id: 0 for o in request.orders}

    for pat in patterns:
        if _timed_out():
            return SanityCheckResult(
                passed=False,
                errors=["Validation interrupted: time budget exceeded."],
            )
        if pat.stock_id not in stock_map:
            errors.append(f"Sheet #{pat.pattern_index}: unknown stock_id '{pat.stock_id}'.")
            continue

        stock = stock_map[pat.stock_id]
        stock_usage[pat.stock_id] += 1

        min_x = c.edge_trim_mm
        min_y = c.edge_trim_mm
        max_x = stock.width_mm - c.edge_trim_mm
        max_y = stock.height_mm - c.edge_trim_mm

        # 1. Independently replay guillotine cut sequence from root sheet S0
        active_nodes: dict[str, _Rect] = {
            "S0": _Rect(0.0, 0.0, stock.width_mm, stock.height_mm)
        }
        guillotine_ok = True

        for step_idx, step in enumerate(pat.cut_steps):
            if step_idx % 16 == 0 and _timed_out():
                return SanityCheckResult(
                    passed=False,
                    errors=["Validation interrupted: time budget exceeded."],
                )
            if step.parent_node_id not in active_nodes:
                errors.append(
                    f"Sheet #{pat.pattern_index} step #{step.step_index}: "
                    f"parent node '{step.parent_node_id}' does not exist or was already cut."
                )
                guillotine_ok = False
                break

            parent = active_nodes.pop(step.parent_node_id)

            if abs(step.kerf_mm - c.kerf_mm) > EPS:
                errors.append(
                    f"Sheet #{pat.pattern_index} step #{step.step_index}: "
                    f"cut kerf ({step.kerf_mm}mm) != machine kerf ({c.kerf_mm}mm)."
                )
                guillotine_ok = False
                break

            if step.axis == "vertical":
                if step.offset_mm <= EPS or step.offset_mm >= parent.w - EPS:
                    errors.append(
                        f"Sheet #{pat.pattern_index} step #{step.step_index}: "
                        f"vertical cut offset {step.offset_mm}mm is outside parent width {parent.w}mm."
                    )
                    guillotine_ok = False
                    break
                expected_pos = parent.x + step.offset_mm
                if abs(step.position_mm - expected_pos) > EPS * 5:
                    errors.append(
                        f"Sheet #{pat.pattern_index} step #{step.step_index}: "
                        f"vertical cut position {step.position_mm}mm != {expected_pos:.4f}mm."
                    )
                    guillotine_ok = False
                    break
                child_a = _Rect(parent.x, parent.y, step.offset_mm, parent.h)
                rem_w = parent.w - step.offset_mm - step.kerf_mm
                child_b = (
                    _Rect(parent.x + step.offset_mm + step.kerf_mm, parent.y, rem_w, parent.h)
                    if rem_w > EPS
                    else None
                )
            else:  # horizontal
                if step.offset_mm <= EPS or step.offset_mm >= parent.h - EPS:
                    errors.append(
                        f"Sheet #{pat.pattern_index} step #{step.step_index}: "
                        f"horizontal cut offset {step.offset_mm}mm is outside parent height {parent.h}mm."
                    )
                    guillotine_ok = False
                    break
                expected_pos = parent.y + step.offset_mm
                if abs(step.position_mm - expected_pos) > EPS * 5:
                    errors.append(
                        f"Sheet #{pat.pattern_index} step #{step.step_index}: "
                        f"horizontal cut position {step.position_mm}mm != {expected_pos:.4f}mm."
                    )
                    guillotine_ok = False
                    break
                child_a = _Rect(parent.x, parent.y, parent.w, step.offset_mm)
                rem_h = parent.h - step.offset_mm - step.kerf_mm
                child_b = (
                    _Rect(parent.x, parent.y + step.offset_mm + step.kerf_mm, parent.w, rem_h)
                    if rem_h > EPS
                    else None
                )

            if abs(child_a.w - step.child_a_width_mm) > EPS * 5 or abs(child_a.h - step.child_a_height_mm) > EPS * 5:
                errors.append(
                    f"Sheet #{pat.pattern_index} step #{step.step_index}: child_a dimensions mismatch."
                )
                guillotine_ok = False
                break

            active_nodes[step.child_a_id] = child_a

            if child_b is not None:
                if not step.child_b_id:
                    errors.append(
                        f"Sheet #{pat.pattern_index} step #{step.step_index}: missing child_b_id."
                    )
                    guillotine_ok = False
                    break
                if (
                    step.child_b_width_mm is None
                    or step.child_b_height_mm is None
                    or abs(child_b.w - step.child_b_width_mm) > EPS * 5
                    or abs(child_b.h - step.child_b_height_mm) > EPS * 5
                ):
                    errors.append(
                        f"Sheet #{pat.pattern_index} step #{step.step_index}: child_b dimensions mismatch."
                    )
                    guillotine_ok = False
                    break
                active_nodes[step.child_b_id] = child_b

        unmatched_leaves = dict(active_nodes)
        verified_piece_area = 0.0
        verified_remnant_area = 0.0

        for i, p in enumerate(pat.pieces):
            if i % 16 == 0 and _timed_out():
                return SanityCheckResult(
                    passed=False,
                    errors=["Validation interrupted: time budget exceeded."],
                )
            if p.order_item_id not in order_map:
                errors.append(
                    f"Sheet #{pat.pattern_index}: unknown order_item_id '{p.order_item_id}'."
                )
                continue

            order_item = order_map[p.order_item_id]
            order_fulfilled[p.order_item_id] += 1

            if not order_item.allow_rotation and p.rotated:
                errors.append(
                    f"Sheet #{pat.pattern_index}: piece '{p.order_item_id}' was rotated "
                    "despite allow_rotation=False (grain direction lock)."
                )

            expected_w = order_item.height_mm if p.rotated else order_item.width_mm
            expected_h = order_item.width_mm if p.rotated else order_item.height_mm
            if abs(p.width_mm - expected_w) > EPS * 5 or abs(p.height_mm - expected_h) > EPS * 5:
                errors.append(
                    f"Sheet #{pat.pattern_index}: piece '{p.order_item_id}' dimensions "
                    f"({p.width_mm}x{p.height_mm}) do not match order ({expected_w}x{expected_h})."
                )

            if p.x_mm < min_x - EPS or p.y_mm < min_y - EPS:
                errors.append(
                    f"Sheet #{pat.pattern_index}: piece '{p.order_item_id}' at ({p.x_mm}, {p.y_mm}) "
                    f"violates edge trim ({c.edge_trim_mm}mm)."
                )
            if p.x_mm + p.width_mm > max_x + EPS or p.y_mm + p.height_mm > max_y + EPS:
                errors.append(
                    f"Sheet #{pat.pattern_index}: piece '{p.order_item_id}' exceeds sheet bounds "
                    f"({max_x}x{max_y}mm)."
                )

            if guillotine_ok:
                matched_key: str | None = None
                if p.node_id and p.node_id in unmatched_leaves:
                    if _rect_matches(unmatched_leaves[p.node_id], p.x_mm, p.y_mm, p.width_mm, p.height_mm):
                        matched_key = p.node_id
                if matched_key is None:
                    for k, leaf in unmatched_leaves.items():
                        if _rect_matches(leaf, p.x_mm, p.y_mm, p.width_mm, p.height_mm):
                            matched_key = k
                            break
                if matched_key is None:
                    errors.append(
                        f"Sheet #{pat.pattern_index}: piece '{p.order_item_id}' at "
                        f"({p.x_mm}, {p.y_mm}, {p.width_mm}x{p.height_mm}) is not produced "
                        "by a valid guillotine cut sequence."
                    )
                else:
                    leaf_rect = unmatched_leaves.pop(matched_key)
                    verified_piece_area += leaf_rect.w * leaf_rect.h

        # O(N log N) sweep-line non-overlap & kerf preservation check (mathematically equivalent to full pairwise)
        sorted_pieces = sorted(pat.pieces, key=lambda pc: (pc.x_mm, pc.y_mm))
        n_pieces = len(sorted_pieces)
        inner_ops = 0
        for i in range(n_pieces):
            if i % 16 == 0 and _timed_out():
                return SanityCheckResult(
                    passed=False,
                    errors=["Validation interrupted: time budget exceeded."],
                )
            p = sorted_pieces[i]
            p_right_with_kerf = p.x_mm + p.width_mm + c.kerf_mm - EPS
            for j in range(i + 1, n_pieces):
                inner_ops += 1
                if inner_ops % 512 == 0 and _timed_out():
                    return SanityCheckResult(
                        passed=False,
                        errors=["Validation interrupted: time budget exceeded."],
                    )
                q = sorted_pieces[j]
                if q.x_mm >= p_right_with_kerf:
                    break
                sep_x = q.x_mm - (p.x_mm + p.width_mm)
                sep_y = max(q.y_mm - (p.y_mm + p.height_mm), p.y_mm - (q.y_mm + q.height_mm))
                if sep_x < c.kerf_mm - EPS and sep_y < c.kerf_mm - EPS:
                    errors.append(
                        f"Sheet #{pat.pattern_index}: overlap or kerf violation between "
                        f"'{p.order_item_id}' and '{q.order_item_id}' "
                        f"(sep_x={sep_x:.4f}mm, sep_y={sep_y:.4f}mm, kerf={c.kerf_mm}mm)."
                    )

        for rem_idx, rem in enumerate(pat.remnants):
            if rem_idx % 16 == 0 and _timed_out():
                return SanityCheckResult(
                    passed=False,
                    errors=["Validation interrupted: time budget exceeded."],
                )
            if rem.width_mm < c.min_remnant_width_mm - EPS or rem.height_mm < c.min_remnant_height_mm - EPS:
                errors.append(
                    f"Sheet #{pat.pattern_index}: remnant {rem.width_mm}x{rem.height_mm}mm "
                    f"is below threshold {c.min_remnant_width_mm}x{c.min_remnant_height_mm}mm."
                )
            if abs(rem.area_mm2 - (rem.width_mm * rem.height_mm)) > 1.0:
                errors.append(
                    f"Sheet #{pat.pattern_index}: remnant area_mm2 ({rem.area_mm2}) != "
                    f"width*height ({rem.width_mm * rem.height_mm:.2f})."
                )
            if guillotine_ok:
                matched_rem: str | None = None
                if rem.node_id and rem.node_id in unmatched_leaves:
                    if _rect_matches(unmatched_leaves[rem.node_id], rem.x_mm, rem.y_mm, rem.width_mm, rem.height_mm):
                        matched_rem = rem.node_id
                if matched_rem is None:
                    for k, leaf in unmatched_leaves.items():
                        if _rect_matches(leaf, rem.x_mm, rem.y_mm, rem.width_mm, rem.height_mm):
                            matched_rem = k
                            break
                if matched_rem is None:
                    errors.append(
                        f"Sheet #{pat.pattern_index}: remnant at ({rem.x_mm}, {rem.y_mm}, "
                        f"{rem.width_mm}x{rem.height_mm}) does not match any physical guillotine offcut."
                    )
                else:
                    leaf_rect = unmatched_leaves.pop(matched_rem)
                    verified_remnant_area += leaf_rect.w * leaf_rect.h

        # Independently recalculate used area, remnant area, scrap waste, waste%, and efficiency%
        sheet_area = stock.width_mm * stock.height_mm
        recalc_used = verified_piece_area if guillotine_ok else sum(p.width_mm * p.height_mm for p in pat.pieces)
        recalc_rem = verified_remnant_area if guillotine_ok else sum(r.width_mm * r.height_mm for r in pat.remnants)
        recalc_scrap = max(0.0, sheet_area - recalc_used - recalc_rem)
        recalc_waste_pct = round((recalc_scrap / sheet_area) * 100.0, 2) if sheet_area > 0 else 0.0
        recalc_eff_pct = round(((recalc_used + recalc_rem) / sheet_area) * 100.0, 2) if sheet_area > 0 else 0.0

        if abs(pat.used_area_mm2 - recalc_used) > 1.0:
            errors.append(
                f"Sheet #{pat.pattern_index}: used_area_mm2 ({pat.used_area_mm2}) != "
                f"recalculated piece area ({recalc_used:.2f})."
            )
        if abs(pat.reusable_remnant_area_mm2 - recalc_rem) > 1.0:
            errors.append(
                f"Sheet #{pat.pattern_index}: reusable_remnant_area_mm2 ({pat.reusable_remnant_area_mm2}) != "
                f"recalculated remnant area ({recalc_rem:.2f})."
            )
        if abs(pat.scrap_waste_area_mm2 - recalc_scrap) > 1.0:
            errors.append(
                f"Sheet #{pat.pattern_index}: scrap_waste_area_mm2 ({pat.scrap_waste_area_mm2}) != "
                f"recalculated scrap area ({recalc_scrap:.2f})."
            )
        if abs(pat.waste_percent - recalc_waste_pct) > 0.05:
            errors.append(
                f"Sheet #{pat.pattern_index}: waste_percent ({pat.waste_percent}) != "
                f"recalculated ({recalc_waste_pct})."
            )
        if abs(pat.efficiency_percent - recalc_eff_pct) > 0.05:
            errors.append(
                f"Sheet #{pat.pattern_index}: efficiency_percent ({pat.efficiency_percent}) != "
                f"recalculated ({recalc_eff_pct})."
            )

    for s_id, used in stock_usage.items():
        if used > stock_map[s_id].quantity:
            errors.append(
                f"Stock '{s_id}' over-allocated: used {used} > available {stock_map[s_id].quantity}."
            )

    for o_id, got in order_fulfilled.items():
        needed = order_map[o_id].quantity
        unfulfilled = unfulfilled_map.get(o_id, 0)
        if got > needed:
            errors.append(f"Order '{o_id}' over-fulfilled: got {got} > requested {needed}.")
        elif got + unfulfilled != needed:
            errors.append(
                f"Order '{o_id}' demand accounting mismatch: fulfilled ({got}) + "
                f"unfulfilled ({unfulfilled}) != requested ({needed})."
            )

    return SanityCheckResult(passed=len(errors) == 0, errors=errors)
