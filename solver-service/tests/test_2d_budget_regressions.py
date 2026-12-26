import asyncio
import threading
import time
import httpx
import pytest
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
# 4. Uninterruptible rectpack call does not block response or next request
# ---------------------------------------------------------------------------
def test_2d_budget_uninterruptible_rectpack_does_not_block_past_deadline(monkeypatch) -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=1, unit_cost=100)],
        orders=[OrderItem2D(id="P40", width_mm=40, height_mm=40, quantity=2, allow_rotation=True)],
        constraints=MachineConstraints2D(kerf_mm=2, edge_trim_mm=0),
        max_solve_seconds=0.06,  # 60 ms total budget
    )

    orig_rectpack = solver_2d._run_rectpack_strategy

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

    # Immediately run a normal request while slow_rectpack is still sleeping in background:
    # the timed-out background job must NOT delay the next normal request!
    monkeypatch.setattr(solver_2d, "_run_rectpack_strategy", orig_rectpack)
    t_next = time.perf_counter()
    res_next = solve_2d_cutting(req)
    next_ms = (time.perf_counter() - t_next) * 1000.0

    assert next_ms < 250.0, f"Next normal request was delayed by timed-out background job ({next_ms:.2f}ms)!"
    assert res_next.status == SolveStatus.FEASIBLE
    assert res_next.sanity_check.passed is True
    assert len(res_next.patterns) == 1


# ---------------------------------------------------------------------------
# 5. Initial placeability scan timeout -> NO_SOLUTION_WITHIN_TIME_LIMIT (NOT INFEASIBLE)
#    while small definitively eliminated example still returns INFEASIBLE
# ---------------------------------------------------------------------------
def test_2d_placeability_scan_timeout_vs_proven_infeasible(monkeypatch) -> None:
    req_scan = Solve2DRequest(
        stocks=[
            StockSheet2D(id=f"S{i}", width_mm=100, height_mm=100, quantity=1, unit_cost=10)
            for i in range(5)
        ],
        orders=[
            OrderItem2D(id="O1", width_mm=200, height_mm=200, quantity=3, allow_rotation=False),
            OrderItem2D(id="O2", width_mm=250, height_mm=250, quantity=5, allow_rotation=False),
        ],
        constraints=MachineConstraints2D(kerf_mm=0, edge_trim_mm=0),
        max_solve_seconds=0.05,
    )

    # Consume budget mid-way through the initial placeability scan before it finishes
    calls = {"n": 0}

    def clock_expire_mid_scan() -> float:
        calls["n"] += 1
        # Call 1: start_time = 0.0 (deadline = 0.05)
        # Calls 2..4: inside stock loop (< 0.05)
        # Call 5+: budget expired mid-scan (0.10 >= 0.05)
        return 0.0 if calls["n"] <= 4 else 0.10

    monkeypatch.setattr(solver_2d.time, "perf_counter", clock_expire_mid_scan)

    res_timeout = solve_2d_cutting(req_scan)
    assert res_timeout.status == SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT
    assert res_timeout.time_limit_reached is True
    assert res_timeout.patterns == []
    assert res_timeout.total_sheets_used == 0
    assert res_timeout.sanity_check.passed is True
    assert [(u.order_item_id, u.requested_quantity, u.fulfilled_quantity, u.unfulfilled_quantity) for u in res_timeout.unfulfilled_orders] == [
        ("O1", 3, 0, 3),
        ("O2", 5, 0, 5),
    ]
    assert res_timeout.baseline_comparison.comparable is False
    assert res_timeout.baseline_comparison.waste_reduction_percent is None
    assert res_timeout.baseline_comparison.cost_savings is None

    # Restore real clock: a small definitively eliminated example MUST still return INFEASIBLE
    monkeypatch.undo()
    req_small_infeasible = Solve2DRequest(
        stocks=[StockSheet2D(id="S1", width_mm=100, height_mm=100, quantity=1, unit_cost=10)],
        orders=[OrderItem2D(id="O1", width_mm=200, height_mm=200, quantity=2, allow_rotation=False)],
        constraints=MachineConstraints2D(kerf_mm=0, edge_trim_mm=0),
        max_solve_seconds=0.05,
    )
    res_inf = solve_2d_cutting(req_small_infeasible)
    assert res_inf.status == SolveStatus.INFEASIBLE
    assert res_inf.time_limit_reached is False
    assert res_inf.patterns == []
    assert res_inf.solve_time_ms < 50.0
    assert len(res_inf.unfulfilled_orders) == 1
    assert res_inf.unfulfilled_orders[0].unfulfilled_quantity == 2


