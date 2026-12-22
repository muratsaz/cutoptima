import time
import pytest
from fastapi.testclient import TestClient

from app.main import app
from app.models.common import OptimizationMode, SolveStatus
from app.models.cutting_2d import (
    MachineConstraints2D,
    OrderItem2D,
    Solve2DRequest,
    StockSheet2D,
)
from app.models.slitting_1d import (
    MachineConstraints1D,
    OrderItem1D,
    Remnant1D,
    Solve1DRequest,
    StockRoll1D,
)
from app.solvers import solver_2d
from app.solvers.solver_1d import solve_1d_slitting
from app.solvers.solver_2d import solve_2d_cutting
from app.validators.sanity_check import validate_1d_solution, validate_2d_solution

client = TestClient(app)


# ---------------------------------------------------------------------------
# 1. 1D knife placement, kerf, and physical remnant separation
# ---------------------------------------------------------------------------
def test_reg1_1d_knife_placement_kerf_and_physical_remnant() -> None:
    # 100mm roll, 10mm left/right trims, 60mm order, 2mm kerf, trim knives counted, max_knives=2
    req_2k = Solve1DRequest(
        stocks=[StockRoll1D(id="R100", width_mm=100, quantity=1, unit_cost=100)],
        orders=[OrderItem1D(id="O60", width_mm=60, quantity=1)],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=10,
            edge_trim_right_mm=10,
            kerf_mm=2,
            max_knives=2,
            edge_trims_count_toward_max_knives=True,
            min_remnant_width_mm=15,
        ),
    )
    res_2k = solve_1d_slitting(req_2k)
    assert res_2k.status == SolveStatus.OPTIMAL
    assert res_2k.sanity_check.passed
    pat = res_2k.patterns[0]
    # With only 2 knives (left trim + cut after 60mm strip), right trim cannot be cut -> NO remnant!
    assert pat.remnant is None
    assert pat.reusable_remnant_width_mm == 0.0
    assert pat.knives_used == 2

    # Claiming a 20mm remnant [70, 90] on the 2-knife pattern MUST be rejected by validator
    forged_remnant = pat.model_copy(
        update={
            "remnant": Remnant1D(width_mm=20.0, x_start_mm=70.0, x_end_mm=90.0, source_stock_id="R100"),
            "reusable_remnant_width_mm": 20.0,
            "scrap_waste_mm": 20.0,
            "waste_percent": 20.0,
            "efficiency_percent": 80.0,
        }
    )
    val_forged = validate_1d_solution(req_2k, [forged_remnant])
    assert not val_forged.passed

    # With max_knives=3: right trim knife at 90mm separates physical remnant [72, 90] (width 18mm after 2mm kerf!)
    req_3k = req_2k.model_copy(
        update={
            "constraints": req_2k.constraints.model_copy(update={"max_knives": 3}),
        }
    )
    res_3k = solve_1d_slitting(req_3k)
    assert res_3k.status == SolveStatus.OPTIMAL
    assert res_3k.sanity_check.passed
    pat_3k = res_3k.patterns[0]
    assert pat_3k.knives_used == 3
    assert pat_3k.remnant is not None
    assert pat_3k.remnant.x_start_mm == pytest.approx(72.0, abs=1e-3)
    assert pat_3k.remnant.x_end_mm == pytest.approx(90.0, abs=1e-3)
    assert pat_3k.remnant.width_mm == pytest.approx(18.0, abs=1e-3)

    # Removing a separating knife from knife_positions_mm MUST fail validation
    missing_knife_pat = pat_3k.model_copy(
        update={"knife_positions_mm": [10.0, 90.0], "knives_used": 2}
    )
    val_missing = validate_1d_solution(req_3k, [missing_knife_pat])
    assert not val_missing.passed
    assert any("missing separating knife" in e for e in val_missing.errors)


