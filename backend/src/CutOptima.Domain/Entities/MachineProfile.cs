using CutOptima.Domain.Common;
using CutOptima.Domain.Enums;

namespace CutOptima.Domain.Entities;

public class MachineProfile : BaseEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public CuttingMode Mode { get; set; }
    public decimal KerfMm { get; set; }

    // 1D Roll Slitting constraints
    public decimal EdgeTrimLeftMm { get; set; }
    public decimal EdgeTrimRightMm { get; set; }
    public int MaxKnives { get; set; } = 8;
    public bool EdgeTrimsCountTowardMaxKnives { get; set; } = true;

    // 2D Guillotine Sheet Cutting constraints
    public decimal EdgeTrim2DMm { get; set; }

    // Remnant thresholds
    public decimal MinRemnantWidthMm { get; set; } = 300m;
    public decimal MinRemnantHeightMm { get; set; } = 300m;

    public ICollection<CuttingJob> CuttingJobs { get; set; } = new List<CuttingJob>();
}
