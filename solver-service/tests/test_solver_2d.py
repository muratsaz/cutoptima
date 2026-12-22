import pytest

from app.models.common import OptimizationMode, SolveStatus
from app.models.cutting_2d import (
    MachineConstraints2D,
    OrderItem2D,
    Solve2DRequest,
    StockSheet2D,
)
from app.solvers import solver_2d
from app.solvers.solver_2d import solve_2d_cutting


def test_2d_mdf_guillotine_with_kerf_cut_steps_and_sanity_passed() -> None:
    req = Solve2DRequest(
        stocks=[
            StockSheet2D(id="MDF-2800x2100", width_mm=2800, height_mm=2100, quantity=10, unit_cost=1200.0)
        ],
        orders=[
            OrderItem2D(id="SIDE", label="Cabinet Side", width_mm=720, height_mm=560, quantity=6, allow_rotation=True),
            OrderItem2D(id="SHELF", label="Shelf", width_mm=800, height_mm=400, quantity=6, allow_rotation=True),
            OrderItem2D(id="DOOR", label="Door Panel", width_mm=600, height_mm=900, quantity=4, allow_rotation=True),
        ],
        constraints=MachineConstraints2D(
            kerf_mm=4.0,
            edge_trim_mm=10.0,
            min_remnant_width_mm=300.0,
            min_remnant_height_mm=300.0,
        ),
        optimization_mode=OptimizationMode.MIN_WASTE,
    )

    res = solve_2d_cutting(req)

    assert res.status == SolveStatus.FEASIBLE
    assert res.sanity_check.passed, f"Sanity check errors: {res.sanity_check.errors}"
    assert res.unfulfilled_orders == []
    assert len(res.strategies_evaluated) >= 4
    assert all(len(p.cut_steps) > 0 for p in res.patterns)
    assert res.baseline_comparison.comparable is True
    assert res.total_sheets_used <= res.baseline_comparison.baseline_stock_used


def test_2d_kerf_exact_boundary_50mm_fails_and_49mm_fits_on_100mm() -> None:
    # Two 50x50 pieces on a 100x50 sheet with 2mm kerf -> 50 + 2 + 50 = 102 > 100 -> cannot both fit!
    req_50 = Solve2DRequest(
        stocks=[StockSheet2D(id="S100x50", width_mm=100, height_mm=50, quantity=1, unit_cost=50.0)],
        orders=[OrderItem2D(id="P50", width_mm=50, height_mm=50, quantity=2, allow_rotation=True)],
        constraints=MachineConstraints2D(
            kerf_mm=2.0, edge_trim_mm=0.0, min_remnant_width_mm=0.0, min_remnant_height_mm=0.0
        ),
    )
    res_50 = solve_2d_cutting(req_50)
    assert res_50.status == SolveStatus.PARTIAL
    assert res_50.sanity_check.passed
    assert len(res_50.unfulfilled_orders) == 1
    assert res_50.unfulfilled_orders[0].fulfilled_quantity == 1
    assert res_50.unfulfilled_orders[0].unfulfilled_quantity == 1

    # Two 49x50 pieces on a 100x50 sheet with 2mm kerf -> 49 + 2 + 49 = 100 <= 100 -> fits on 1 sheet!
    req_49 = Solve2DRequest(
        stocks=[StockSheet2D(id="S100x50", width_mm=100, height_mm=50, quantity=1, unit_cost=50.0)],
        orders=[OrderItem2D(id="P49", width_mm=49, height_mm=50, quantity=2, allow_rotation=False)],
        constraints=MachineConstraints2D(
            kerf_mm=2.0, edge_trim_mm=0.0, min_remnant_width_mm=0.0, min_remnant_height_mm=0.0
        ),
    )
    res_49 = solve_2d_cutting(req_49)
    assert res_49.status == SolveStatus.FEASIBLE
    assert res_49.sanity_check.passed, f"Sanity check errors: {res_49.sanity_check.errors}"
    assert res_49.unfulfilled_orders == []
    assert res_49.total_sheets_used == 1
    assert len(res_49.patterns[0].cut_steps) == 1


def test_2d_grain_direction_lock_mixed_rotation_on_same_sheet() -> None:
    # Sheet is 1200 x 800.
    # LOCKED is 500 x 700 (allow_rotation=False -> MUST stay 500x700).
    # FREE is 750 x 300 (allow_rotation=True -> MUST rotate to 300x750 to fit beside LOCKED on 1 sheet!).
    req = Solve2DRequest(
        stocks=[
            StockSheet2D(id="WOOD-1200x800", width_mm=1200, height_mm=800, quantity=1, unit_cost=500.0)
        ],
        orders=[
            OrderItem2D(id="LOCKED", label="Grain Locked", width_mm=500, height_mm=700, quantity=1, allow_rotation=False),
            OrderItem2D(id="FREE", label="Rotatable", width_mm=750, height_mm=300, quantity=2, allow_rotation=True),
        ],
        constraints=MachineConstraints2D(kerf_mm=4.0, edge_trim_mm=0.0),
    )

    res = solve_2d_cutting(req)
    assert res.status == SolveStatus.FEASIBLE
    assert res.sanity_check.passed, f"Sanity check errors: {res.sanity_check.errors}"
    assert res.total_sheets_used == 1

    pieces = res.patterns[0].pieces
    locked_pieces = [p for p in pieces if p.order_item_id == "LOCKED"]
    free_pieces = [p for p in pieces if p.order_item_id == "FREE"]
    assert len(locked_pieces) == 1
    assert locked_pieces[0].rotated is False
    assert locked_pieces[0].width_mm == pytest.approx(500.0, abs=0.1)
    assert locked_pieces[0].height_mm == pytest.approx(700.0, abs=0.1)
    assert len(free_pieces) == 2
    assert all(p.rotated is True for p in free_pieces)


