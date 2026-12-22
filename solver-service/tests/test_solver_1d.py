import pytest

from app.models.common import OptimizationMode, SolveStatus
from app.models.slitting_1d import (
    MachineConstraints1D,
    OrderItem1D,
    Solve1DRequest,
    StockRoll1D,
)
from app.solvers import solver_1d
from app.solvers.solver_1d import solve_1d_slitting


def test_1d_bopp_roll_slitting_optimal_and_sanity_passed() -> None:
    req = Solve1DRequest(
        stocks=[
            StockRoll1D(id="ROLL-1600", width_mm=1600, length_m=2000, quantity=20, unit_cost=450.0),
        ],
        orders=[
            OrderItem1D(id="ORD-1", label="450mm Film", width_mm=450, quantity=6),
            OrderItem1D(id="ORD-2", label="360mm Film", width_mm=360, quantity=8),
            OrderItem1D(id="ORD-3", label="240mm Film", width_mm=240, quantity=10),
        ],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=15,
            edge_trim_right_mm=15,
            kerf_mm=2,
            max_knives=7,
            edge_trims_count_toward_max_knives=True,
            min_remnant_width_mm=300,
        ),
        optimization_mode=OptimizationMode.MIN_WASTE,
    )

    res = solve_1d_slitting(req)

    assert res.status in (SolveStatus.OPTIMAL, SolveStatus.FEASIBLE)
    assert res.sanity_check.passed, f"Sanity check errors: {res.sanity_check.errors}"
    assert res.unfulfilled_orders == []
    assert res.baseline_comparison.comparable is True
    assert res.total_rolls_used <= res.baseline_comparison.baseline_stock_used
    assert res.total_waste_percent <= res.baseline_comparison.baseline_waste_percent
    assert res.total_cost <= res.baseline_comparison.baseline_total_cost
    assert all(p.knives_used <= 7 for p in res.patterns)


def test_1d_pattern_fitting_width_but_exceeding_max_knives_is_rejected() -> None:
    # Usable width = 1000mm. Five 200mm strips fit width-wise (5*200=1000),
    # but max_knives=4 with left+right trim counted allows at most 3 strips (1+2+1=4 knives)
    # when not separating a remnant, or 2 strips + separated remnant (1+1+1+1=4 knives).
    req = Solve1DRequest(
        stocks=[StockRoll1D(id="ROLL-1020", width_mm=1020, quantity=10, unit_cost=200.0)],
        orders=[OrderItem1D(id="ORD-200", width_mm=200, quantity=6)],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=10,
            edge_trim_right_mm=10,
            kerf_mm=0,
            max_knives=4,
            edge_trims_count_toward_max_knives=True,
            min_remnant_width_mm=0,
        ),
    )

    res = solve_1d_slitting(req)
    assert res.status == SolveStatus.OPTIMAL
    assert res.sanity_check.passed
    assert all(p.knives_used <= 4 for p in res.patterns)
    assert all(len(p.strips) <= 3 for p in res.patterns)
    assert res.total_rolls_used == 2

    # With max_knives=5 and min_remnant_width_mm=300, 3 strips + separated 400mm remnant uses 5 knives
    req_rem = req.model_copy(
        update={
            "constraints": req.constraints.model_copy(
                update={"max_knives": 5, "min_remnant_width_mm": 300}
            )
        }
    )
    res_rem = solve_1d_slitting(req_rem)
    assert res_rem.status == SolveStatus.OPTIMAL
    assert res_rem.sanity_check.passed
    assert res_rem.total_rolls_used == 2
    assert len(res_rem.remnants_generated) == 2
    assert res_rem.total_reusable_remnant_mm == pytest.approx(800.0, abs=0.1)
    assert res_rem.total_scrap_waste_mm == pytest.approx(40.0, abs=0.1)
    assert res_rem.total_waste_percent == pytest.approx((40.0 / 2040.0) * 100.0, abs=0.1)


def test_1d_kerf_exact_boundary_50mm_vs_49mm_on_100mm() -> None:
    # Two 50mm strips on 100mm with 2mm kerf -> 50 + 2 + 50 = 102 > 100 -> needs 2 rolls (or partial on 1 roll)
    req_50 = Solve1DRequest(
        stocks=[StockRoll1D(id="R100", width_mm=100, quantity=1, unit_cost=100.0)],
        orders=[OrderItem1D(id="W50", width_mm=50, quantity=2)],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=0, edge_trim_right_mm=0, kerf_mm=2, max_knives=4, min_remnant_width_mm=0
        ),
    )
    res_50 = solve_1d_slitting(req_50)
    assert res_50.status == SolveStatus.PARTIAL
    assert res_50.sanity_check.passed
    assert len(res_50.unfulfilled_orders) == 1
    assert res_50.unfulfilled_orders[0].unfulfilled_quantity == 1

    # Two 49mm strips on 100mm with 2mm kerf -> 49 + 2 + 49 = 100 <= 100 -> fits on 1 roll!
    req_49 = Solve1DRequest(
        stocks=[StockRoll1D(id="R100", width_mm=100, quantity=1, unit_cost=100.0)],
        orders=[OrderItem1D(id="W49", width_mm=49, quantity=2)],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=0, edge_trim_right_mm=0, kerf_mm=2, max_knives=4, min_remnant_width_mm=0
        ),
    )
    res_49 = solve_1d_slitting(req_49)
    assert res_49.status == SolveStatus.OPTIMAL
    assert res_49.sanity_check.passed
    assert res_49.unfulfilled_orders == []
    assert res_49.total_rolls_used == 1


