using System.Text.Json.Serialization;

namespace CutOptima.Application.SolverContracts;

public sealed class SolverUnfulfilledOrder
{
    [JsonPropertyName("order_item_id")] public string OrderItemId { get; set; } = string.Empty;
    [JsonPropertyName("requested_quantity")] public int RequestedQuantity { get; set; }
    [JsonPropertyName("fulfilled_quantity")] public int FulfilledQuantity { get; set; }
    [JsonPropertyName("unfulfilled_quantity")] public int UnfulfilledQuantity { get; set; }
}

public sealed class SolverSanityCheckResult
{
    [JsonPropertyName("passed")] public bool Passed { get; set; }
    [JsonPropertyName("errors")] public List<string> Errors { get; set; } = [];
}

public sealed class SolverBaselineComparison
{
    [JsonPropertyName("comparable")] public bool Comparable { get; set; }
    [JsonPropertyName("incomparable_reason")] public string? IncomparableReason { get; set; }
    [JsonPropertyName("baseline_fulfilled_quantity")] public int BaselineFulfilledQuantity { get; set; }
    [JsonPropertyName("optimized_fulfilled_quantity")] public int OptimizedFulfilledQuantity { get; set; }
    [JsonPropertyName("baseline_fulfilled_by_item")] public Dictionary<string, int> BaselineFulfilledByItem { get; set; } = [];
    [JsonPropertyName("optimized_fulfilled_by_item")] public Dictionary<string, int> OptimizedFulfilledByItem { get; set; } = [];
    [JsonPropertyName("baseline_stock_used")] public int BaselineStockUsed { get; set; }
    [JsonPropertyName("optimized_stock_used")] public int OptimizedStockUsed { get; set; }
    [JsonPropertyName("baseline_waste_percent")] public decimal BaselineWastePercent { get; set; }
    [JsonPropertyName("optimized_waste_percent")] public decimal OptimizedWastePercent { get; set; }
    [JsonPropertyName("waste_reduction_percent")] public decimal? WasteReductionPercent { get; set; }
    [JsonPropertyName("baseline_total_cost")] public decimal BaselineTotalCost { get; set; }
    [JsonPropertyName("optimized_total_cost")] public decimal OptimizedTotalCost { get; set; }
    [JsonPropertyName("cost_savings")] public decimal? CostSavings { get; set; }
    [JsonPropertyName("cost_savings_percent")] public decimal? CostSavingsPercent { get; set; }
}

// ---------------- 1D Contracts ----------------

public sealed class SolverStockRoll1D
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("width_mm")] public decimal WidthMm { get; set; }
    [JsonPropertyName("length_m")] public decimal LengthM { get; set; }
    [JsonPropertyName("quantity")] public int Quantity { get; set; }
    [JsonPropertyName("unit_cost")] public decimal UnitCost { get; set; }
    [JsonPropertyName("is_remnant")] public bool IsRemnant { get; set; }
}

public sealed class SolverOrderItem1D
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    [JsonPropertyName("width_mm")] public decimal WidthMm { get; set; }
    [JsonPropertyName("quantity")] public int Quantity { get; set; }
    [JsonPropertyName("required_length_m")] public decimal? RequiredLengthM { get; set; }
    [JsonPropertyName("priority")] public int Priority { get; set; } = 1;
}

public sealed class SolverMachineConstraints1D
{
    [JsonPropertyName("edge_trim_left_mm")] public decimal EdgeTrimLeftMm { get; set; }
    [JsonPropertyName("edge_trim_right_mm")] public decimal EdgeTrimRightMm { get; set; }
    [JsonPropertyName("kerf_mm")] public decimal KerfMm { get; set; }
    [JsonPropertyName("max_knives")] public int MaxKnives { get; set; }
    [JsonPropertyName("edge_trims_count_toward_max_knives")] public bool EdgeTrimsCountTowardMaxKnives { get; set; } = true;
    [JsonPropertyName("min_remnant_width_mm")] public decimal MinRemnantWidthMm { get; set; }
}

public sealed class Solver1DRequest
{
    [JsonPropertyName("stocks")] public List<SolverStockRoll1D> Stocks { get; set; } = [];
    [JsonPropertyName("orders")] public List<SolverOrderItem1D> Orders { get; set; } = [];
    [JsonPropertyName("constraints")] public SolverMachineConstraints1D Constraints { get; set; } = new();
    [JsonPropertyName("optimization_mode")] public string OptimizationMode { get; set; } = "min_waste";
    [JsonPropertyName("max_solve_seconds")] public decimal MaxSolveSeconds { get; set; } = 10m;
}

