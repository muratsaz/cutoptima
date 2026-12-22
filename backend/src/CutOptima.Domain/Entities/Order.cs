using CutOptima.Domain.Common;
using CutOptima.Domain.Enums;

namespace CutOptima.Domain.Entities;

public class Order : BaseEntity
{
    public string OrderNumber { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public DateTime DueDateUtc { get; set; }
    public Guid MaterialTypeId { get; set; }
    public MaterialType MaterialType { get; set; } = null!;
    public CuttingMode Mode { get; set; }
    public string? Notes { get; set; }

    public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();
}

public class OrderItem : BaseEntity
{
    public Guid OrderId { get; set; }
    public Order Order { get; set; } = null!;

    public string Label { get; set; } = string.Empty;
    public decimal WidthMm { get; set; }

    /// <summary>Required for 2D orders; null for 1D orders.</summary>
    public decimal? HeightMm { get; set; }

    /// <summary>Optional target roll length in meters for 1D orders (matches Phase 1 required_length_m).</summary>
    public decimal? RequiredLengthM { get; set; }

    public int Quantity { get; set; }

    /// <summary>2D grain direction control: false locks orientation (no 90 deg rotation).</summary>
    public bool AllowRotation { get; set; } = true;

    public int Priority { get; set; } = 1;
}