def test_1d_prioritizes_remnant_stock_first() -> None:
    req = Solve1DRequest(
        stocks=[
            StockRoll1D(id="MAIN-1500", width_mm=1500, quantity=5, unit_cost=300.0, is_remnant=False),
            StockRoll1D(id="REM-620", width_mm=620, quantity=2, unit_cost=80.0, is_remnant=True),
        ],
        orders=[OrderItem1D(id="ORD-300", width_mm=300, quantity=4)],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=10, edge_trim_right_mm=10, kerf_mm=0, max_knives=6, min_remnant_width_mm=250
        ),
    )

    res = solve_1d_slitting(req)
    assert res.status == SolveStatus.OPTIMAL
    assert res.sanity_check.passed
    used_stock_ids = {p.stock_id for p in res.patterns}
    assert "REM-620" in used_stock_ids
    assert res.total_cost == pytest.approx(160.0, abs=0.01)


def test_1d_min_setups_mode_reduces_or_matches_setups() -> None:
    base_kwargs = dict(
        stocks=[StockRoll1D(id="R-1400", width_mm=1400, quantity=25, unit_cost=300.0)],
        orders=[
            OrderItem1D(id="A", width_mm=420, quantity=8),
            OrderItem1D(id="B", width_mm=330, quantity=8),
            OrderItem1D(id="C", width_mm=280, quantity=8),
            OrderItem1D(id="D", width_mm=210, quantity=8),
        ],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=10, edge_trim_right_mm=10, kerf_mm=1, max_knives=8, min_remnant_width_mm=300
        ),
    )

    res_waste = solve_1d_slitting(
        Solve1DRequest(**base_kwargs, optimization_mode=OptimizationMode.MIN_WASTE)
    )
    res_setups = solve_1d_slitting(
        Solve1DRequest(**base_kwargs, optimization_mode=OptimizationMode.MIN_SETUPS)
    )

    assert res_waste.sanity_check.passed
    assert res_setups.sanity_check.passed
    assert res_setups.unique_setups <= res_waste.unique_setups


def test_1d_proven_infeasible_when_order_exceeds_usable_width() -> None:
    req = Solve1DRequest(
        stocks=[StockRoll1D(id="R-1000", width_mm=1000, quantity=5, unit_cost=100.0)],
        orders=[OrderItem1D(id="TOO-WIDE", width_mm=990, quantity=1)],
        constraints=MachineConstraints1D(edge_trim_left_mm=10, edge_trim_right_mm=10),
    )
    res = solve_1d_slitting(req)
    assert res.status == SolveStatus.INFEASIBLE
    assert len(res.unfulfilled_orders) == 1
    assert res.unfulfilled_orders[0].unfulfilled_quantity == 1
    assert res.baseline_comparison.comparable is False


def test_1d_insufficient_stock_reports_partial_and_unfulfilled() -> None:
    req = Solve1DRequest(
        stocks=[StockRoll1D(id="R-1000", width_mm=1000, quantity=1, unit_cost=200.0)],
        orders=[OrderItem1D(id="O-300", width_mm=300, quantity=5)],
        constraints=MachineConstraints1D(edge_trim_left_mm=10, edge_trim_right_mm=10, max_knives=6),
    )
    res = solve_1d_slitting(req)
    assert res.status == SolveStatus.PARTIAL
    assert res.sanity_check.passed
    assert len(res.unfulfilled_orders) == 1
    assert res.unfulfilled_orders[0].fulfilled_quantity == 3
    assert res.unfulfilled_orders[0].unfulfilled_quantity == 2


def test_1d_timeout_no_solution_reported_distinctly(monkeypatch) -> None:
    # Simulate immediate clock expiry after start_time so time budget runs out before solving
    calls = {"n": 0}

    def fake_perf_counter() -> float:
        calls["n"] += 1
        return 0.0 if calls["n"] == 1 else 100.0

    monkeypatch.setattr(solver_1d.time, "perf_counter", fake_perf_counter)

    req = Solve1DRequest(
        stocks=[StockRoll1D(id="R-1000", width_mm=1000, quantity=5)],
        orders=[OrderItem1D(id="O-300", width_mm=300, quantity=4)],
        max_solve_seconds=0.5,
    )
    res = solve_1d_slitting(req)
    assert res.status == SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT
    assert res.time_limit_reached is True
    assert res.patterns == []
