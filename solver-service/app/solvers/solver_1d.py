from __future__ import annotations

import time
from dataclasses import dataclass

from ortools.sat.python import cp_model

from app.models.common import (
    BaselineComparison,
    OptimizationMode,
    SanityCheckResult,
    SolveStatus,
    UnfulfilledOrder,
)
from app.models.slitting_1d import (
    CuttingPattern1D,
    MachineConstraints1D,
    OrderItem1D,
    Remnant1D,
    Solve1DRequest,
    Solve1DResponse,
    StockRoll1D,
    StripCut1D,
)
from app.validators.sanity_check import LENGTH_EPS, count_1d_knives, validate_1d_solution

SCALE = 1000  # 0.001 mm (micrometer) integer precision
DEFAULT_MAX_PATTERNS_PER_STOCK = 1500
DEFAULT_MAX_DFS_NODES = 40000


def _to_int(val_mm: float) -> int:
    return int(round(val_mm * SCALE))


def _from_int(val_scaled: int) -> float:
    return round(val_scaled / SCALE, 4)


def _length_matches(stock: StockRoll1D, order: OrderItem1D) -> bool:
    if order.required_length_m is None:
        return True
    return abs(stock.length_m - order.required_length_m) <= LENGTH_EPS


def _objective_priority_text(mode: OptimizationMode) -> str:
    if mode == OptimizationMode.MIN_WASTE:
        return (
            "1) Maximize demand fulfillment (minimize unfulfilled units), "
            "2) Minimize scrap waste & material cost (with remnant stock reuse bonus), "
            "3) Tie-break by minimizing unique physical knife setups."
        )
    if mode == OptimizationMode.MIN_SETUPS:
        return (
            "1) Maximize demand fulfillment (minimize unfulfilled units), "
            "2) Minimize unique physical knife setups (knife changes), "
            "3) Minimize scrap waste & material cost."
        )
    return (
        "1) Maximize demand fulfillment (minimize unfulfilled units), "
        "2) Balanced trade-off between scrap waste/material cost and unique physical knife setups."
    )


