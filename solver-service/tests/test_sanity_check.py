from app.models.cutting_2d import (
    CuttingPattern2D,
    MachineConstraints2D,
    OrderItem2D,
    PlacedPiece2D,
    Solve2DRequest,
    StockSheet2D,
)
from app.models.slitting_1d import (
    CuttingPattern1D,
    MachineConstraints1D,
    OrderItem1D,
    Solve1DRequest,
    StockRoll1D,
    StripCut1D,
)
from app.solvers.solver_2d import _FreeRect, _NodeIdGen, _RawPlaced, _reconstruct_guillotine_cuts
from app.validators.sanity_check import validate_1d_solution, validate_2d_solution


def test_1d_sanity_check_catches_overlap_trim_and_max_knives_violation() -> None:
    req = Solve1DRequest(
        stocks=[StockRoll1D(id="S1", width_mm=1020, quantity=2)],
        orders=[OrderItem1D(id="O1", width_mm=200, quantity=4)],
        constraints=MachineConstraints1D(
            edge_trim_left_mm=10,
            edge_trim_right_mm=10,
            kerf_mm=0,
            max_knives=4,  # 4 strips + left/right trims requires 5 knives -> violation!
            edge_trims_count_toward_max_knives=True,
        ),
    )
    bad_pattern = CuttingPattern1D(
        pattern_index=1,
        pattern_signature="bad-knives",
        stock_id="S1",
        stock_width_mm=1020,
        stock_length_m=1000,
        is_remnant_stock=False,
        repeat_count=1,
        edge_trim_left_mm=10,
        edge_trim_right_mm=10,
        strips=[
            StripCut1D(order_item_id="O1", label="O1", width_mm=200, x_start_mm=10, x_end_mm=210),
            StripCut1D(order_item_id="O1", label="O1", width_mm=200, x_start_mm=210, x_end_mm=410),
            StripCut1D(order_item_id="O1", label="O1", width_mm=200, x_start_mm=410, x_end_mm=610),
            StripCut1D(order_item_id="O1", label="O1", width_mm=200, x_start_mm=610, x_end_mm=810),
        ],
        knife_positions_mm=[10, 210, 410, 610, 810],
        knives_used=5,
        used_width_mm=800,
        kerf_loss_mm=0,
        reusable_remnant_width_mm=0,
        scrap_waste_mm=220,
        waste_percent=21.57,
        efficiency_percent=78.43,
    )

    res = validate_1d_solution(req, [bad_pattern])
    assert not res.passed
    assert any("exceeds max_knives" in e for e in res.errors)


def test_2d_sanity_check_catches_kerf_and_rotation_lock_violation() -> None:
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S1", width_mm=1000, height_mm=1000, quantity=1)],
        orders=[
            OrderItem2D(id="P1", width_mm=400, height_mm=300, quantity=1, allow_rotation=False),
            OrderItem2D(id="P2", width_mm=400, height_mm=300, quantity=1, allow_rotation=True),
        ],
        constraints=MachineConstraints2D(kerf_mm=5.0, edge_trim_mm=0.0),
    )
    bad_pattern = CuttingPattern2D(
        pattern_index=1,
        stock_id="S1",
        stock_width_mm=1000,
        stock_height_mm=1000,
        is_remnant_stock=False,
        pieces=[
            PlacedPiece2D(order_item_id="P1", label="P1", x_mm=0, y_mm=0, width_mm=300, height_mm=400, rotated=True),
            PlacedPiece2D(order_item_id="P2", label="P2", x_mm=302, y_mm=0, width_mm=400, height_mm=300, rotated=False),
        ],
        cut_steps=[],
        remnants=[],
        used_area_mm2=240000,
        reusable_remnant_area_mm2=0,
        scrap_waste_area_mm2=760000,
        waste_percent=76.0,
        efficiency_percent=24.0,
    )

    res = validate_2d_solution(req, [bad_pattern])
    assert not res.passed
    assert any("grain direction lock" in e for e in res.errors)
    assert any("overlap or kerf violation" in e for e in res.errors)
    assert any("guillotine cut sequence" in e for e in res.errors)


def test_2d_non_overlapping_non_guillotine_pinwheel_layout_is_rejected() -> None:
    """
    Classic 5-piece pinwheel layout on 100x100mm sheet:
    Zero overlap and 100% area coverage, yet NO edge-to-edge guillotine cut exists!
    Both guillotine reconstruction and independent validation MUST reject it.
    """
    req = Solve2DRequest(
        stocks=[StockSheet2D(id="S100", width_mm=100, height_mm=100, quantity=1)],
        orders=[
            OrderItem2D(id="A", width_mm=60, height_mm=40, quantity=2, allow_rotation=True),
            OrderItem2D(id="B", width_mm=40, height_mm=60, quantity=2, allow_rotation=True),
            OrderItem2D(id="C", width_mm=20, height_mm=20, quantity=1, allow_rotation=True),
        ],
        constraints=MachineConstraints2D(kerf_mm=0.0, edge_trim_mm=0.0),
    )

    # 1. Reconstructor cannot find any valid guillotine cut sequence
    raw_pinwheel = [
        _RawPlaced("A", "A1", 0, 0, 600, 400, False),
        _RawPlaced("B", "B1", 600, 0, 400, 600, False),
        _RawPlaced("A", "A2", 400, 600, 600, 400, False),
        _RawPlaced("B", "B2", 0, 400, 400, 600, False),
        _RawPlaced("C", "C1", 400, 400, 200, 200, False),
    ]
    ok = _reconstruct_guillotine_cuts(
        _FreeRect("S0", 0, 0, 1000, 1000),
        raw_pinwheel,
        kerf=0,
        id_gen=_NodeIdGen(),
        steps=[],
        placed_out=[],
        offcuts_out=[],
    )
    assert ok is False

    # 2. Independent validator rejects the non-overlapping pinwheel layout
    pinwheel_pattern = CuttingPattern2D(
        pattern_index=1,
        stock_id="S100",
        stock_width_mm=100,
        stock_height_mm=100,
        is_remnant_stock=False,
        pieces=[
            PlacedPiece2D(order_item_id="A", label="A1", x_mm=0, y_mm=0, width_mm=60, height_mm=40, rotated=False),
            PlacedPiece2D(order_item_id="B", label="B1", x_mm=60, y_mm=0, width_mm=40, height_mm=60, rotated=False),
            PlacedPiece2D(order_item_id="A", label="A2", x_mm=40, y_mm=60, width_mm=60, height_mm=40, rotated=False),
            PlacedPiece2D(order_item_id="B", label="B2", x_mm=0, y_mm=40, width_mm=40, height_mm=60, rotated=False),
            PlacedPiece2D(order_item_id="C", label="C1", x_mm=40, y_mm=40, width_mm=20, height_mm=20, rotated=False),
        ],
        cut_steps=[],
        remnants=[],
        used_area_mm2=10000,
        reusable_remnant_area_mm2=0,
        scrap_waste_area_mm2=0,
        waste_percent=0.0,
        efficiency_percent=100.0,
    )
    res = validate_2d_solution(req, [pinwheel_pattern])
    assert not res.passed
    assert any("guillotine cut sequence" in e for e in res.errors)
