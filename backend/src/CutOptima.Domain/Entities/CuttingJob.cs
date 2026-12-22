using CutOptima.Domain.Common;
using CutOptima.Domain.Enums;

namespace CutOptima.Domain.Entities;

public class CuttingJob : BaseEntity
{
    public string JobNumber { get; set; } = string.Empty;
    public Guid MachineProfileId { get; set; }
    public MachineProfile MachineProfile { get; set; } = null!;

    public Guid CreatedByUserId { get; set; }
    public User CreatedByUser { get; set; } = null!;

    public CuttingMode Mode { get; set; }
    public OptimizationMode OptimizationMode { get; set; }
    public decimal MaxSolveSeconds { get; set; } = 10m;

    public CuttingJobStatus JobStatus { get; set; } = CuttingJobStatus.Pending;
    public ProductionStatus ProductionStatus { get; set; } = ProductionStatus.Draft;
    public Guid? ApprovedByUserId { get; set; }
    public User? ApprovedByUser { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public Guid? ExecutedByUserId { get; set; }
    public User? ExecutedByUser { get; set; }
    public DateTime? ExecutedAtUtc { get; set; }

    public SolverOutcomeStatus SolverStatus { get; set; } = SolverOutcomeStatus.Pending;
    public string StatusReason { get; set; } = string.Empty;
    public bool TimeLimitReached { get; set; }
    public string SelectedStrategy { get; set; } = string.Empty;
    public string ObjectivePriority { get; set; } = string.Empty;
    public decimal SolveTimeMs { get; set; }

    public int TotalStockUsed { get; set; }
    public int? UniqueSetups { get; set; }
    public int? KnifeChanges { get; set; }
    public decimal TotalScrapWaste { get; set; }
    public decimal TotalReusableRemnant { get; set; }
    public decimal TotalWastePercent { get; set; }
    public decimal TotalEfficiencyPercent { get; set; }
    public decimal TotalCost { get; set; }

    // Fair Baseline KPI Comparison (null savings when BaselineComparable == false)
    public bool BaselineComparable { get; set; }
    public string? BaselineIncomparableReason { get; set; }
    public int BaselineStockUsed { get; set; }
    public decimal BaselineWastePercent { get; set; }
    public decimal? WasteReductionPercent { get; set; }
    public decimal BaselineTotalCost { get; set; }
    public decimal? CostSavings { get; set; }
    public decimal? CostSavingsPercent { get; set; }

    public bool SanityCheckPassed { get; set; }
    public string SanityCheckErrorsJson { get; set; } = "[]";

    // Full audit & replay JSON snapshots
    public string RequestPayloadJson { get; set; } = "{}";
    public string BaselineComparisonJson { get; set; } = "{}";
    public string UnfulfilledOrdersJson { get; set; } = "[]";
    public string RemnantsGeneratedJson { get; set; } = "[]";

    public ICollection<CuttingPattern> Patterns { get; set; } = new List<CuttingPattern>();
    public ICollection<StockReservation> Reservations { get; set; } = new List<StockReservation>();
    public ICollection<StockMovement> StockMovements { get; set; } = new List<StockMovement>();
}

public class CuttingPattern : BaseEntity
{
    public Guid CuttingJobId { get; set; }
    public CuttingJob CuttingJob { get; set; } = null!;

    public Guid? StockItemId { get; set; }
    public StockItem? StockItem { get; set; }
    public string StockCode { get; set; } = string.Empty;

    public int PatternIndex { get; set; }
    public string PatternSignature { get; set; } = string.Empty;
    public string? PhysicalSetupKey { get; set; }
    public int RepeatCount { get; set; } = 1;

    public decimal StockWidthMm { get; set; }
    public decimal? StockHeightMm { get; set; }
    public decimal? StockLengthM { get; set; }
    public bool IsRemnantStock { get; set; }

    public int? KnivesUsed { get; set; }
    public decimal WastePercent { get; set; }
    public decimal EfficiencyPercent { get; set; }

    /// <summary>1D strips + knife positions OR 2D placed pieces JSON.</summary>
    public string LayoutJson { get; set; } = "[]";

    /// <summary>2D sequential guillotine cut steps JSON (empty array for 1D).</summary>
    public string CutStepsJson { get; set; } = "[]";

    /// <summary>Physical remnants generated from this pattern JSON.</summary>
    public string RemnantsJson { get; set; } = "[]";
}