public sealed class SolverStripCut1D
{
    [JsonPropertyName("order_item_id")] public string OrderItemId { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    [JsonPropertyName("width_mm")] public decimal WidthMm { get; set; }
    [JsonPropertyName("x_start_mm")] public decimal XStartMm { get; set; }
    [JsonPropertyName("x_end_mm")] public decimal XEndMm { get; set; }
}

public sealed class SolverRemnant1D
{
    [JsonPropertyName("width_mm")] public decimal WidthMm { get; set; }
    [JsonPropertyName("x_start_mm")] public decimal XStartMm { get; set; }
    [JsonPropertyName("x_end_mm")] public decimal XEndMm { get; set; }
    [JsonPropertyName("source_stock_id")] public string SourceStockId { get; set; } = string.Empty;
}

public sealed class SolverCuttingPattern1D
{
    [JsonPropertyName("pattern_index")] public int PatternIndex { get; set; }
    [JsonPropertyName("pattern_signature")] public string PatternSignature { get; set; } = string.Empty;
    [JsonPropertyName("physical_setup_key")] public string PhysicalSetupKey { get; set; } = string.Empty;
    [JsonPropertyName("stock_id")] public string StockId { get; set; } = string.Empty;
    [JsonPropertyName("stock_width_mm")] public decimal StockWidthMm { get; set; }
    [JsonPropertyName("stock_length_m")] public decimal StockLengthM { get; set; }
    [JsonPropertyName("is_remnant_stock")] public bool IsRemnantStock { get; set; }
    [JsonPropertyName("repeat_count")] public int RepeatCount { get; set; }
    [JsonPropertyName("edge_trim_left_mm")] public decimal EdgeTrimLeftMm { get; set; }
    [JsonPropertyName("edge_trim_right_mm")] public decimal EdgeTrimRightMm { get; set; }
    [JsonPropertyName("strips")] public List<SolverStripCut1D> Strips { get; set; } = [];
    [JsonPropertyName("knife_positions_mm")] public List<decimal> KnifePositionsMm { get; set; } = [];
    [JsonPropertyName("knives_used")] public int KnivesUsed { get; set; }
    [JsonPropertyName("used_width_mm")] public decimal UsedWidthMm { get; set; }
    [JsonPropertyName("kerf_loss_mm")] public decimal KerfLossMm { get; set; }
    [JsonPropertyName("remnant")] public SolverRemnant1D? Remnant { get; set; }
    [JsonPropertyName("reusable_remnant_width_mm")] public decimal ReusableRemnantWidthMm { get; set; }
    [JsonPropertyName("scrap_waste_mm")] public decimal ScrapWasteMm { get; set; }
    [JsonPropertyName("waste_percent")] public decimal WastePercent { get; set; }
    [JsonPropertyName("efficiency_percent")] public decimal EfficiencyPercent { get; set; }
}

public sealed class Solver1DResponse
{
    [JsonPropertyName("status")] public string Status { get; set; } = string.Empty;
    [JsonPropertyName("status_reason")] public string StatusReason { get; set; } = string.Empty;
    [JsonPropertyName("time_limit_reached")] public bool TimeLimitReached { get; set; }
    [JsonPropertyName("solver_name")] public string SolverName { get; set; } = string.Empty;
    [JsonPropertyName("optimization_mode")] public string OptimizationMode { get; set; } = string.Empty;
    [JsonPropertyName("objective_priority")] public string ObjectivePriority { get; set; } = string.Empty;
    [JsonPropertyName("solve_time_ms")] public decimal SolveTimeMs { get; set; }
    [JsonPropertyName("total_rolls_used")] public int TotalRollsUsed { get; set; }
    [JsonPropertyName("unique_setups")] public int UniqueSetups { get; set; }
    [JsonPropertyName("knife_changes")] public int KnifeChanges { get; set; }
    [JsonPropertyName("total_scrap_waste_mm")] public decimal TotalScrapWasteMm { get; set; }
    [JsonPropertyName("total_reusable_remnant_mm")] public decimal TotalReusableRemnantMm { get; set; }
    [JsonPropertyName("total_waste_percent")] public decimal TotalWastePercent { get; set; }
    [JsonPropertyName("total_efficiency_percent")] public decimal TotalEfficiencyPercent { get; set; }
    [JsonPropertyName("total_cost")] public decimal TotalCost { get; set; }
    [JsonPropertyName("patterns")] public List<SolverCuttingPattern1D> Patterns { get; set; } = [];
    [JsonPropertyName("remnants_generated")] public List<SolverRemnant1D> RemnantsGenerated { get; set; } = [];
    [JsonPropertyName("unfulfilled_orders")] public List<SolverUnfulfilledOrder> UnfulfilledOrders { get; set; } = [];
    [JsonPropertyName("baseline_comparison")] public SolverBaselineComparison BaselineComparison { get; set; } = new();
    [JsonPropertyName("sanity_check")] public SolverSanityCheckResult SanityCheck { get; set; } = new();
}

// ---------------- 2D Contracts ----------------

public sealed class SolverStockSheet2D
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("width_mm")] public decimal WidthMm { get; set; }
    [JsonPropertyName("height_mm")] public decimal HeightMm { get; set; }
    [JsonPropertyName("quantity")] public int Quantity { get; set; }
    [JsonPropertyName("unit_cost")] public decimal UnitCost { get; set; }
    [JsonPropertyName("is_remnant")] public bool IsRemnant { get; set; }
}

