import time
from fastapi.testclient import TestClient

from app.main import app
from app.models.common import SolveStatus
from app.models.cutting_2d import (
    MachineConstraints2D,
    OrderItem2D,
    Solve2DRequest,
    StockSheet2D,
)
from app.solvers import solver_2d
from app.solvers.solver_2d import solve_2d_cutting
from app.validators import sanity_check

client = TestClient(app)


# ---------------------------------------------------------------------------
# 1. Real 1,400-piece 50ms budget API test
# ---------------------------------------------------------------------------
def test_2d_budget_1400_pieces_50ms_api() -> None:
    payload = {
        "stocks": [{"id": "S-10000x1000", "width_mm": 10000, "height_mm": 1000, "quantity": 1, "unit_cost": 1000}],
        "orders": [{"id": "P-10x10", "label": "10x10 Tile", "width_mm": 10, "height_mm": 10, "quantity": 1400, "allow_rotation": False}],
        "constraints": {"kerf_mm": 0, "edge_trim_mm": 0, "min_remnant_width_mm": 0, "min_remnant_height_mm": 0},
        "optimization_mode": "min_waste",
        "max_solve_seconds": 0.05,
    }

    # Warmup call (FastAPI / Pydantic initialization)
    warm = client.post("/api/v1/solve/2d", json=payload)
    assert warm.status_code == 200

    # Fixed timer/scheduling tolerance: +40 ms over 50 ms budget (90 ms solver, 120 ms API wall clock)
    SOLVE_TOLERANCE_MS = 90.0
    WALL_TOLERANCE_MS = 120.0

    for _ in range(3):
        t0 = time.perf_counter()
        resp = client.post("/api/v1/solve/2d", json=payload)
        wall_ms = (time.perf_counter() - t0) * 1000.0

        assert resp.status_code == 200
        data = resp.json()
        assert data["solve_time_ms"] <= SOLVE_TOLERANCE_MS, (
            f"solve_time_ms={data['solve_time_ms']}ms exceeded {SOLVE_TOLERANCE_MS}ms"
        )
        assert wall_ms <= WALL_TOLERANCE_MS, (
            f"API wall clock {wall_ms:.2f}ms exceeded {WALL_TOLERANCE_MS}ms"
        )

        # Status & plan consistency with sanity_check
        assert data["sanity_check"]["passed"] is True
        if data["status"] == "NO_SOLUTION_WITHIN_TIME_LIMIT":
            assert data["time_limit_reached"] is True
            assert data["patterns"] == []
        elif data["status"] == "FEASIBLE":
            assert len(data["patterns"]) == 1
            assert data["unfulfilled_orders"] == []
        elif data["status"] == "PARTIAL":
            assert len(data["patterns"]) >= 1
            assert len(data["unfulfilled_orders"]) >= 1
        else:
            raise AssertionError(f"Unexpected status: {data['status']}")