# ---------------------------------------------------------------------------
# 6. 400x400 distinct infeasible case via real API stays within 50ms budget
# ---------------------------------------------------------------------------
def test_2d_400x400_infeasible_real_api_within_50ms_budget() -> None:
    payload = {
        "stocks": [
            {"id": f"S-{i}", "width_mm": 100, "height_mm": 100, "quantity": 1, "unit_cost": 10}
            for i in range(400)
        ],
        "orders": [
            {"id": f"O-{i}", "label": f"Part {i}", "width_mm": 200, "height_mm": 200, "quantity": 1, "allow_rotation": False}
            for i in range(400)
        ],
        "constraints": {"kerf_mm": 0, "edge_trim_mm": 0, "min_remnant_width_mm": 0, "min_remnant_height_mm": 0},
        "optimization_mode": "min_waste",
        "max_solve_seconds": 0.05,
    }

    t0 = time.perf_counter()
    resp = client.post("/api/v1/solve/2d", json=payload)
    wall_ms = (time.perf_counter() - t0) * 1000.0

    assert resp.status_code == 200
    data = resp.json()
    assert data["sanity_check"]["passed"] is True
    assert data["patterns"] == []
    assert len(data["unfulfilled_orders"]) == 400
    assert all(u["fulfilled_quantity"] == 0 and u["unfulfilled_quantity"] == 1 for u in data["unfulfilled_orders"])
    assert data["solve_time_ms"] <= 50.0, f"400x400 solve_time_ms={data['solve_time_ms']}ms exceeded 50ms"
    assert wall_ms <= 120.0, f"400x400 API wall_ms={wall_ms:.2f}ms exceeded 120ms"
    assert data["status"] == "INFEASIBLE"
    assert data["time_limit_reached"] is False


# ---------------------------------------------------------------------------
# 7. Four concurrent 1,400-piece 50ms calls share the single total budget
#    across queue + solve and leave no lingering background strategy threads
# ---------------------------------------------------------------------------
def test_2d_four_concurrent_calls_queue_and_solve_time_consistency() -> None:
    payload = {
        "stocks": [{"id": "S-10000x1000", "width_mm": 10000, "height_mm": 1000, "quantity": 1, "unit_cost": 1000}],
        "orders": [{"id": "P-10x10", "label": "10x10 Tile", "width_mm": 10, "height_mm": 10, "quantity": 1400, "allow_rotation": False}],
        "constraints": {"kerf_mm": 0, "edge_trim_mm": 0, "min_remnant_width_mm": 0, "min_remnant_height_mm": 0},
        "optimization_mode": "min_waste",
        "max_solve_seconds": 0.05,
    }

    async def _run_concurrent() -> tuple[list[tuple[dict, float]], int, int]:
        transport = httpx.ASGITransport(app=app)
        async with httpx.AsyncClient(
            transport=transport, base_url="http://testserver"
        ) as async_client:
            # Warmup on the shared pre-warmed ASGI app and event loop
            warm = await async_client.post("/api/v1/solve/2d", json=payload)
            assert warm.status_code == 200

            threads_before = threading.active_count()

            async def run_one(_: int) -> tuple[dict, float]:
                t0 = time.perf_counter()
                resp = await async_client.post("/api/v1/solve/2d", json=payload)
                wall_ms = (time.perf_counter() - t0) * 1000.0
                assert resp.status_code == 200
                return resp.json(), wall_ms

            results = list(await asyncio.gather(*(run_one(i) for i in range(4))))
            threads_after = threading.active_count()
            return results, threads_before, threads_after

    results, threads_before, threads_after = asyncio.run(_run_concurrent())

    for data, wall_ms in results:
        total_internal_ms = data["queue_time_ms"] + data["solve_time_ms"]
        assert data["queue_time_ms"] >= 0.0
        assert data["solve_time_ms"] >= 0.0
        assert data["solve_time_ms"] <= 90.0, (
            f"Concurrent call solve_time_ms={data['solve_time_ms']}ms exceeded 90ms"
        )
        assert total_internal_ms <= 90.0, (
            f"Concurrent call queue+solve={total_internal_ms:.2f}ms "
            f"(queue={data['queue_time_ms']}ms, solve={data['solve_time_ms']}ms) exceeded 90ms"
        )
        assert wall_ms <= 120.0, (
            f"Concurrent call API wall clock {wall_ms:.2f}ms exceeded 120ms"
        )
        assert data["sanity_check"]["passed"] is True
        if data["status"] == "NO_SOLUTION_WITHIN_TIME_LIMIT":
            assert data["time_limit_reached"] is True
            assert data["patterns"] == []
            assert data["total_sheets_used"] == 0
            assert data["unfulfilled_orders"] == [
                {
                    "order_item_id": "P-10x10",
                    "requested_quantity": 1400,
                    "fulfilled_quantity": 0,
                    "unfulfilled_quantity": 1400,
                }
            ]
            assert data["baseline_comparison"]["comparable"] is False
        elif data["status"] == "FEASIBLE":
            assert len(data["patterns"]) == 1
            assert data["unfulfilled_orders"] == []
        elif data["status"] == "PARTIAL":
            assert len(data["patterns"]) >= 1
            assert len(data["unfulfilled_orders"]) >= 1
        else:
            raise AssertionError(f"Unexpected status: {data['status']}")

    # Lock must be released and no lingering background strategy threads remain
    assert not solver_2d._SOLVE_2D_LOCK.locked()
    assert threads_after <= threads_before