def test_2d_grain_lock_proven_infeasible_when_no_sheet_fits() -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S1", width_mm=1000, height_mm=600, quantity=2, unit_cost=100.0)],
        orders=[OrderItem2D(id="P1", width_mm=500, height_mm=800, quantity=1, allow_rotation=False)],
        constraints=MachineConstraints2D(kerf_mm=4.0),
    )
    res = solve_2d_cutting(req)
    assert res.status == SolveStatus.INFEASIBLE
    assert len(res.unfulfilled_orders) == 1
    assert res.unfulfilled_orders[0].unfulfilled_quantity == 1


def test_2d_remnant_stock_priority_and_reusable_remnant_excluded_from_scrap() -> None:
    req = Solve2DRequest(
        stocks=[
            StockSheet2D(id="SHEET-2000x1000", width_mm=2000, height_mm=1000, quantity=2, unit_cost=500.0),
        ],
        orders=[OrderItem2D(id="PART", width_mm=800, height_mm=900, quantity=1, allow_rotation=False)],
        constraints=MachineConstraints2D(
            kerf_mm=4.0,
            edge_trim_mm=0.0,
            min_remnant_width_mm=300.0,
            min_remnant_height_mm=300.0,
        ),
    )

    res = solve_2d_cutting(req)
    assert res.status == SolveStatus.FEASIBLE
    assert res.sanity_check.passed
    assert len(res.remnants_generated) >= 1
    pat = res.patterns[0]
    sheet_area = 2000.0 * 1000.0
    # Reusable remnant must be reported separately and excluded from scrap waste!
    assert pat.reusable_remnant_area_mm2 > 0
    assert pat.scrap_waste_area_mm2 == pytest.approx(
        sheet_area - pat.used_area_mm2 - pat.reusable_remnant_area_mm2, abs=1.0
    )
    assert res.total_reusable_remnant_area_mm2 == pytest.approx(pat.reusable_remnant_area_mm2, abs=1.0)
    assert res.total_waste_percent == pytest.approx(
        (pat.scrap_waste_area_mm2 / sheet_area) * 100.0, abs=0.05
    )


def test_2d_insufficient_stock_reports_partial_and_unfulfilled() -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S1", width_mm=1000, height_mm=1000, quantity=1, unit_cost=300.0)],
        orders=[OrderItem2D(id="P1", width_mm=600, height_mm=600, quantity=3, allow_rotation=True)],
        constraints=MachineConstraints2D(kerf_mm=4.0, edge_trim_mm=0.0),
    )
    res = solve_2d_cutting(req)
    assert res.status == SolveStatus.PARTIAL
    assert res.sanity_check.passed
    assert len(res.unfulfilled_orders) == 1
    assert res.unfulfilled_orders[0].fulfilled_quantity == 1
    assert res.unfulfilled_orders[0].unfulfilled_quantity == 2


def test_2d_timeout_distinguishes_found_vs_not_found(monkeypatch) -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S1", width_mm=1000, height_mm=1000, quantity=2, unit_cost=200.0)],
        orders=[OrderItem2D(id="P1", width_mm=400, height_mm=400, quantity=2, allow_rotation=True)],
        max_solve_seconds=0.5,
    )

    # Case A: Timeout expires BEFORE any strategy completes -> NO_SOLUTION_WITHIN_TIME_LIMIT
    calls_a = {"n": 0}

    def clock_immediate_timeout() -> float:
        calls_a["n"] += 1
        return 0.0 if calls_a["n"] == 1 else 100.0

    monkeypatch.setattr(solver_2d.time, "perf_counter", clock_immediate_timeout)
    res_none = solve_2d_cutting(req)
    assert res_none.status == SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT
    assert res_none.time_limit_reached is True
    assert res_none.patterns == []

    # Case B: First strategy finishes & validates, then clock expires -> FEASIBLE with time_limit_reached=True
    clock_b = {"now": 0.0}
    orig_val = solver_2d.validate_2d_solution

    def expire_after_first_val(r, pats, unful=None, *, deadline=None):
        res = orig_val(r, pats, unful, deadline=deadline)
        clock_b["now"] = 100.0
        return res

    monkeypatch.setattr(solver_2d.time, "perf_counter", lambda: clock_b["now"])
    monkeypatch.setattr(solver_2d, "validate_2d_solution", expire_after_first_val)
    res_found = solve_2d_cutting(req)
    assert res_found.status == SolveStatus.FEASIBLE
    assert res_found.time_limit_reached is True
    assert res_found.sanity_check.passed
    assert len(res_found.patterns) == 1