# ---------------------------------------------------------------------------
# 2. Per-order-item KPI baseline comparison (1D and 2D)
# ---------------------------------------------------------------------------
def test_reg2_per_order_item_kpi_comparison_1d_and_2d() -> None:
    # 1D: single 100mm roll, 1x 60mm A + 1x 90mm B
    # Naive fulfills A (1 item), optimized fulfills B (1 item) -> different order items -> comparable=False!
    req_1d = Solve1DRequest(
        stocks=[StockRoll1D(id="R100", width_mm=100, quantity=1, unit_cost=100)],
        orders=[
            OrderItem1D(id="A", width_mm=60, quantity=1),
            OrderItem1D(id="B", width_mm=90, quantity=1),
        ],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=0, edge_trim_right_mm=0, kerf_mm=0, max_knives=4, min_remnant_width_mm=0
        ),
    )
    res_1d = solve_1d_slitting(req_1d)
    assert res_1d.status == SolveStatus.PARTIAL
    assert res_1d.baseline_comparison.baseline_fulfilled_quantity == 1
    assert res_1d.baseline_comparison.optimized_fulfilled_quantity == 1
    assert res_1d.baseline_comparison.baseline_fulfilled_by_item == {"A": 1, "B": 0}
    assert res_1d.baseline_comparison.optimized_fulfilled_by_item == {"A": 0, "B": 1}
    assert res_1d.baseline_comparison.comparable is False
    assert res_1d.baseline_comparison.waste_reduction_percent is None
    assert res_1d.baseline_comparison.cost_savings is None

    # 2D: single 100x100 sheet, 2mm kerf, 1x 40x90 A + 1x 60x90 B
    # Naive fulfills A (1 piece), optimized fulfills B (1 piece) -> comparable=False!
    req_2d = Solve2DRequest(
        stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=1, unit_cost=100)],
        orders=[
            OrderItem2D(id="A", width_mm=40, height_mm=90, quantity=1, allow_rotation=False),
            OrderItem2D(id="B", width_mm=60, height_mm=90, quantity=1, allow_rotation=False),
        ],
        constraints=MachineConstraints2D(
            kerf_mm=2, edge_trim_mm=0, min_remnant_width_mm=0, min_remnant_height_mm=0
        ),
    )
    res_2d = solve_2d_cutting(req_2d)
    assert res_2d.status == SolveStatus.PARTIAL
    assert res_2d.baseline_comparison.baseline_fulfilled_quantity == 1
    assert res_2d.baseline_comparison.optimized_fulfilled_quantity == 1
    assert res_2d.baseline_comparison.baseline_fulfilled_by_item == {"A": 1, "B": 0}
    assert res_2d.baseline_comparison.optimized_fulfilled_by_item == {"A": 0, "B": 1}
    assert res_2d.baseline_comparison.comparable is False
    assert res_2d.baseline_comparison.waste_reduction_percent is None
    assert res_2d.baseline_comparison.cost_savings is None

    # When both fulfill identical order items & quantities -> comparable=True
    req_2d_same = Solve2DRequest(
        stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=2, unit_cost=100)],
        orders=[
            OrderItem2D(id="A", width_mm=40, height_mm=90, quantity=1, allow_rotation=False),
            OrderItem2D(id="B", width_mm=60, height_mm=90, quantity=1, allow_rotation=False),
        ],
        constraints=MachineConstraints2D(
            kerf_mm=2, edge_trim_mm=0, min_remnant_width_mm=0, min_remnant_height_mm=0
        ),
    )
    res_2d_same = solve_2d_cutting(req_2d_same)
    assert res_2d_same.baseline_comparison.comparable is True
    assert res_2d_same.baseline_comparison.waste_reduction_percent is not None
    assert res_2d_same.baseline_comparison.cost_savings is not None


# ---------------------------------------------------------------------------
# 3. 2D remnant parity (naive vs optimized) and validator area recalculation
# ---------------------------------------------------------------------------
def test_reg3_2d_remnant_parity_and_validator_area_recalculation() -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=1, unit_cost=100)],
        orders=[OrderItem2D(id="P40", width_mm=40, height_mm=100, quantity=1, allow_rotation=False)],
        constraints=MachineConstraints2D(
            kerf_mm=2, edge_trim_mm=0, min_remnant_width_mm=10, min_remnant_height_mm=10
        ),
    )
    res = solve_2d_cutting(req)
    assert res.status == SolveStatus.FEASIBLE
    assert res.sanity_check.passed
    assert len(res.remnants_generated) == 1
    assert res.remnants_generated[0].width_mm == pytest.approx(58.0, abs=1e-3)
    assert res.remnants_generated[0].height_mm == pytest.approx(100.0, abs=1e-3)
    assert res.total_waste_percent == pytest.approx(2.0, abs=0.01)
    assert res.baseline_comparison.comparable is True
    assert res.baseline_comparison.baseline_waste_percent == pytest.approx(2.0, abs=0.01)
    assert res.baseline_comparison.waste_reduction_percent == pytest.approx(0.0, abs=0.01)

    # Tampering with area summary while geometry is unchanged MUST be rejected by validator
    tampered = res.patterns[0].model_copy(
        update={"used_area_mm2": 4500.0, "scrap_waste_area_mm2": 0.0, "waste_percent": 0.0}
    )
    val = validate_2d_solution(req, [tampered])
    assert not val.passed
    assert any("used_area_mm2" in e for e in val.errors)