# ---------------------------------------------------------------------------
# 8. Interrupted baseline produces no savings while preserving validated plan
# ---------------------------------------------------------------------------
def test_2d_budget_interrupted_baseline_omits_savings_and_preserves_plan(monkeypatch) -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=2, unit_cost=100)],
        orders=[OrderItem2D(id="P40", width_mm=40, height_mm=40, quantity=2, allow_rotation=False)],
        constraints=MachineConstraints2D(kerf_mm=2, edge_trim_mm=0),
        max_solve_seconds=0.05,
    )

    clock = {"now": 0.0}
    orig_baseline = solver_2d._solve_baseline_naive_2d

    def fake_clock() -> float:
        return clock["now"]

    def expire_during_baseline(r, deadline):
        # Let all strategies and validation complete within budget, then expire right as baseline starts
        clock["now"] = 10.0
        return orig_baseline(r, deadline)

    monkeypatch.setattr(solver_2d.time, "perf_counter", fake_clock)
    monkeypatch.setattr(sanity_check.time, "perf_counter", fake_clock)
    monkeypatch.setattr(solver_2d, "_solve_baseline_naive_2d", expire_during_baseline)

    res = solve_2d_cutting(req)

    assert res.status == SolveStatus.FEASIBLE
    assert res.time_limit_reached is True
    assert res.sanity_check.passed is True
    assert len(res.patterns) == 1
    assert res.baseline_comparison.comparable is False
    assert res.baseline_comparison.waste_reduction_percent is None
    assert res.baseline_comparison.cost_savings is None
    assert res.baseline_comparison.cost_savings_percent is None