public sealed class SolverOrderItem2D
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    [JsonPropertyName("width_mm")] public decimal WidthMm { get; set; }
    [JsonPropertyName("height_mm")] public decimal HeightMm { get; set; }
    [JsonPropertyName("quantity")] public int Quantity { get; set; }
    [JsonPropertyName("allow_rotation")] public bool AllowRotation { get; set; } = true;
    [JsonPropertyName("priority")] public int Priority { get; set; } = 1;
}

public sealed class SolverMachineConstraints2D
{
    [JsonPropertyName("kerf_mm")] public decimal KerfMm { get; set; }
    [JsonPropertyName("edge_trim_mm")] public decimal EdgeTrimMm { get; set; }
    [JsonPropertyName("min_remnant_width_mm")] public decimal MinRemnantWidthMm { get; set; }
    [JsonPropertyName("min_remnant_height_mm")] public decimal MinRemnantHeightMm { get; set; }
}

public sealed class Solver2DRequest
{
    [JsonPropertyName("stocks")] public List<SolverStockSheet2D> Stocks { get; set; } = [];
    [JsonPropertyName("orders")] public List<SolverOrderItem2D> Orders { get; set; } = [];
    [JsonPropertyName("constraints")] public SolverMachineConstraints2D Constraints { get; set; } = new();
    [JsonPropertyName("optimization_mode")] public string OptimizationMode { get; set; } = "min_waste";
    [JsonPropertyName("max_solve_seconds")] public decimal MaxSolveSeconds { get; set; } = 10m;
}

public sealed class SolverGuillotineCutStep
{
    [JsonPropertyName("step_index")] public int StepIndex { get; set; }
    [JsonPropertyName("parent_node_id")] public string ParentNodeId { get; set; } = string.Empty;
    [JsonPropertyName("axis")] public string Axis { get; set; } = string.Empty;
    [JsonPropertyName("offset_mm")] public decimal OffsetMm { get; set; }
    [JsonPropertyName("position_mm")] public decimal PositionMm { get; set; }
    [JsonPropertyName("kerf_mm")] public decimal KerfMm { get; set; }
    [JsonPropertyName("child_a_id")] public string ChildAId { get; set; } = string.Empty;
    [JsonPropertyName("child_b_id")] public string? ChildBId { get; set; }
    [JsonPropertyName("child_a_width_mm")] public decimal ChildAWidthMm { get; set; }
    [JsonPropertyName("child_a_height_mm")] public decimal ChildAHeightMm { get; set; }
    [JsonPropertyName("child_b_width_mm")] public decimal? ChildBWidthMm { get; set; }
    [JsonPropertyName("child_b_height_mm")] public decimal? ChildBHeightMm { get; set; }
}

public sealed class SolverPlacedPiece2D
{
    [JsonPropertyName("order_item_id")] public string OrderItemId { get; set; } = string.Empty;
    [JsonPropertyName("label")] public string Label { get; set; } = string.Empty;
    [JsonPropertyName("node_id")] public string NodeId { get; set; } = string.Empty;
    [JsonPropertyName("x_mm")] public decimal XMm { get; set; }
    [JsonPropertyName("y_mm")] public decimal YMm { get; set; }
    [JsonPropertyName("width_mm")] public decimal WidthMm { get; set; }
    [JsonPropertyName("height_mm")] public decimal HeightMm { get; set; }
    [JsonPropertyName("rotated")] public bool Rotated { get; set; }
}