# ---------------------------------------------------------------------------
# 4. Measurement precision & distinct NO_SOLUTION_FOUND status
# ---------------------------------------------------------------------------
def test_reg4_measurement_precision_and_heuristic_no_solution_status(monkeypatch) -> None:
    # 1D: 100mm roll, trim=0, two 49.96mm strips + 0.08mm kerf = 100.00mm exact fit on 1 roll
    req_1d = Solve1DRequest(
        stocks=[StockRoll1D(id="R100", width_mm=100.0, quantity=1)],
        orders=[OrderItem1D(id="P", width_mm=49.96, quantity=2)],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=0, edge_trim_right_mm=0, kerf_mm=0.08, max_knives=4, min_remnant_width_mm=0
        ),
    )
    res_1d = solve_1d_slitting(req_1d)
    assert res_1d.status == SolveStatus.OPTIMAL
    assert res_1d.sanity_check.passed
    assert res_1d.total_rolls_used == 1
    assert res_1d.unfulfilled_orders == []

    # 2D: 100.04 x 100mm sheet, trim=0, single 100.04 x 100mm piece -> exact fit
    req_2d = Solve2DRequest(
        stocks=[StockSheet2D(id="S", width_mm=100.04, height_mm=100.0, quantity=1)],
        orders=[OrderItem2D(id="P", width_mm=100.04, height_mm=100.0, quantity=1, allow_rotation=False)],
        constraints=MachineConstraints2D(kerf_mm=0.0, edge_trim_mm=0.0),
    )
    res_2d = solve_2d_cutting(req_2d)
    assert res_2d.status == SolveStatus.FEASIBLE
    assert res_2d.sanity_check.passed
    assert res_2d.total_sheets_used == 1
    assert res_2d.patterns[0].pieces[0].width_mm == pytest.approx(100.04, abs=1e-4)

    # Controlled scenario where heuristics finish before timeout without finding a valid plan:
    # MUST return NO_SOLUTION_FOUND (not NO_SOLUTION_WITHIN_TIME_LIMIT and not INFEASIBLE)
    monkeypatch.setattr(solver_2d, "_run_custom_guillotine", lambda *args, **kwargs: None)
    monkeypatch.setattr(solver_2d, "_run_rectpack_strategy", lambda *args, **kwargs: None)
    res_none = solve_2d_cutting(req_2d)
    assert res_none.status == SolveStatus.NO_SOLUTION_FOUND
    assert res_none.time_limit_reached is False