# ---------------------------------------------------------------------------
# 9. Queue timeout acceptance test: 300ms lock holder vs 50ms second API call
#    Must exit queue on time within 120ms API tolerance, never wait for lock
#    release or run optimization later, and allow subsequent short calls.
# ---------------------------------------------------------------------------
def test_2d_queue_timeout_does_not_wait_for_300ms_lock_holder_and_releases_cleanly(monkeypatch) -> None:
    first_payload = {
        "stocks": [{"id": "S-HOLD", "width_mm": 1000, "height_mm": 1000, "quantity": 2, "unit_cost": 100}],
        "orders": [{"id": "P-HOLD", "label": "Hold Part", "width_mm": 400, "height_mm": 400, "quantity": 2, "allow_rotation": False}],
        "constraints": {"kerf_mm": 2, "edge_trim_mm": 0, "min_remnant_width_mm": 0, "min_remnant_height_mm": 0},
        "optimization_mode": "min_waste",
        "max_solve_seconds": 1.0,
    }
    second_payload = {
        "stocks": [{"id": "S-WAIT", "width_mm": 1000, "height_mm": 1000, "quantity": 2, "unit_cost": 100}],
        "orders": [
            {"id": "P-A", "label": "Part A", "width_mm": 300, "height_mm": 300, "quantity": 3, "allow_rotation": False},
            {"id": "P-B", "label": "Part B", "width_mm": 200, "height_mm": 200, "quantity": 5, "allow_rotation": True},
        ],
        "constraints": {"kerf_mm": 2, "edge_trim_mm": 0, "min_remnant_width_mm": 0, "min_remnant_height_mm": 0},
        "optimization_mode": "min_waste",
        "max_solve_seconds": 0.05,
    }

    # Warmup so FastAPI/Pydantic cold-start does not affect wall-clock measurement
    assert client.post("/api/v1/solve/2d", json=second_payload).status_code == 200

    orig_locked = solver_2d._solve_2d_cutting_locked
    first_entered = threading.Event()
    first_releasing = threading.Event()
    locked_calls: list[str] = []

    def holding_locked(request, queue_time_ms, remaining_budget_s=None):
        locked_calls.append(request.stocks[0].id)
        if request.stocks[0].id == "S-HOLD":
            first_entered.set()
            try:
                time.sleep(0.30)
                return orig_locked(request, queue_time_ms, remaining_budget_s)
            finally:
                first_releasing.set()
        return orig_locked(request, queue_time_ms, remaining_budget_s)

    monkeypatch.setattr(solver_2d, "_solve_2d_cutting_locked", holding_locked)

    first_result: dict[str, object] = {}

    def run_first() -> None:
        resp = client.post("/api/v1/solve/2d", json=first_payload)
        first_result["status_code"] = resp.status_code
        first_result["data"] = resp.json()

    t_first = threading.Thread(target=run_first)
    t_first.start()
    assert first_entered.wait(timeout=2.0), "First job did not acquire lock in time"

    t0 = time.perf_counter()
    resp2 = client.post("/api/v1/solve/2d", json=second_payload)
    wall_ms = (time.perf_counter() - t0) * 1000.0

    # Second call must return BEFORE the 300ms lock holder releases the lock
    assert not first_releasing.is_set(), "Second call waited for the 300ms lock holder to finish"
    assert resp2.status_code == 200
    assert wall_ms <= 120.0, f"Queued timeout API wall clock {wall_ms:.2f}ms exceeded 120ms"

    data2 = resp2.json()
    assert data2["status"] == "NO_SOLUTION_WITHIN_TIME_LIMIT"
    assert data2["time_limit_reached"] is True
    assert data2["patterns"] == []
    assert data2["total_sheets_used"] == 0
    assert data2["sanity_check"]["passed"] is True
    assert data2["solve_time_ms"] == 0.0
    assert data2["queue_time_ms"] >= 35.0, f"Expected measured queue time >= 35ms, got {data2['queue_time_ms']}ms"
    assert data2["queue_time_ms"] <= 120.0, f"Queue wait {data2['queue_time_ms']}ms exceeded 120ms"
    assert data2["unfulfilled_orders"] == [
        {"order_item_id": "P-A", "requested_quantity": 3, "fulfilled_quantity": 0, "unfulfilled_quantity": 3},
        {"order_item_id": "P-B", "requested_quantity": 5, "fulfilled_quantity": 0, "unfulfilled_quantity": 5},
    ]
    assert data2["baseline_comparison"]["comparable"] is False
    assert data2["baseline_comparison"]["waste_reduction_percent"] is None
    assert data2["baseline_comparison"]["cost_savings"] is None

    # Wait for first job to complete and verify second job NEVER ran optimization afterward
    t_first.join(timeout=2.0)
    assert not t_first.is_alive()
    assert first_result["status_code"] == 200
    assert first_result["data"]["status"] == "FEASIBLE"
    assert first_result["data"]["sanity_check"]["passed"] is True
    assert locked_calls == ["S-HOLD"], f"Timed-out queued job must not run later; got calls={locked_calls}"
    assert not solver_2d._SOLVE_2D_LOCK.locked()

    # Once the lock is free, a suitable short call runs and succeeds cleanly
    monkeypatch.setattr(solver_2d, "_solve_2d_cutting_locked", orig_locked)
    resp3 = client.post("/api/v1/solve/2d", json=second_payload)
    assert resp3.status_code == 200
    data3 = resp3.json()
    assert data3["status"] == "FEASIBLE"
    assert data3["sanity_check"]["passed"] is True
    assert len(data3["patterns"]) == 1
    assert data3["unfulfilled_orders"] == []
    assert not solver_2d._SOLVE_2D_LOCK.locked()


