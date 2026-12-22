using CutOptima.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CutOptima.Infrastructure.Persistence.Configurations;

public sealed class MaterialTypeConfiguration : IEntityTypeConfiguration<MaterialType>
{
    public void Configure(EntityTypeBuilder<MaterialType> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasMaxLength(50).IsRequired();
        b.HasIndex(x => x.Code).IsUnique();
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.Property(x => x.UnitPrice).HasPrecision(18, 4);
        b.Property(x => x.ThicknessOrGrammage).HasPrecision(18, 4);
        b.Property(x => x.Unit).HasMaxLength(20).IsRequired();
        b.Property(x => x.Description).HasMaxLength(500);
    }
}

public sealed class MachineProfileConfiguration : IEntityTypeConfiguration<MachineProfile>
{
    public void Configure(EntityTypeBuilder<MachineProfile> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasMaxLength(50).IsRequired();
        b.HasIndex(x => x.Code).IsUnique();
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.Property(x => x.KerfMm).HasPrecision(18, 4);
        b.Property(x => x.EdgeTrimLeftMm).HasPrecision(18, 4);
        b.Property(x => x.EdgeTrimRightMm).HasPrecision(18, 4);
        b.Property(x => x.EdgeTrim2DMm).HasPrecision(18, 4);
        b.Property(x => x.MinRemnantWidthMm).HasPrecision(18, 4);
        b.Property(x => x.MinRemnantHeightMm).HasPrecision(18, 4);
    }
}

public sealed class StockItemConfiguration : IEntityTypeConfiguration<StockItem>
{
    public void Configure(EntityTypeBuilder<StockItem> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Code).HasMaxLength(60).IsRequired();
        b.HasIndex(x => x.Code).IsUnique();
        b.Property(x => x.WidthMm).HasPrecision(18, 4);
        b.Property(x => x.HeightMm).HasPrecision(18, 4);
        b.Property(x => x.RollLengthM).HasPrecision(18, 4);
        b.Property(x => x.UnitCost).HasPrecision(18, 4);

        b.HasOne(x => x.MaterialType)
            .WithMany(m => m.StockItems)
            .HasForeignKey(x => x.MaterialTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        b.HasOne(x => x.SourceCuttingJob)
            .WithMany()
            .HasForeignKey(x => x.SourceCuttingJobId)
            .OnDelete(DeleteBehavior.NoAction);

        b.HasOne(x => x.SourceStockItem)
            .WithMany()
            .HasForeignKey(x => x.SourceStockItemId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}

public sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.OrderNumber).HasMaxLength(60).IsRequired();
        b.HasIndex(x => x.OrderNumber).IsUnique();
        b.Property(x => x.CustomerName).HasMaxLength(150).IsRequired();
        b.Property(x => x.Notes).HasMaxLength(1000);

        b.HasOne(x => x.MaterialType)
            .WithMany(m => m.Orders)
            .HasForeignKey(x => x.MaterialTypeId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Label).HasMaxLength(150).IsRequired();
        b.Property(x => x.WidthMm).HasPrecision(18, 4);
        b.Property(x => x.HeightMm).HasPrecision(18, 4);
        b.Property(x => x.RequiredLengthM).HasPrecision(18, 4);

