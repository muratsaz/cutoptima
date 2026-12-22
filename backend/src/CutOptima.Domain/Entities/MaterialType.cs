using CutOptima.Domain.Common;

namespace CutOptima.Domain.Entities;

public class MaterialType : BaseEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
    public decimal ThicknessOrGrammage { get; set; }
    public string Unit { get; set; } = "mm";
    public string? Description { get; set; }

    public ICollection<StockItem> StockItems { get; set; } = new List<StockItem>();
    public ICollection<Order> Orders { get; set; } = new List<Order>();
}