# ---------------------------------------------------------------------------
# 10. Queue wait reduces remaining solve budget (no restart) and lock releases
#     cleanly across normal, queue-exhausted-on-acquire, and error paths
# ---------------------------------------------------------------------------
def test_2d_shared_budget_after_queue_wait_and_lock_release_on_error(monkeypatch) -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=2, unit_cost=100)],
        orders=[OrderItem2D(id="P40", width_mm=40, height_mm=40, quantity=2, allow_rotation=False)],
        constraints=MachineConstraints2D(kerf_mm=2, edge_trim_mm=0),
        max_solve_seconds=0.10,
    )

    # A. Lock held for 35ms before release -> remaining budget passed to solver is reduced, not restarted
    orig_locked = solver_2d._solve_2d_cutting_locked
    observed: dict[str, float] = {}

    def spy_locked(r, queue_time_ms, remaining_budget_s=None):
        observed["queue_time_ms"] = queue_time_ms
        observed["remaining_budget_s"] = -1.0 if remaining_budget_s is None else remaining_budget_s
        return orig_locked(r, queue_time_ms, remaining_budget_s)

    monkeypatch.setattr(solver_2d, "_solve_2d_cutting_locked", spy_locked)

    lock_acquired = threading.Event()

    def hold_briefly() -> None:
        with solver_2d._SOLVE_2D_LOCK:
            lock_acquired.set()
            time.sleep(0.035)

    holder = threading.Thread(target=hold_briefly)
    holder.start()
    assert lock_acquired.wait(timeout=1.0)

    res_after_wait = solve_2d_cutting(req)
    holder.join(timeout=1.0)

    assert res_after_wait.status == SolveStatus.FEASIBLE
    assert res_after_wait.sanity_check.passed is True
    assert observed["queue_time_ms"] >= 25.0
    assert 0.0 < observed["remaining_budget_s"] <= 0.08, (
        f"Expected remaining budget reduced by queue wait, got {observed['remaining_budget_s']}s"
    )
    assert not solver_2d._SOLVE_2D_LOCK.locked()

    # B. Budget exhausted right as lock is acquired -> returns timeout without running optimization & releases lock
    called_on_exhausted = {"count": 0}

    def forbid_locked(*args, **kwargs):
        called_on_exhausted["count"] += 1
        raise AssertionError("Optimization must not start when queue wait already exhausted the budget")

    ticks = iter([0.0, 0.12])
    monkeypatch.setattr(solver_2d, "_QUEUE_CLOCK", lambda: next(ticks, 0.12))
    monkeypatch.setattr(solver_2d, "_solve_2d_cutting_locked", forbid_locked)

    res_exhausted = solve_2d_cutting(req)
    assert res_exhausted.status == SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT
    assert res_exhausted.time_limit_reached is True
    assert res_exhausted.patterns == []
    assert res_exhausted.solve_time_ms == 0.0
    assert res_exhausted.queue_time_ms == 120.0
    assert res_exhausted.unfulfilled_orders[0].unfulfilled_quantity == 2
    assert called_on_exhausted["count"] == 0
    assert not solver_2d._SOLVE_2D_LOCK.locked()

    # C. Error path inside locked solver -> lock is still released and subsequent short call succeeds
    monkeypatch.undo()

    def raise_inside_locked(*args, **kwargs):
        raise RuntimeError("simulated solver error")

    monkeypatch.setattr(solver_2d, "_solve_2d_cutting_locked", raise_inside_locked)
    with pytest.raises(RuntimeError, match="simulated solver error"):
        solve_2d_cutting(req)
    assert not solver_2d._SOLVE_2D_LOCK.locked()

    monkeypatch.setattr(solver_2d, "_solve_2d_cutting_locked", orig_locked)
    res_recovered = solve_2d_cutting(req)
    assert res_recovered.status == SolveStatus.FEASIBLE
    assert res_recovered.sanity_check.passed is True
    assert len(res_recovered.patterns) == 1
    assert not solver_2d._SOLVE_2D_LOCK.locked()