        b.HasOne(x => x.Order)
            .WithMany(o => o.Items)
            .HasForeignKey(x => x.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class CuttingJobConfiguration : IEntityTypeConfiguration<CuttingJob>
{
    public void Configure(EntityTypeBuilder<CuttingJob> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.JobNumber).HasMaxLength(80).IsRequired();
        b.HasIndex(x => x.JobNumber).IsUnique();
        b.Property(x => x.StatusReason).HasMaxLength(1000);
        b.Property(x => x.SelectedStrategy).HasMaxLength(150);
        b.Property(x => x.ObjectivePriority).HasMaxLength(500);
        b.Property(x => x.BaselineIncomparableReason).HasMaxLength(500);

        b.Property(x => x.MaxSolveSeconds).HasPrecision(18, 4);
        b.Property(x => x.SolveTimeMs).HasPrecision(18, 4);
        b.Property(x => x.TotalScrapWaste).HasPrecision(18, 4);
        b.Property(x => x.TotalReusableRemnant).HasPrecision(18, 4);
        b.Property(x => x.TotalWastePercent).HasPrecision(18, 4);
        b.Property(x => x.TotalEfficiencyPercent).HasPrecision(18, 4);
        b.Property(x => x.TotalCost).HasPrecision(18, 4);
        b.Property(x => x.BaselineWastePercent).HasPrecision(18, 4);
        b.Property(x => x.WasteReductionPercent).HasPrecision(18, 4);
        b.Property(x => x.BaselineTotalCost).HasPrecision(18, 4);
        b.Property(x => x.CostSavings).HasPrecision(18, 4);
        b.Property(x => x.CostSavingsPercent).HasPrecision(18, 4);

        b.HasOne(x => x.MachineProfile)
            .WithMany(m => m.CuttingJobs)
            .HasForeignKey(x => x.MachineProfileId)
            .OnDelete(DeleteBehavior.Restrict);

        b.HasOne(x => x.CreatedByUser)
            .WithMany(u => u.CuttingJobs)
            .HasForeignKey(x => x.CreatedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        b.HasOne(x => x.ApprovedByUser)
            .WithMany()
            .HasForeignKey(x => x.ApprovedByUserId)
            .OnDelete(DeleteBehavior.NoAction);

        b.HasOne(x => x.ExecutedByUser)
            .WithMany()
            .HasForeignKey(x => x.ExecutedByUserId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}

public sealed class CuttingPatternConfiguration : IEntityTypeConfiguration<CuttingPattern>
{
    public void Configure(EntityTypeBuilder<CuttingPattern> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.StockCode).HasMaxLength(60).IsRequired();
        b.Property(x => x.PatternSignature).HasMaxLength(300).IsRequired();
        b.Property(x => x.PhysicalSetupKey).HasMaxLength(300);
        b.Property(x => x.StockWidthMm).HasPrecision(18, 4);
        b.Property(x => x.StockHeightMm).HasPrecision(18, 4);
        b.Property(x => x.StockLengthM).HasPrecision(18, 4);
        b.Property(x => x.WastePercent).HasPrecision(18, 4);
        b.Property(x => x.EfficiencyPercent).HasPrecision(18, 4);

        b.HasOne(x => x.CuttingJob)
            .WithMany(j => j.Patterns)
            .HasForeignKey(x => x.CuttingJobId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(x => x.StockItem)
            .WithMany(s => s.CuttingPatterns)
            .HasForeignKey(x => x.StockItemId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Username).HasMaxLength(100).IsRequired();
        b.HasIndex(x => x.Username).IsUnique();
        b.Property(x => x.Email).HasMaxLength(200).IsRequired();
        b.HasIndex(x => x.Email).IsUnique();
        b.Property(x => x.FullName).HasMaxLength(150).IsRequired();
        b.Property(x => x.PasswordHash).HasMaxLength(500).IsRequired();
    }
}

public sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
        b.HasIndex(x => x.TokenHash).IsUnique();
        b.Property(x => x.ReplacedByTokenHash).HasMaxLength(128);

        b.HasOne(x => x.User)
            .WithMany(u => u.RefreshTokens)
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StockReservationConfiguration : IEntityTypeConfiguration<StockReservation>
{
    public void Configure(EntityTypeBuilder<StockReservation> b)
    {
        b.HasKey(x => x.Id);
        b.HasIndex(x => new { x.CuttingJobId, x.StockItemId }).IsUnique();

        b.HasOne(x => x.CuttingJob)
            .WithMany(j => j.Reservations)
            .HasForeignKey(x => x.CuttingJobId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(x => x.StockItem)
            .WithMany(s => s.Reservations)
            .HasForeignKey(x => x.StockItemId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Notes).HasMaxLength(500);

        b.HasOne(x => x.CuttingJob)
            .WithMany(j => j.StockMovements)
            .HasForeignKey(x => x.CuttingJobId)
            .OnDelete(DeleteBehavior.Cascade);

        b.HasOne(x => x.StockItem)
            .WithMany(s => s.Movements)
            .HasForeignKey(x => x.StockItemId)
            .OnDelete(DeleteBehavior.Restrict);

        b.HasOne(x => x.SourceStockItem)
            .WithMany()
            .HasForeignKey(x => x.SourceStockItemId)
            .OnDelete(DeleteBehavior.NoAction);

        b.HasOne(x => x.PerformedByUser)
            .WithMany()
            .HasForeignKey(x => x.PerformedByUserId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