public sealed class SolverRemnant2D
{
    [JsonPropertyName("node_id")] public string NodeId { get; set; } = string.Empty;
    [JsonPropertyName("x_mm")] public decimal XMm { get; set; }
    [JsonPropertyName("y_mm")] public decimal YMm { get; set; }
    [JsonPropertyName("width_mm")] public decimal WidthMm { get; set; }
    [JsonPropertyName("height_mm")] public decimal HeightMm { get; set; }
    [JsonPropertyName("area_mm2")] public decimal AreaMm2 { get; set; }
    [JsonPropertyName("source_stock_id")] public string SourceStockId { get; set; } = string.Empty;
}

public sealed class SolverCuttingPattern2D
{
    [JsonPropertyName("pattern_index")] public int PatternIndex { get; set; }
    [JsonPropertyName("stock_id")] public string StockId { get; set; } = string.Empty;
    [JsonPropertyName("stock_width_mm")] public decimal StockWidthMm { get; set; }
    [JsonPropertyName("stock_height_mm")] public decimal StockHeightMm { get; set; }
    [JsonPropertyName("is_remnant_stock")] public bool IsRemnantStock { get; set; }
    [JsonPropertyName("pieces")] public List<SolverPlacedPiece2D> Pieces { get; set; } = [];
    [JsonPropertyName("cut_steps")] public List<SolverGuillotineCutStep> CutSteps { get; set; } = [];
    [JsonPropertyName("remnants")] public List<SolverRemnant2D> Remnants { get; set; } = [];
    [JsonPropertyName("used_area_mm2")] public decimal UsedAreaMm2 { get; set; }
    [JsonPropertyName("reusable_remnant_area_mm2")] public decimal ReusableRemnantAreaMm2 { get; set; }
    [JsonPropertyName("scrap_waste_area_mm2")] public decimal ScrapWasteAreaMm2 { get; set; }
    [JsonPropertyName("waste_percent")] public decimal WastePercent { get; set; }
    [JsonPropertyName("efficiency_percent")] public decimal EfficiencyPercent { get; set; }
}

public sealed class Solver2DResponse
{
    [JsonPropertyName("status")] public string Status { get; set; } = string.Empty;
    [JsonPropertyName("status_reason")] public string StatusReason { get; set; } = string.Empty;
    [JsonPropertyName("time_limit_reached")] public bool TimeLimitReached { get; set; }
    [JsonPropertyName("selected_strategy")] public string SelectedStrategy { get; set; } = string.Empty;
    [JsonPropertyName("optimization_mode")] public string OptimizationMode { get; set; } = string.Empty;
    [JsonPropertyName("objective_priority")] public string ObjectivePriority { get; set; } = string.Empty;
    [JsonPropertyName("solve_time_ms")] public decimal SolveTimeMs { get; set; }
    [JsonPropertyName("total_sheets_used")] public int TotalSheetsUsed { get; set; }
    [JsonPropertyName("total_scrap_waste_area_mm2")] public decimal TotalScrapWasteAreaMm2 { get; set; }
    [JsonPropertyName("total_reusable_remnant_area_mm2")] public decimal TotalReusableRemnantAreaMm2 { get; set; }
    [JsonPropertyName("total_waste_percent")] public decimal TotalWastePercent { get; set; }
    [JsonPropertyName("total_efficiency_percent")] public decimal TotalEfficiencyPercent { get; set; }
    [JsonPropertyName("total_cost")] public decimal TotalCost { get; set; }
    [JsonPropertyName("patterns")] public List<SolverCuttingPattern2D> Patterns { get; set; } = [];
    [JsonPropertyName("remnants_generated")] public List<SolverRemnant2D> RemnantsGenerated { get; set; } = [];
    [JsonPropertyName("unfulfilled_orders")] public List<SolverUnfulfilledOrder> UnfulfilledOrders { get; set; } = [];
    [JsonPropertyName("baseline_comparison")] public SolverBaselineComparison BaselineComparison { get; set; } = new();
    [JsonPropertyName("sanity_check")] public SolverSanityCheckResult SanityCheck { get; set; } = new();
}
