from pydantic import BaseModel, Field, model_validator

from app.models.common import (
    BaselineComparison,
    OptimizationMode,
    SanityCheckResult,
    SolveStatus,
    UnfulfilledOrder,
)


class StockRoll1D(BaseModel):
    id: str = Field(..., min_length=1)
    width_mm: float = Field(..., gt=0)
    length_m: float = Field(
        default=1000.0,
        gt=0,
        description=(
            "Roll length in meters. Child rolls slit from a mother roll share this exact length; "
            "1 pattern application consumes 1 mother roll of this length."
        ),
    )
    quantity: int = Field(..., ge=1)
    unit_cost: float = Field(default=0.0, ge=0)
    is_remnant: bool = Field(default=False)


class OrderItem1D(BaseModel):
    id: str = Field(..., min_length=1)
    label: str = Field(default="")
    width_mm: float = Field(..., gt=0)
    quantity: int = Field(..., ge=1, description="Number of child rolls requested.")
    required_length_m: float | None = Field(
        default=None,
        gt=0,
        description=(
            "Target roll length in meters. Required when stocks contain mixed roll lengths; "
            "if omitted on single-length stock sets, defaults to the common stock roll length."
        ),
    )
    priority: int = Field(default=1, ge=1)


class MachineConstraints1D(BaseModel):
    edge_trim_left_mm: float = Field(
        default=10.0,
        ge=0,
        description="Left edge trim width (includes the left trim knife kerf). Usable material starts at edge_trim_left_mm.",
    )
    edge_trim_right_mm: float = Field(
        default=10.0,
        ge=0,
        description="Right edge trim width (includes the right trim knife kerf). Usable material ends at width_mm - edge_trim_right_mm.",
    )
    kerf_mm: float = Field(default=0.0, ge=0)
    max_knives: int = Field(default=8, ge=1)
    edge_trims_count_toward_max_knives: bool = Field(
        default=True,
        description=(
            "If True, active left/right edge trim knives count toward max_knives. "
            "If False (dedicated fixed trimmers), only interior slitting knives count."
        ),
    )
    min_remnant_width_mm: float = Field(default=300.0, ge=0)


class Solve1DRequest(BaseModel):
    stocks: list[StockRoll1D] = Field(..., min_length=1)
    orders: list[OrderItem1D] = Field(..., min_length=1)
    constraints: MachineConstraints1D = Field(default_factory=MachineConstraints1D)
    optimization_mode: OptimizationMode = Field(default=OptimizationMode.MIN_WASTE)
    max_solve_seconds: float = Field(default=10.0, gt=0, le=120.0)

    @model_validator(mode="after")
    def validate_ids_and_roll_lengths(self) -> "Solve1DRequest":
        stock_ids = [s.id for s in self.stocks]
        if len(stock_ids) != len(set(stock_ids)):
            raise ValueError("Stock IDs must be unique.")
        order_ids = [o.id for o in self.orders]
        if len(order_ids) != len(set(order_ids)):
            raise ValueError("Order item IDs must be unique.")

        distinct_lengths = {round(s.length_m, 3) for s in self.stocks}
        if len(distinct_lengths) > 1:
            missing = [o.id for o in self.orders if o.required_length_m is None]
            if missing:
                raise ValueError(
                    "Mixed stock roll lengths detected "
                    f"({sorted(distinct_lengths)} m). Every order item must specify "
                    f"'required_length_m' (missing on: {missing})."
                )
        return self


class StripCut1D(BaseModel):
    order_item_id: str
    label: str
    width_mm: float
    x_start_mm: float
    x_end_mm: float


class Remnant1D(BaseModel):
    width_mm: float
    x_start_mm: float
    x_end_mm: float
    source_stock_id: str


class CuttingPattern1D(BaseModel):
    pattern_index: int
    pattern_signature: str
    physical_setup_key: str = Field(
        default="",
        description="Physical machine knife configuration signature (stock_width + sorted knife positions).",
    )
    stock_id: str
    stock_width_mm: float
    stock_length_m: float
    is_remnant_stock: bool
    repeat_count: int = Field(..., ge=1)
    edge_trim_left_mm: float
    edge_trim_right_mm: float
    strips: list[StripCut1D]
    knife_positions_mm: list[float]
    knives_used: int = Field(..., description="Active slitter knives counted against max_knives.")
    used_width_mm: float
    kerf_loss_mm: float
    remnant: Remnant1D | None = None
    reusable_remnant_width_mm: float = Field(
        ..., description="Width of physically separated reusable offcut (>= min_remnant_width_mm), excluded from scrap waste."
    )
    scrap_waste_mm: float = Field(
        ..., description="Unusable scrap width (edge trims + kerf + non-reusable/untrimmed leftover). Excludes reusable remnant."
    )
    waste_percent: float = Field(..., description="Scrap waste as % of stock width (excludes reusable remnant).")
    efficiency_percent: float = Field(
        ..., description="(Order width + reusable remnant width) as % of stock width."
    )


class Solve1DResponse(BaseModel):
    status: SolveStatus
    status_reason: str = Field(default="")
    time_limit_reached: bool = Field(default=False)
    solver_name: str
    optimization_mode: OptimizationMode
    objective_priority: str
    solve_time_ms: float
    total_rolls_used: int
    unique_setups: int
    knife_changes: int
    total_scrap_waste_mm: float
    total_reusable_remnant_mm: float
    total_waste_percent: float
    total_efficiency_percent: float
    total_cost: float
    patterns: list[CuttingPattern1D]
    remnants_generated: list[Remnant1D]
    unfulfilled_orders: list[UnfulfilledOrder] = Field(default_factory=list)
    baseline_comparison: BaselineComparison
    sanity_check: SanityCheckResult