# ---------------------------------------------------------------------------
# 5. Single total time budget (1ms on 1M 1D & 100k 2D + controlled clock)
# ---------------------------------------------------------------------------
def test_reg5_total_time_budget_large_quantities_and_controlled_clock(monkeypatch) -> None:
    # 1D: 1,000,000 quantity with 1ms budget
    req_1d_huge = Solve1DRequest(
        stocks=[StockRoll1D(id="R1000", width_mm=1000, quantity=1_000_000, unit_cost=100)],
        orders=[OrderItem1D(id="O300", width_mm=300, quantity=1_000_000)],
        constraints=MachineConstraints1D(edge_trim_left_mm=10, edge_trim_right_mm=10, kerf_mm=2, max_knives=6),
        max_solve_seconds=0.001,
    )
    t0 = time.perf_counter()
    res_1d_huge = solve_1d_slitting(req_1d_huge)
    elapsed_1d_ms = (time.perf_counter() - t0) * 1000.0
    assert elapsed_1d_ms < 150.0, f"1D 1M-qty with 1ms budget took {elapsed_1d_ms:.2f}ms (too slow!)"
    assert res_1d_huge.status in (SolveStatus.OPTIMAL, SolveStatus.FEASIBLE, SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT)

    # 2D: 100,000 quantity with 1ms budget
    req_2d_huge = Solve2DRequest(
        stocks=[StockSheet2D(id="S1000", width_mm=1000, height_mm=1000, quantity=100_000, unit_cost=100)],
        orders=[OrderItem2D(id="P200", width_mm=200, height_mm=200, quantity=100_000, allow_rotation=True)],
        constraints=MachineConstraints2D(kerf_mm=2, edge_trim_mm=0),
        max_solve_seconds=0.001,
    )
    t1 = time.perf_counter()
    res_2d_huge = solve_2d_cutting(req_2d_huge)
    elapsed_2d_ms = (time.perf_counter() - t1) * 1000.0
    assert elapsed_2d_ms < 50.0, f"2D 100k-qty with 1ms budget took {elapsed_2d_ms:.2f}ms (too slow!)"
    assert res_2d_huge.status == SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT
    assert res_2d_huge.time_limit_reached is True

    # Controlled clock (3 states):
    # (a) Remaining budget expires after first candidate is validated -> valid plan preserved
    req_small = Solve2DRequest(
        stocks=[StockSheet2D(id="S", width_mm=100, height_mm=100, quantity=1)],
        orders=[OrderItem2D(id="P", width_mm=40, height_mm=40, quantity=2)],
        max_solve_seconds=0.002,
    )
    clock_state = {"now": 0.0}
    orig_val = solver_2d.validate_2d_solution

    def expire_after_first_val(r, pats, unful=None, *, deadline=None):
        res = orig_val(r, pats, unful, deadline=deadline)
        clock_state["now"] = 10.0
        return res

    monkeypatch.setattr(solver_2d.time, "perf_counter", lambda: clock_state["now"])
    monkeypatch.setattr(solver_2d, "validate_2d_solution", expire_after_first_val)
    res_preserved = solve_2d_cutting(req_small)
    assert res_preserved.status == SolveStatus.FEASIBLE
    assert res_preserved.time_limit_reached is True
    assert res_preserved.sanity_check.passed
    assert len(res_preserved.patterns) == 1

    # (b) Time expires immediately -> NO_SOLUTION_WITHIN_TIME_LIMIT
    ticks_expire = iter([0.0, 10.0, 10.0, 10.0, 10.0])
    monkeypatch.setattr(solver_2d.time, "perf_counter", lambda: next(ticks_expire, 10.0))
    res_expired = solve_2d_cutting(req_small)
    assert res_expired.status == SolveStatus.NO_SOLUTION_WITHIN_TIME_LIMIT
    assert res_expired.time_limit_reached is True
    assert res_expired.patterns == []


# ---------------------------------------------------------------------------
# 6. Physical knife setup counting & truncated optimality claim
# ---------------------------------------------------------------------------
def test_reg6_1d_physical_setup_and_truncated_optimality_claim() -> None:
    # Two 100mm rolls, no trim, 1x 60mm A + 1x 60mm B -> identical single knife at 60mm -> 1 setup, 0 changes!
    req = Solve1DRequest(
        stocks=[StockRoll1D(id="R100", width_mm=100, quantity=2, unit_cost=100)],
        orders=[
            OrderItem1D(id="A", width_mm=60, quantity=1),
            OrderItem1D(id="B", width_mm=60, quantity=1),
        ],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=0, edge_trim_right_mm=0, kerf_mm=0, max_knives=4, min_remnant_width_mm=0
        ),
    )
    res = solve_1d_slitting(req)
    assert res.status == SolveStatus.OPTIMAL
    assert res.sanity_check.passed
    assert res.total_rolls_used == 2
    assert res.unique_setups == 1
    assert res.knife_changes == 0

    # Controlled early truncation of candidate generation -> valid complete plan preserved,
    # MUST NOT claim global OPTIMAL (must return FEASIBLE)
    req_trunc = Solve1DRequest(
        stocks=[StockRoll1D(id="R1000", width_mm=1000, quantity=10, unit_cost=200)],
        orders=[
            OrderItem1D(id="A", width_mm=300, quantity=2),
            OrderItem1D(id="B", width_mm=250, quantity=2),
            OrderItem1D(id="C", width_mm=200, quantity=2),
        ],
        constraints=MachineConstraints1D(edge_trim_left_mm=10, edge_trim_right_mm=10, max_knives=6),
    )
    res_trunc = solve_1d_slitting(req_trunc, max_dfs_nodes=2)
    assert res_trunc.sanity_check.passed
    assert res_trunc.unfulfilled_orders == []
    assert res_trunc.status == SolveStatus.FEASIBLE
    assert "truncated" in res_trunc.status_reason.lower()


