using CutOptima.Domain.Common;
using CutOptima.Domain.Enums;

namespace CutOptima.Domain.Entities;

public class StockItem : BaseEntity
{
    public string Code { get; set; } = string.Empty;
    public Guid MaterialTypeId { get; set; }
    public MaterialType MaterialType { get; set; } = null!;

    public CuttingMode Mode { get; set; }
    public decimal WidthMm { get; set; }

    /// <summary>Required for 2D sheets; null for 1D rolls.</summary>
    public decimal? HeightMm { get; set; }

    /// <summary>Required for 1D rolls (meters); null for 2D sheets.</summary>
    public decimal? RollLengthM { get; set; }

    public int Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public bool IsRemnant { get; set; }
    public StockStatus Status { get; set; } = StockStatus.Available;

    /// <summary>For generated remnants: the CuttingJob that produced this remnant.</summary>
    public Guid? SourceCuttingJobId { get; set; }
    public CuttingJob? SourceCuttingJob { get; set; }

    /// <summary>For generated remnants: the parent StockItem (mother roll/sheet) this remnant came from.</summary>
    public Guid? SourceStockItemId { get; set; }
    public StockItem? SourceStockItem { get; set; }

    public ICollection<CuttingPattern> CuttingPatterns { get; set; } = new List<CuttingPattern>();
    public ICollection<StockReservation> Reservations { get; set; } = new List<StockReservation>();
    public ICollection<StockMovement> Movements { get; set; } = new List<StockMovement>();
}
