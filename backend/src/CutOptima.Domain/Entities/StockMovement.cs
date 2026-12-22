using CutOptima.Domain.Common;
using CutOptima.Domain.Enums;

namespace CutOptima.Domain.Entities;

public class StockReservation : BaseEntity
{
    public Guid CuttingJobId { get; set; }
    public CuttingJob CuttingJob { get; set; } = null!;

    public Guid StockItemId { get; set; }
    public StockItem StockItem { get; set; } = null!;

    public int Quantity { get; set; }
    public StockReservationStatus Status { get; set; } = StockReservationStatus.Reserved;

    public DateTime ReservedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ConsumedAtUtc { get; set; }
}

public class StockMovement : BaseEntity
{
    public Guid CuttingJobId { get; set; }
    public CuttingJob CuttingJob { get; set; } = null!;

    public Guid StockItemId { get; set; }
    public StockItem StockItem { get; set; } = null!;

    public StockMovementType MovementType { get; set; }
    public int Quantity { get; set; }

    /// <summary>For RemnantCreated movements, links to the parent mother roll/sheet.</summary>
    public Guid? SourceStockItemId { get; set; }
    public StockItem? SourceStockItem { get; set; }

    public Guid PerformedByUserId { get; set; }
    public User PerformedByUser { get; set; } = null!;

    public string Notes { get; set; } = string.Empty;
    public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;
}
