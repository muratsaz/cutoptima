from typing import Literal
from pydantic import BaseModel, Field, model_validator

from app.models.common import (
    BaselineComparison,
    OptimizationMode,
    SanityCheckResult,
    SolveStatus,
    UnfulfilledOrder,
)


class StockSheet2D(BaseModel):
    id: str = Field(..., min_length=1)
    width_mm: float = Field(..., gt=0)
    height_mm: float = Field(..., gt=0)
    quantity: int = Field(..., ge=1)
    unit_cost: float = Field(default=0.0, ge=0)
    is_remnant: bool = Field(default=False)


class OrderItem2D(BaseModel):
    id: str = Field(..., min_length=1)
    label: str = Field(default="")
    width_mm: float = Field(..., gt=0)
    height_mm: float = Field(..., gt=0)
    quantity: int = Field(..., ge=1)
    allow_rotation: bool = Field(
        default=True,
        description="False enforces grain/pattern direction lock (no 90 deg rotation).",
    )
    priority: int = Field(default=1, ge=1)


class MachineConstraints2D(BaseModel):
    kerf_mm: float = Field(default=4.0, ge=0)
    edge_trim_mm: float = Field(default=0.0, ge=0)
    min_remnant_width_mm: float = Field(default=300.0, ge=0)
    min_remnant_height_mm: float = Field(default=300.0, ge=0)


class Solve2DRequest(BaseModel):
    stocks: list[StockSheet2D] = Field(..., min_length=1)
    orders: list[OrderItem2D] = Field(..., min_length=1)
    constraints: MachineConstraints2D = Field(default_factory=MachineConstraints2D)
    optimization_mode: OptimizationMode = Field(default=OptimizationMode.MIN_WASTE)
    max_solve_seconds: float = Field(default=10.0, gt=0, le=120.0)

    @model_validator(mode="after")
    def validate_unique_ids(self) -> "Solve2DRequest":
        stock_ids = [s.id for s in self.stocks]
        if len(stock_ids) != len(set(stock_ids)):
            raise ValueError("Stock IDs must be unique.")
        order_ids = [o.id for o in self.orders]
        if len(order_ids) != len(set(order_ids)):
            raise ValueError("Order item IDs must be unique.")
        return self


class GuillotineCutStep(BaseModel):
    step_index: int = Field(..., ge=1)
    parent_node_id: str
    axis: Literal["vertical", "horizontal"]
    offset_mm: float = Field(..., gt=0, description="Cut offset from parent sub-sheet's left (vertical) or bottom (horizontal) edge.")
    position_mm: float = Field(..., gt=0, description="Absolute cut coordinate on the mother sheet.")
    kerf_mm: float = Field(..., ge=0)
    child_a_id: str = Field(..., description="Left (vertical) or bottom (horizontal) resulting sub-sheet ID.")
    child_b_id: str | None = Field(default=None, description="Right (vertical) or top (horizontal) resulting sub-sheet ID.")
    child_a_width_mm: float = Field(..., gt=0)
    child_a_height_mm: float = Field(..., gt=0)
    child_b_width_mm: float | None = Field(default=None)
    child_b_height_mm: float | None = Field(default=None)


class PlacedPiece2D(BaseModel):
    order_item_id: str
    label: str
    node_id: str = Field(default="", description="Leaf node ID produced by the guillotine cut sequence.")
    x_mm: float
    y_mm: float
    width_mm: float
    height_mm: float
    rotated: bool


class Remnant2D(BaseModel):
    node_id: str = Field(default="", description="Leaf node ID produced by the guillotine cut sequence.")
    x_mm: float
    y_mm: float
    width_mm: float
    height_mm: float
    area_mm2: float
    source_stock_id: str


class CuttingPattern2D(BaseModel):
    pattern_index: int
    stock_id: str
    stock_width_mm: float
    stock_height_mm: float
    is_remnant_stock: bool
    pieces: list[PlacedPiece2D]
    cut_steps: list[GuillotineCutStep] = Field(default_factory=list)
    remnants: list[Remnant2D]
    used_area_mm2: float
    reusable_remnant_area_mm2: float
    scrap_waste_area_mm2: float
    waste_percent: float = Field(..., description="Scrap waste as % of sheet area (excludes reusable remnants).")
    efficiency_percent: float = Field(..., description="(Used area + reusable remnant area) as % of sheet area.")


class StrategySummary(BaseModel):
    strategy_name: str
    sheets_used: int
    fulfilled_quantity: int
    waste_percent: float
    total_cost: float


class Solve2DResponse(BaseModel):
    status: SolveStatus
    status_reason: str = Field(default="")
    time_limit_reached: bool = Field(default=False)
    selected_strategy: str
    strategies_evaluated: list[StrategySummary]
    optimization_mode: OptimizationMode
    objective_priority: str
    queue_time_ms: float = Field(default=0.0, ge=0.0)
    solve_time_ms: float
    total_sheets_used: int
    total_scrap_waste_area_mm2: float
    total_reusable_remnant_area_mm2: float
    total_waste_percent: float
    total_efficiency_percent: float
    total_cost: float
    patterns: list[CuttingPattern2D]
    remnants_generated: list[Remnant2D]
    unfulfilled_orders: list[UnfulfilledOrder] = Field(default_factory=list)
    baseline_comparison: BaselineComparison
    sanity_check: SanityCheckResult