# ---------------------------------------------------------------------------
# 2. Preserves validated complete & partial plan without re-validating
# ---------------------------------------------------------------------------
def test_2d_budget_preserves_validated_complete_and_partial_plan_no_revalidation(monkeypatch) -> None:
    orig_validate = solver_2d.validate_2d_solution

    for case_name, order_qty, expected_status in [
        ("complete", 2, SolveStatus.FEASIBLE),
        ("partial", 4, SolveStatus.PARTIAL),
    ]:
        req = Solve2DRequest(
            stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=1, unit_cost=100)],
            orders=[OrderItem2D(id="P60", width_mm=60, height_mm=45, quantity=order_qty, allow_rotation=False)],
            constraints=MachineConstraints2D(kerf_mm=2, edge_trim_mm=0, min_remnant_width_mm=20, min_remnant_height_mm=20),
            max_solve_seconds=0.05,
        )

        clock = {"now": 0.0}
        val_calls = {"count": 0}

        def fake_clock() -> float:
            return clock["now"]

        def spy_validate(r, pats, unful=None, *, deadline=None):
            val_calls["count"] += 1
            res = orig_validate(r, pats, unful, deadline=deadline)
            # After 1st candidate is fully validated, expire the clock during 2nd candidate!
            if val_calls["count"] == 1:
                clock["now"] = 10.0
            return res

        monkeypatch.setattr(solver_2d.time, "perf_counter", fake_clock)
        monkeypatch.setattr(sanity_check.time, "perf_counter", fake_clock)
        monkeypatch.setattr(solver_2d, "validate_2d_solution", spy_validate)

        res = solve_2d_cutting(req)

        assert res.status == expected_status, f"[{case_name}] expected {expected_status}, got {res.status}"
        assert res.time_limit_reached is True
        assert res.sanity_check.passed is True
        assert len(res.patterns) == 1
        # Must NOT re-validate the winning plan when building the response!
        assert val_calls["count"] == 1, f"[{case_name}] expected 1 validation call, got {val_calls['count']}"
        # Baseline could not run after timeout -> savings omitted
        assert res.baseline_comparison.comparable is False
        assert res.baseline_comparison.waste_reduction_percent is None
        assert res.baseline_comparison.cost_savings is None


# ---------------------------------------------------------------------------
# 3. Interrupted validation of 1st candidate -> NO_SOLUTION_WITHIN_TIME_LIMIT
# ---------------------------------------------------------------------------
def test_2d_budget_interrupted_first_validation_returns_timeout_empty(monkeypatch) -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=1, unit_cost=100)],
        orders=[OrderItem2D(id="P40", width_mm=40, height_mm=40, quantity=2, allow_rotation=False)],
        constraints=MachineConstraints2D(kerf_mm=2, edge_trim_mm=0),
        max_solve_seconds=0.05,
    )

    clock = {"now": 0.0}
    orig_validate = solver_2d.validate_2d_solution

    def fake_clock() -> float:
        return clock["now"]

    def expire_during_validation(r, pats, unful=None, *, deadline=None):
        # Expire clock right when validation begins so validation is interrupted mid-flight
        clock["now"] = 10.0
        return orig_validate(r, pats, unful, deadline=deadline)

    monkeypatch.setattr(solver_2d.time, "perf_counter", fake_clock)
    monkeypatch.setattr(sanity_check.time, "perf_counter", fake_clock)
    monkeypatch.setattr(solver_2d, "validate_2d_solution", expire_during_validation)

    res = solve_2d_cutting(req)

    assert res.status == SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT
    assert res.time_limit_reached is True
    assert res.patterns == []
    assert res.total_sheets_used == 0
    assert res.baseline_comparison.comparable is False


# ---------------------------------------------------------------------------
# 4. Uninterruptible rectpack call does not block response past deadline
# ---------------------------------------------------------------------------
def test_2d_budget_uninterruptible_rectpack_does_not_block_past_deadline(monkeypatch) -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=1, unit_cost=100)],
        orders=[OrderItem2D(id="P40", width_mm=40, height_mm=40, quantity=2, allow_rotation=True)],
        constraints=MachineConstraints2D(kerf_mm=2, edge_trim_mm=0),
        max_solve_seconds=0.06,  # 60 ms total budget
    )

    # Simulate an uninterruptible rectpack call that blocks for 1.5 seconds
    def slow_rectpack(*args, **kwargs):
        time.sleep(1.5)
        return None

    monkeypatch.setattr(solver_2d, "_run_rectpack_strategy", slow_rectpack)

    t0 = time.perf_counter()
    res = solve_2d_cutting(req)
    elapsed_ms = (time.perf_counter() - t0) * 1000.0

    # Must NOT wait 1,500 ms for slow_rectpack; returns right after 60 ms budget!
    assert elapsed_ms < 250.0, f"Response blocked for {elapsed_ms:.2f}ms waiting on slow rectpack!"
    assert res.status == SolveStatus.FEASIBLE
    assert res.time_limit_reached is True
    assert res.sanity_check.passed is True
    assert len(res.patterns) == 1