def _compute_physical_knife_positions_scaled(
    stock_w: int,
    trim_l: int,
    trim_r: int,
    kerf: int,
    strip_widths_desc: list[int],
    separate_remnant: bool,
) -> tuple[int, ...]:
    """
    Computes exact physical knife positions (in scaled mm) for a roll pattern.
    - Left trim knife at `trim_l` if trim_l > 0.
    - Interior slitting knives at `cursor + kerf // 2` between adjacent strips.
    - After last strip:
        * If leftover > 0: separating knife at `cursor + kerf // 2`.
          And if separate_remnant and trim_r > 0: right trim knife at `stock_w - trim_r`.
        * If leftover == 0 and trim_r > 0: right trim knife at `stock_w - trim_r`.
    """
    usable_end = stock_w - trim_r
    knives: list[int] = []
    cursor = trim_l
    if trim_l > 0:
        knives.append(cursor)

    for i, w in enumerate(strip_widths_desc):
        cursor += w
        if i < len(strip_widths_desc) - 1:
            knives.append(cursor + kerf // 2)
            cursor += kerf

    has_leftover = (usable_end - cursor) > 0
    if has_leftover:
        knives.append(cursor + kerf // 2)
        if separate_remnant and trim_r > 0:
            knives.append(usable_end)
    elif trim_r > 0:
        knives.append(usable_end)

    return tuple(sorted(knives))


@dataclass(frozen=True)
class _CandidatePattern:
    stock_idx: int
    counts: tuple[int, ...]
    used_width_scaled: int
    kerf_loss_scaled: int
    physical_remnant_scaled: int
    separate_remnant: bool
    scrap_waste_scaled: int
    knives_used: int
    physical_setup_key: tuple[int, tuple[int, ...]]  # (stock_w_scaled, knife_positions_scaled)


def _generate_patterns_for_stock(
    stock_idx: int,
    stock: StockRoll1D,
    orders: list[OrderItem1D],
    constraints: MachineConstraints1D,
    deadline: float,
    max_patterns: int = DEFAULT_MAX_PATTERNS_PER_STOCK,
    max_nodes: int = DEFAULT_MAX_DFS_NODES,
) -> tuple[list[_CandidatePattern], bool]:
    trim_l = _to_int(constraints.edge_trim_left_mm)
    trim_r = _to_int(constraints.edge_trim_right_mm)
    kerf = _to_int(constraints.kerf_mm)
    min_remnant = _to_int(constraints.min_remnant_width_mm)
    stock_w = _to_int(stock.width_mm)
    usable_w = stock_w - trim_l - trim_r

    if usable_w <= 0:
        return [], False

    has_left_trim = trim_l > 0
    has_right_trim = trim_r > 0
    edge_trims_count = constraints.edge_trims_count_toward_max_knives
    n_orders = len(orders)
    order_widths = [_to_int(o.width_mm) for o in orders]
    order_demands = [o.quantity for o in orders]
    eligible = [_length_matches(stock, o) for o in orders]

    eligible_indices = [i for i in range(n_orders) if eligible[i] and order_widths[i] <= usable_w]
    if not eligible_indices:
        return [], False

    sorted_indices = sorted(eligible_indices, key=lambda i: order_widths[i], reverse=True)
    min_order_w = min(order_widths[i] for i in sorted_indices)

    patterns_map: dict[tuple[int, ...], _CandidatePattern] = {}
    truncated = False

    def register_pattern(counts_list: list[int]) -> bool:
        total_strips = sum(counts_list)
        if total_strips == 0:
            return False
        used_w = sum(counts_list[i] * order_widths[i] for i in range(n_orders))
        kerf_loss = (total_strips - 1) * kerf
        occupied = used_w + kerf_loss
        if occupied > usable_w:
            return False

        raw_leftover = usable_w - occupied
        has_leftover = raw_leftover > 0

        # Physical remnant width deducts the separating knife's kerf!
        physical_rem_w = max(0, raw_leftover - kerf) if has_leftover else 0
        can_form_remnant = (
            has_leftover and min_remnant > 0 and physical_rem_w >= min_remnant
        )

        # Check knife count with remnant separation first, then without remnant separation
        separate_remnant = False
        knives_used = 0
        if can_form_remnant:
            k_with_rem = count_1d_knives(
                total_strips, has_left_trim, has_right_trim, has_leftover, True, edge_trims_count
            )
            if k_with_rem <= constraints.max_knives:
                separate_remnant = True
                knives_used = k_with_rem

        if not separate_remnant:
            k_no_rem = count_1d_knives(
                total_strips, has_left_trim, has_right_trim, has_leftover, False, edge_trims_count
            )
            if k_no_rem > constraints.max_knives:
                return False
            knives_used = k_no_rem

        rem_w = physical_rem_w if separate_remnant else 0
        scrap_waste = stock_w - used_w - rem_w

        strip_widths_desc: list[int] = []
        for idx in range(n_orders):
            if counts_list[idx] > 0:
                strip_widths_desc.extend([order_widths[idx]] * counts_list[idx])
        strip_widths_desc.sort(reverse=True)

        knife_pos = _compute_physical_knife_positions_scaled(
            stock_w, trim_l, trim_r, kerf, strip_widths_desc, separate_remnant
        )

        key = tuple(counts_list)
        if key not in patterns_map:
            patterns_map[key] = _CandidatePattern(
                stock_idx=stock_idx,
                counts=key,
                used_width_scaled=used_w,
                kerf_loss_scaled=kerf_loss,
                physical_remnant_scaled=rem_w,
                separate_remnant=separate_remnant,
                scrap_waste_scaled=scrap_waste,
                knives_used=knives_used,
                physical_setup_key=(stock_w, knife_pos),
            )
        return True

    # 1. Pure single-order patterns (count=1, max_fit, demand remainder)
    for i in sorted_indices:
        if time.perf_counter() >= deadline:
            truncated = True
            break
        w = order_widths[i]
        # Compute upper bound on strips by width + kerf in O(1)
        max_by_width = (usable_w + kerf) // (w + kerf) if (w + kerf) > 0 else 0
        max_c_upper = min(order_demands[i], max_by_width, constraints.max_knives + 2)
        max_fit = 0
        for c in range(1, max_c_upper + 1):
            occupied = c * w + (c - 1) * kerf
            if occupied > usable_w:
                break
            knives = count_1d_knives(
                c, has_left_trim, has_right_trim, (usable_w - occupied) > 0, False, edge_trims_count
            )
            if knives > constraints.max_knives:
                break
            max_fit = c
        if max_fit == 0:
            continue

        candidate_counts = {1, max_fit}
        rem = order_demands[i] % max_fit
        if rem > 0:
            candidate_counts.add(rem)
        for c in candidate_counts:
            vec = [0] * n_orders
            vec[i] = c
            register_pattern(vec)

    # 2. Bounded DFS for mixed high-utilization patterns
    current_counts = [0] * n_orders
    nodes_visited = 0
    n_elig = len(sorted_indices)

    def dfs(pos: int, remaining_w: int, strips_so_far: int) -> None:
        nonlocal nodes_visited, truncated
        if nodes_visited >= max_nodes or len(patterns_map) >= max_patterns or time.perf_counter() >= deadline:
            truncated = True
            return
        nodes_visited += 1

        if pos == n_elig:
            if strips_so_far > 0:
                register_pattern(current_counts)
            return

        idx = sorted_indices[pos]
        w = order_widths[idx]
        step = w + (kerf if strips_so_far > 0 else 0)

        if step > remaining_w:
            dfs(pos + 1, remaining_w, strips_so_far)
            return

        # Compute max_c in O(1) then refine by knife limit
        avail = remaining_w - (kerf if strips_so_far > 0 else 0)
        max_by_w = (avail + kerf) // (w + kerf) if avail >= w else 0
        max_c_upper = min(order_demands[idx], max_by_w, constraints.max_knives + 2)
        max_c = 0
        for c in range(1, max_c_upper + 1):
            added_w = c * w + (c if strips_so_far > 0 else c - 1) * kerf
            if added_w > remaining_w:
                break
            new_strips = strips_so_far + c
            knives = count_1d_knives(
                new_strips,
                has_left_trim,
                has_right_trim,
                (remaining_w - added_w) > 0,
                False,
                edge_trims_count,
            )
            if knives > constraints.max_knives:
                break
            max_c = c

        for c in range(max_c, -1, -1):
            if len(patterns_map) >= max_patterns or nodes_visited >= max_nodes or time.perf_counter() >= deadline:
                truncated = True
                break
            current_counts[idx] = c
            added_w = (c * w + (c if strips_so_far > 0 else c - 1) * kerf) if c > 0 else 0
            new_rem = remaining_w - added_w
            new_strips = strips_so_far + c

            if new_rem < min_order_w + (kerf if new_strips > 0 else 0):
                if new_strips > 0:
                    register_pattern(current_counts)
            else:
                dfs(pos + 1, new_rem, new_strips)

        current_counts[idx] = 0

    if not truncated:
        dfs(0, usable_w, 0)

    patterns = sorted(
        patterns_map.values(),
        key=lambda p: (p.scrap_waste_scaled, -p.used_width_scaled, p.knives_used),
    )
    return patterns, truncated


def _build_pattern_output(
    pattern_index: int,
    stock: StockRoll1D,
    counts: tuple[int, ...],
    repeat_count: int,
    orders: list[OrderItem1D],
    constraints: MachineConstraints1D,
) -> CuttingPattern1D:
    trim_l = _to_int(constraints.edge_trim_left_mm)
    trim_r = _to_int(constraints.edge_trim_right_mm)
    kerf = _to_int(constraints.kerf_mm)
    min_remnant = _to_int(constraints.min_remnant_width_mm)
    stock_w = _to_int(stock.width_mm)
    usable_end = stock_w - trim_r

    ordered_items: list[OrderItem1D] = []
    for idx, cnt in enumerate(counts):
        for _ in range(cnt):
            ordered_items.append(orders[idx])
    ordered_items.sort(key=lambda o: (-o.width_mm, o.id))

    strips: list[StripCut1D] = []
    cursor = trim_l
    for i, item in enumerate(ordered_items):
        w_s = _to_int(item.width_mm)
        x_start = cursor
        x_end = cursor + w_s
        strips.append(
            StripCut1D(
                order_item_id=item.id,
                label=item.label or item.id,
                width_mm=_from_int(w_s),
                x_start_mm=_from_int(x_start),
                x_end_mm=_from_int(x_end),
            )
        )
        cursor = x_end
        if i < len(ordered_items) - 1:
            cursor += kerf

    used_w_s = sum(_to_int(s.width_mm) for s in strips)
    raw_leftover_s = max(0, usable_end - cursor)
    has_leftover = raw_leftover_s > 0
    kerf_loss_s = (max(0, len(strips) - 1) + (1 if has_leftover else 0)) * kerf
    physical_rem_s = max(0, raw_leftover_s - kerf) if has_leftover else 0

    has_l = trim_l > 0
    has_r = trim_r > 0
    can_rem = has_leftover and min_remnant > 0 and physical_rem_s >= min_remnant
    separate_remnant = False
    if can_rem:
        k_with_rem = count_1d_knives(
            len(strips), has_l, has_r, has_leftover, True, constraints.edge_trims_count_toward_max_knives
        )
        if k_with_rem <= constraints.max_knives:
            separate_remnant = True

    knives_used = count_1d_knives(
        len(strips), has_l, has_r, has_leftover, separate_remnant, constraints.edge_trims_count_toward_max_knives
    )
    knife_pos_s = _compute_physical_knife_positions_scaled(
        stock_w, trim_l, trim_r, kerf, [_to_int(o.width_mm) for o in ordered_items], separate_remnant
    )
    knife_positions = [_from_int(kp) for kp in knife_pos_s]

    remnant: Remnant1D | None = None
    rem_w_s = 0
    if separate_remnant:
        rem_w_s = physical_rem_s
        remnant = Remnant1D(
            width_mm=_from_int(rem_w_s),
            x_start_mm=_from_int(cursor + kerf),
            x_end_mm=_from_int(usable_end),
            source_stock_id=stock.id,
        )

    scrap_s = max(0, stock_w - used_w_s - rem_w_s)
    used_w_mm = _from_int(used_w_s)
    rem_w_mm = _from_int(rem_w_s)
    scrap_mm = _from_int(scrap_s)
    stock_w_mm = _from_int(stock_w)
    waste_percent = round((scrap_s / stock_w) * 100.0, 2)
    efficiency_percent = round(((used_w_s + rem_w_s) / stock_w) * 100.0, 2)

    sig_parts = [f"{orders[i].width_mm:g}x{c}" for i, c in enumerate(counts) if c > 0]
    signature = f"{stock.id}:{'+'.join(sig_parts)}"
    setup_key = f"{stock_w_mm:g}:" + ",".join(f"{kp:g}" for kp in knife_positions)

    return CuttingPattern1D(
        pattern_index=pattern_index,
        pattern_signature=signature,
        physical_setup_key=setup_key,
        stock_id=stock.id,
        stock_width_mm=stock_w_mm,
        stock_length_m=round(stock.length_m, 3),
        is_remnant_stock=stock.is_remnant,
        repeat_count=repeat_count,
        edge_trim_left_mm=_from_int(trim_l),
        edge_trim_right_mm=_from_int(trim_r),
        strips=strips,
        knife_positions_mm=knife_positions,
        knives_used=knives_used,
        used_width_mm=used_w_mm,
        kerf_loss_mm=_from_int(kerf_loss_s),
        remnant=remnant,
        reusable_remnant_width_mm=rem_w_mm,
        scrap_waste_mm=scrap_mm,
        waste_percent=waste_percent,
        efficiency_percent=efficiency_percent,
    )


def _solve_baseline_naive_1d(
    request: Solve1DRequest, deadline: float
) -> tuple[bool, int, dict[str, int], float, float]:
    """
    Grouped O(order_types + stock_types) naive sequential cutting under exact same constraints.
    Never expands stock/order quantities into 1M-element lists; respects `deadline`.
    Returns (completed, rolls_used, fulfilled_by_item, waste_percent, total_cost).
    """
    c = request.constraints
    trim_l = _to_int(c.edge_trim_left_mm)
    trim_r = _to_int(c.edge_trim_right_mm)
    kerf = _to_int(c.kerf_mm)
    min_rem = _to_int(c.min_remnant_width_mm)
    has_l = trim_l > 0
    has_r = trim_r > 0

    stocks_rem = [
        [s, s.quantity]
        for s in sorted(request.stocks, key=lambda st: (st.is_remnant, -st.width_mm))
    ]
    orders_rem = [[o, o.quantity] for o in request.orders]
    fulfilled_by_item: dict[str, int] = {o.id: 0 for o in request.orders}

    rolls_used = 0
    total_stock_w_s = 0
    total_scrap_s = 0
    total_cost = 0.0

    o_ptr = 0
    while o_ptr < len(orders_rem):
        if time.perf_counter() >= deadline:
            return False, rolls_used, fulfilled_by_item, 0.0, round(total_cost, 2)

        order, rem_o = orders_rem[o_ptr]
        if rem_o <= 0:
            o_ptr += 1
            continue

        w_o = _to_int(order.width_mm)

        # Find first available stock matching length and fitting at least 1 strip of `order`
        chosen_entry = None
        for entry in stocks_rem:
            s, rem_s = entry
            if rem_s <= 0 or not _length_matches(s, order):
                continue
            usable_s = _to_int(s.width_mm) - trim_l - trim_r
            if usable_s >= w_o:
                k1 = count_1d_knives(
                    1, has_l, has_r, (usable_s - w_o) > 0, False, c.edge_trims_count_toward_max_knives
                )
                if k1 <= c.max_knives:
                    chosen_entry = entry
                    break

        if chosen_entry is None:
            o_ptr += 1
            continue

        stock: StockRoll1D = chosen_entry[0]
        stock_w_s = _to_int(stock.width_mm)
        usable_s = stock_w_s - trim_l - trim_r

        # Max strips of current order fitting on one roll of `stock`
        max_by_w = (usable_s + kerf) // (w_o + kerf) if (w_o + kerf) > 0 else 0
        per_roll = 0
        for cnt in range(1, min(rem_o, max_by_w, c.max_knives + 2) + 1):
            occ = cnt * w_o + (cnt - 1) * kerf
            if occ > usable_s:
                break
            knives = count_1d_knives(
                cnt, has_l, has_r, (usable_s - occ) > 0, False, c.edge_trims_count_toward_max_knives
            )
            if knives > c.max_knives:
                break
            per_roll = cnt

        if per_roll == 0:
            o_ptr += 1
            continue

        # Fast-path batch if we can fill multiple identical full rolls of this order
        full_batches = min(chosen_entry[1], rem_o // per_roll)
        # If there's room for next order on the roll, only batch if next order wouldn't fit or we have >=1 full roll
        occ_full = per_roll * w_o + (per_roll - 1) * kerf
        rem_space = usable_s - occ_full

        # Check if the next order can pack into `rem_space` on this roll
        can_pack_next = False
        if o_ptr + 1 < len(orders_rem) and orders_rem[o_ptr + 1][1] > 0:
            nxt = orders_rem[o_ptr + 1][0]
            if _length_matches(stock, nxt) and _to_int(nxt.width_mm) + kerf <= rem_space:
                k_nxt = count_1d_knives(
                    per_roll + 1,
                    has_l,
                    has_r,
                    (rem_space - _to_int(nxt.width_mm) - kerf) > 0,
                    False,
                    c.edge_trims_count_toward_max_knives,
                )
                if k_nxt <= c.max_knives:
                    can_pack_next = True

        if full_batches >= 1 and not can_pack_next:
            # Process all `full_batches` rolls in O(1)!
            raw_left = usable_s - occ_full
            has_left = raw_left > 0
            phys_rem = max(0, raw_left - kerf) if has_left else 0
            sep_rem = False
            if has_left and min_rem > 0 and phys_rem >= min_rem:
                if (
                    count_1d_knives(
                        per_roll, has_l, has_r, True, True, c.edge_trims_count_toward_max_knives
                    )
                    <= c.max_knives
                ):
                    sep_rem = True
            rem_w_s = phys_rem if sep_rem else 0
            scrap_one = max(0, stock_w_s - per_roll * w_o - rem_w_s)

            chosen_entry[1] -= full_batches
            orders_rem[o_ptr][1] -= full_batches * per_roll
            fulfilled_by_item[order.id] += full_batches * per_roll
            rolls_used += full_batches
            total_stock_w_s += stock_w_s * full_batches
            total_scrap_s += scrap_one * full_batches
            total_cost += stock.unit_cost * full_batches
        else:
            # Fill one roll sequentially across current + subsequent orders
            chosen_entry[1] -= 1
            used_occ = 0
            pure_w = 0
            strips = 0
            scan_ptr = o_ptr
            while scan_ptr < len(orders_rem):
                cur_o, cur_rem = orders_rem[scan_ptr]
                if cur_rem <= 0:
                    scan_ptr += 1
                    continue
                if not _length_matches(stock, cur_o):
                    break
                cw = _to_int(cur_o.width_mm)
                added = cw + (kerf if strips > 0 else 0)
                if used_occ + added <= usable_s:
                    k_cand = count_1d_knives(
                        strips + 1,
                        has_l,
                        has_r,
                        (usable_s - (used_occ + added)) > 0,
                        False,
                        c.edge_trims_count_toward_max_knives,
                    )
                    if k_cand <= c.max_knives:
                        used_occ += added
                        pure_w += cw
                        strips += 1
                        orders_rem[scan_ptr][1] -= 1
                        fulfilled_by_item[cur_o.id] += 1
                        continue
                break

            raw_left = usable_s - used_occ
            has_left = raw_left > 0
            phys_rem = max(0, raw_left - kerf) if has_left else 0
            sep_rem = False
            if has_left and min_rem > 0 and phys_rem >= min_rem:
                if (
                    count_1d_knives(
                        strips, has_l, has_r, True, True, c.edge_trims_count_toward_max_knives
                    )
                    <= c.max_knives
                ):
                    sep_rem = True
            rem_w_s = phys_rem if sep_rem else 0
            scrap_one = max(0, stock_w_s - pure_w - rem_w_s)

            rolls_used += 1
            total_stock_w_s += stock_w_s
            total_scrap_s += scrap_one
            total_cost += stock.unit_cost

    waste_pct = round((total_scrap_s / total_stock_w_s) * 100.0, 2) if total_stock_w_s > 0 else 0.0
    return True, rolls_used, fulfilled_by_item, waste_pct, round(total_cost, 2)


def _build_baseline_comparison(
    baseline_completed: bool,
    base_rolls: int,
    base_fulfilled_by_item: dict[str, int],
    base_waste_pct: float,
    base_cost: float,
    opt_rolls: int,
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
            baseline_stock_used=base_rolls,
            optimized_stock_used=opt_rolls,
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
            baseline_stock_used=base_rolls,
            optimized_stock_used=opt_rolls,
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
        baseline_stock_used=base_rolls,
        optimized_stock_used=opt_rolls,
        baseline_waste_percent=base_waste_pct,
        optimized_waste_percent=opt_waste_pct,
        waste_reduction_percent=waste_reduction,
        baseline_total_cost=base_cost,
        optimized_total_cost=opt_cost,
        cost_savings=cost_savings,
        cost_savings_percent=cost_savings_pct,
    )


def solve_1d_slitting(
    request: Solve1DRequest,
    *,
    max_patterns_per_stock: int = DEFAULT_MAX_PATTERNS_PER_STOCK,
    max_dfs_nodes: int = DEFAULT_MAX_DFS_NODES,
) -> Solve1DResponse:
    start_time = time.perf_counter()
    deadline = start_time + request.max_solve_seconds
    c = request.constraints
    priority_desc = _objective_priority_text(request.optimization_mode)
    empty_fulfilled = {o.id: 0 for o in request.orders}

    all_patterns: list[_CandidatePattern] = []
    any_truncated = False
    for s_idx, stock in enumerate(request.stocks):
        if time.perf_counter() >= deadline:
            any_truncated = True
            break
        pats, trunc = _generate_patterns_for_stock(
            s_idx,
            stock,
            request.orders,
            c,
            deadline,
            max_patterns=max_patterns_per_stock,
            max_nodes=max_dfs_nodes,
        )
        all_patterns.extend(pats)
        any_truncated = any_truncated or trunc

    def _empty_response(status: SolveStatus, reason: str, timed_out: bool) -> Solve1DResponse:
        unfulfilled = [
            UnfulfilledOrder(
                order_item_id=o.id,
                requested_quantity=o.quantity,
                fulfilled_quantity=0,
                unfulfilled_quantity=o.quantity,
            )
            for o in request.orders
        ]
        b_ok, b_rolls, b_map, b_waste, b_cost = (
            _solve_baseline_naive_1d(request, deadline)
            if not timed_out and time.perf_counter() < deadline
            else (False, 0, dict(empty_fulfilled), 0.0, 0.0)
        )
        return Solve1DResponse(
            status=status,
            status_reason=reason,
            time_limit_reached=timed_out,
            solver_name="OR-Tools CP-SAT",
            optimization_mode=request.optimization_mode,
            objective_priority=priority_desc,
            solve_time_ms=round((time.perf_counter() - start_time) * 1000.0, 2),
            total_rolls_used=0,
            unique_setups=0,
            knife_changes=0,
            total_scrap_waste_mm=0.0,
            total_reusable_remnant_mm=0.0,
            total_waste_percent=0.0,
            total_efficiency_percent=0.0,
            total_cost=0.0,
            patterns=[],
            remnants_generated=[],
            unfulfilled_orders=unfulfilled,
            baseline_comparison=_build_baseline_comparison(
                b_ok, b_rolls, b_map, b_waste, b_cost, 0, dict(empty_fulfilled), 0.0, 0.0
            ),
            sanity_check=SanityCheckResult(passed=True, errors=[]),
        )

    if not all_patterns:
        timed_out = time.perf_counter() >= deadline
        return _empty_response(
            SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT if timed_out else SolveStatus.INFEASIBLE,
            (
                "Time budget expired during pattern generation."
                if timed_out
                else "No feasible 1D cutting pattern exists for any order item under the given roll width, length, edge trims, and max_knives constraints."
            ),
            timed_out,
        )

    remaining_time = deadline - time.perf_counter()
    if remaining_time <= 0:
        return _empty_response(
            SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT,
            "Time budget expired before CP-SAT could start.",
            True,
        )

    # Build OR-Tools CP-SAT model with physical knife setup grouping
    model = cp_model.CpModel()
    n_patterns = len(all_patterns)
    n_orders = len(request.orders)

    x_vars: list[cp_model.IntVar] = []
    setup_vars: dict[tuple[int, tuple[int, ...]], cp_model.IntVar] = {}

    for p_idx, pat in enumerate(all_patterns):
        stock_qty = request.stocks[pat.stock_idx].quantity
        x = model.NewIntVar(0, stock_qty, f"x_{p_idx}")
        x_vars.append(x)

        skey = pat.physical_setup_key
        if skey not in setup_vars:
            setup_vars[skey] = model.NewBoolVar(f"setup_{len(setup_vars)}")
        model.Add(x <= stock_qty * setup_vars[skey])

    for s_idx, stock in enumerate(request.stocks):
        p_indices = [i for i, p in enumerate(all_patterns) if p.stock_idx == s_idx]
        if p_indices:
            model.Add(sum(x_vars[i] for i in p_indices) <= stock.quantity)

    unfulfilled_vars: list[cp_model.IntVar] = []
    overprod_vars: list[cp_model.IntVar] = []

    for o_idx, order in enumerate(request.orders):
        produced = sum(
            all_patterns[p_idx].counts[o_idx] * x_vars[p_idx]
            for p_idx in range(n_patterns)
            if all_patterns[p_idx].counts[o_idx] > 0
        )
        unful = model.NewIntVar(0, order.quantity, f"unful_{o_idx}")
        max_over = min(order.quantity * 5 + 100, 10_000_000)
        over = model.NewIntVar(0, max_over, f"over_{o_idx}")
        model.Add(produced + unful - over == order.quantity)
        unfulfilled_vars.append(unful)
        overprod_vars.append(over)

    avg_stock_w_scaled = max(
        1, int(sum(_to_int(s.width_mm) for s in request.stocks) / len(request.stocks))
    )
    if request.optimization_mode == OptimizationMode.MIN_WASTE:
        waste_mult = 100
        setup_penalty = max(1, int(avg_stock_w_scaled * 0.5))
    elif request.optimization_mode == OptimizationMode.MIN_SETUPS:
        waste_mult = 10
        setup_penalty = max(1, int(avg_stock_w_scaled * 40))
    else:  # BALANCED
        waste_mult = 50
        setup_penalty = max(1, int(avg_stock_w_scaled * 8))

    # Keep CP-SAT integer objective within safe 64-bit bounds even for 1M+ quantities
    scale_div = max(1, avg_stock_w_scaled // 1000)
    unfulfilled_penalty = 1_000_000
    overprod_penalty = 200_000

    objective_terms = []
    has_costs = any(s.unit_cost > 0 for s in request.stocks)
    max_unit_cost = max((s.unit_cost for s in request.stocks), default=1.0) or 1.0

    for p_idx, pat in enumerate(all_patterns):
        stock = request.stocks[pat.stock_idx]
        scrap_term = (pat.scrap_waste_scaled * waste_mult) // scale_div
        cost_component = (
            int(round((stock.unit_cost / max_unit_cost) * (avg_stock_w_scaled // scale_div) * waste_mult * 0.5))
            if has_costs
            else 0
        )
        remnant_discount = (
            int((avg_stock_w_scaled // scale_div) * waste_mult * 0.35) if stock.is_remnant else 0
        )
        roll_term = max(1, scrap_term + cost_component - remnant_discount)
        objective_terms.append(roll_term * x_vars[p_idx])

    setup_pen_scaled = max(1, setup_penalty // scale_div)
    for y_var in setup_vars.values():
        objective_terms.append(setup_pen_scaled * y_var)

    for o_idx in range(n_orders):
        objective_terms.append(unfulfilled_penalty * unfulfilled_vars[o_idx])
        objective_terms.append(overprod_penalty * overprod_vars[o_idx])

    model.Minimize(sum(objective_terms))

    solver = cp_model.CpSolver()
    solver.parameters.max_time_in_seconds = max(0.0005, deadline - time.perf_counter())
    solver.parameters.num_search_workers = 4
    status_code = solver.Solve(model)

    if status_code not in (cp_model.OPTIMAL, cp_model.FEASIBLE):
        is_infeasible = status_code == cp_model.INFEASIBLE and not any_truncated
        return _empty_response(
            SolveStatus.INFEASIBLE if is_infeasible else SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT,
            (
                "OR-Tools CP-SAT proved no feasible solution exists."
                if is_infeasible
                else f"CP-SAT reached time limit ({request.max_solve_seconds}s) without finding a feasible solution."
            ),
            not is_infeasible,
        )

    time_limit_reached = status_code == cp_model.FEASIBLE or time.perf_counter() >= deadline

    # Grouped post-processing (O(active_patterns), never expands repeat_count!)
    active_groups: list[list[object]] = []  # [stock_idx, list[int] counts, repeat_count]
    produced_totals = [0] * n_orders
    for p_idx, pat in enumerate(all_patterns):
        cnt = int(solver.Value(x_vars[p_idx]))
        if cnt > 0:
            active_groups.append([pat.stock_idx, list(pat.counts), cnt])
            for i in range(n_orders):
                produced_totals[i] += pat.counts[i] * cnt

    # Trim any overproduction by splitting at most 1 roll from an active group
    for i in range(n_orders):
        excess = produced_totals[i] - request.orders[i].quantity
        if excess <= 0:
            continue
        for grp in list(reversed(active_groups)):
            if excess == 0:
                break
            s_idx, counts, rep = grp[0], grp[1], grp[2]
            if counts[i] == 0 or rep == 0:
                continue
            # Full-roll excess removal if excess >= counts[i]
            while excess > 0 and grp[2] > 0 and grp[1][i] > 0:
                if grp[2] > 1:
                    # Peel off 1 roll to modify
                    grp[2] -= 1
                    new_counts = list(grp[1])
                    take = min(excess, new_counts[i])
                    new_counts[i] -= take
                    excess -= take
                    produced_totals[i] -= take
                    if sum(new_counts) > 0:
                        active_groups.append([s_idx, new_counts, 1])
                else:
                    take = min(excess, grp[1][i])
                    grp[1][i] -= take
                    excess -= take
                    produced_totals[i] -= take
                    if sum(grp[1]) == 0:
                        grp[2] = 0

    grouped: dict[tuple[int, tuple[int, ...]], int] = {}
    for s_idx, counts, rep in active_groups:
        if rep <= 0 or sum(counts) == 0:
            continue
        key = (int(s_idx), tuple(counts))
        grouped[key] = grouped.get(key, 0) + int(rep)

    patterns_out: list[CuttingPattern1D] = []
    remnants_generated: list[Remnant1D] = []

    total_rolls_used = 0
    total_stock_width = 0.0
    total_scrap_waste = 0.0
    total_remnant_width = 0.0
    total_useful_width = 0.0
    total_cost = 0.0

    for idx, ((s_idx, counts), repeat_count) in enumerate(
        sorted(grouped.items(), key=lambda kv: (-kv[1], kv[0][0])), start=1
    ):
        stock = request.stocks[s_idx]
        pat_out = _build_pattern_output(
            pattern_index=idx,
            stock=stock,
            counts=counts,
            repeat_count=repeat_count,
            orders=request.orders,
            constraints=c,
        )
        patterns_out.append(pat_out)

        total_rolls_used += repeat_count
        total_stock_width += stock.width_mm * repeat_count
        total_scrap_waste += pat_out.scrap_waste_mm * repeat_count
        total_remnant_width += pat_out.reusable_remnant_width_mm * repeat_count
        total_useful_width += (pat_out.used_width_mm + pat_out.reusable_remnant_width_mm) * repeat_count
        total_cost += stock.unit_cost * repeat_count

        if pat_out.remnant is not None:
            # Cap expanded remnant list if repeat_count is huge? Keep exact for normal counts, cap at 10000 for safety
            for _ in range(min(repeat_count, 10000)):
                remnants_generated.append(pat_out.remnant)

    unfulfilled_orders: list[UnfulfilledOrder] = []
    opt_fulfilled_by_item: dict[str, int] = {}
    for i, order in enumerate(request.orders):
        got = produced_totals[i]
        opt_fulfilled_by_item[order.id] = got
        if got < order.quantity:
            unfulfilled_orders.append(
                UnfulfilledOrder(
                    order_item_id=order.id,
                    requested_quantity=order.quantity,
                    fulfilled_quantity=got,
                    unfulfilled_quantity=order.quantity - got,
                )
            )

    total_waste_pct = (
        round((total_scrap_waste / total_stock_width) * 100.0, 2) if total_stock_width > 0 else 0.0
    )
    total_eff_pct = (
        round((total_useful_width / total_stock_width) * 100.0, 2) if total_stock_width > 0 else 0.0
    )
    total_cost = round(total_cost, 2)

    # Physical knife setup count (identical knife positions on same roll width = 1 setup!)
    unique_physical_setups = len({p.physical_setup_key for p in patterns_out})

    sanity = validate_1d_solution(request, patterns_out, unfulfilled_orders)

    if not sanity.passed:
        final_status = SolveStatus.INVALID
        reason = "Generated plan failed independent sanity validation."
    elif unfulfilled_orders:
        if sum(opt_fulfilled_by_item.values()) == 0:
            final_status = SolveStatus.INFEASIBLE
            reason = "No order items could be placed with available stock and constraints."
        else:
            final_status = SolveStatus.PARTIAL
            reason = "Insufficient stock or constraints prevented fulfilling all requested quantities."
    elif status_code == cp_model.FEASIBLE:
        final_status = SolveStatus.FEASIBLE
        reason = "Valid complete plan found before time limit; optimality not proven."
    elif any_truncated:
        final_status = SolveStatus.FEASIBLE
        reason = (
            "Valid complete plan optimal over generated candidates, "
            "but candidate generation was truncated (global optimality not proven)."
        )
    else:
        final_status = SolveStatus.OPTIMAL
        reason = "Proven optimal complete plan over full feasible pattern space."

    # Run naive baseline within remaining time budget; preserve valid optimized plan even if baseline times out
    if time.perf_counter() < deadline:
        b_ok, b_rolls, b_map, b_waste, b_cost = _solve_baseline_naive_1d(request, deadline)
    else:
        b_ok, b_rolls, b_map, b_waste, b_cost = False, 0, dict(empty_fulfilled), 0.0, 0.0

    baseline_cmp = _build_baseline_comparison(
        baseline_completed=b_ok,
        base_rolls=b_rolls,
        base_fulfilled_by_item=b_map,
        base_waste_pct=b_waste,
        base_cost=b_cost,
        opt_rolls=total_rolls_used,
        opt_fulfilled_by_item=opt_fulfilled_by_item,
        opt_waste_pct=total_waste_pct,
        opt_cost=total_cost,
    )

    elapsed_ms = round((time.perf_counter() - start_time) * 1000.0, 2)

    return Solve1DResponse(
        status=final_status,
        status_reason=reason,
        time_limit_reached=time_limit_reached,
        solver_name="OR-Tools CP-SAT",
        optimization_mode=request.optimization_mode,
        objective_priority=priority_desc,
        solve_time_ms=elapsed_ms,
        total_rolls_used=total_rolls_used,
        unique_setups=unique_physical_setups,
        knife_changes=max(0, unique_physical_setups - 1),
        total_scrap_waste_mm=round(total_scrap_waste, 4),
        total_reusable_remnant_mm=round(total_remnant_width, 4),
        total_waste_percent=total_waste_pct,
        total_efficiency_percent=total_eff_pct,
        total_cost=total_cost,
        patterns=patterns_out if sanity.passed else [],
        remnants_generated=remnants_generated if sanity.passed else [],
        unfulfilled_orders=unfulfilled_orders,
        baseline_comparison=baseline_cmp,
        sanity_check=sanity,
    )