# ---------------------------------------------------------------------------
# 7. 2D min_waste selects lowest waste percentage among complete plans
# ---------------------------------------------------------------------------
def test_reg7_2d_min_waste_selects_lowest_waste_percent() -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=6, unit_cost=1.0)],
        orders=[
            OrderItem2D(id="P1", width_mm=43, height_mm=67, quantity=1, allow_rotation=True),
            OrderItem2D(id="P2", width_mm=41, height_mm=50, quantity=1, allow_rotation=True),
            OrderItem2D(id="P3", width_mm=28, height_mm=72, quantity=2, allow_rotation=True),
            OrderItem2D(id="P4", width_mm=61, height_mm=70, quantity=2, allow_rotation=True),
        ],
        constraints=MachineConstraints2D(
            kerf_mm=2, edge_trim_mm=0, min_remnant_width_mm=20, min_remnant_height_mm=20
        ),
        optimization_mode=OptimizationMode.MIN_WASTE,
    )
    res = solve_2d_cutting(req)
    assert res.status == SolveStatus.FEASIBLE
    assert res.sanity_check.passed
    assert res.unfulfilled_orders == []

    total_req_qty = sum(o.quantity for o in req.orders)
    complete_strategies = [s for s in res.strategies_evaluated if s.fulfilled_quantity == total_req_qty]
    assert len(complete_strategies) >= 2
    min_waste_among_complete = min(s.waste_percent for s in complete_strategies)
    assert res.total_waste_percent == pytest.approx(min_waste_among_complete, abs=0.01)


# ---------------------------------------------------------------------------
# 8. 1D roll length contract (explicit matching & API validation on mixed lengths)
# ---------------------------------------------------------------------------
def test_reg8_1d_roll_length_contract_mixed_lengths() -> None:
    # A. Order specifies required_length_m=1000.0; stocks have 1x 100m and 1x 1000m -> 1 fulfilled, 1 unfulfilled!
    req_typed = Solve1DRequest(
        stocks=[
            StockRoll1D(id="R-100m", width_mm=1000, length_m=100.0, quantity=1, unit_cost=50),
            StockRoll1D(id="R-1000m", width_mm=1000, length_m=1000.0, quantity=1, unit_cost=500),
        ],
        orders=[
            OrderItem1D(id="O-LONG", width_mm=800, quantity=2, required_length_m=1000.0),
        ],
        constraints=MachineConstraints1D(edge_trim_left_mm=0, edge_trim_right_mm=0, max_knives=4),
    )
    res = solve_1d_slitting(req_typed)
    assert res.status == SolveStatus.PARTIAL
    assert res.sanity_check.passed
    assert res.total_rolls_used == 1
    assert res.patterns[0].stock_id == "R-1000m"
    assert len(res.unfulfilled_orders) == 1
    assert res.unfulfilled_orders[0].fulfilled_quantity == 1
    assert res.unfulfilled_orders[0].unfulfilled_quantity == 1

    # B. Mixed stock roll lengths WITHOUT required_length_m on order -> rejected at API validation (422)
    mixed_payload = {
        "stocks": [
            {"id": "R-100m", "width_mm": 1000, "length_m": 100.0, "quantity": 1},
            {"id": "R-1000m", "width_mm": 1000, "length_m": 1000.0, "quantity": 1},
        ],
        "orders": [
            {"id": "O-AMBIGUOUS", "width_mm": 800, "quantity": 2},
        ],
    }
    resp = client.post("/api/v1/solve/1d", json=mixed_payload)
    assert resp.status_code == 422
    assert "required_length_m" in resp.text
