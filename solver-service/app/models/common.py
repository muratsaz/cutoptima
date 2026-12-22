from enum import Enum
from pydantic import BaseModel, Field


class OptimizationMode(str, Enum):
    MIN_WASTE = "min_waste"
    MIN_SETUPS = "min_setups"
    BALANCED = "balanced"


class SolveStatus(str, Enum):
    OPTIMAL = "OPTIMAL"
    FEASIBLE = "FEASIBLE"
    PARTIAL = "PARTIAL"
    INFEASIBLE = "INFEASIBLE"
    NO_SOLUTION_WITHIN_TIME_LIMIT = "NO_SOLUTION_WITHIN_TIME_LIMIT"
    NO_SOLUTION_FOUND = "NO_SOLUTION_FOUND"
    INVALID = "INVALID"


class UnfulfilledOrder(BaseModel):
    order_item_id: str
    requested_quantity: int = Field(..., ge=1)
    fulfilled_quantity: int = Field(..., ge=0)
    unfulfilled_quantity: int = Field(..., ge=1)


class SanityCheckResult(BaseModel):
    passed: bool
    errors: list[str] = Field(default_factory=list)


class BaselineComparison(BaseModel):
    comparable: bool = Field(
        ...,
        description=(
            "True only if baseline and optimized plans fulfilled the exact same quantity "
            "for every order_item_id."
        ),
    )
    incomparable_reason: str | None = Field(default=None)
    baseline_fulfilled_quantity: int = Field(..., ge=0)
    optimized_fulfilled_quantity: int = Field(..., ge=0)
    baseline_fulfilled_by_item: dict[str, int] = Field(default_factory=dict)
    optimized_fulfilled_by_item: dict[str, int] = Field(default_factory=dict)
    baseline_stock_used: int = Field(..., ge=0)
    optimized_stock_used: int = Field(..., ge=0)
    baseline_waste_percent: float = Field(..., ge=0.0, le=100.0)
    optimized_waste_percent: float = Field(..., ge=0.0, le=100.0)
    waste_reduction_percent: float | None = Field(
        default=None,
        description="Percentage points of scrap waste saved (only set when comparable=True).",
    )
    baseline_total_cost: float = Field(..., ge=0.0)
    optimized_total_cost: float = Field(..., ge=0.0)
    cost_savings: float | None = Field(
        default=None,
        description="Monetary savings (only set when comparable=True).",
    )
    cost_savings_percent: float | None = Field(
        default=None,
        description="Relative cost reduction percentage (only set when comparable=True).",
    )
