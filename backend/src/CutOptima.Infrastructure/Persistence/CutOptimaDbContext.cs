using CutOptima.Application.Common.Interfaces;
using CutOptima.Domain.Entities;
using CutOptima.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CutOptima.Infrastructure.Persistence;

public sealed class CutOptimaDbContext(DbContextOptions<CutOptimaDbContext> options)
    : DbContext(options), IApplicationDbContext
{
    public DbSet<MaterialType> MaterialTypes => Set<MaterialType>();
    public DbSet<MachineProfile> MachineProfiles => Set<MachineProfile>();
    public DbSet<StockItem> StockItems => Set<StockItem>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<CuttingJob> CuttingJobs => Set<CuttingJob>();
    public DbSet<CuttingPattern> CuttingPatterns => Set<CuttingPattern>();
    public DbSet<StockReservation> StockReservations => Set<StockReservation>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public Task<int> TryConsumeRefreshTokenAsync(
        string tokenHash,
        string replacedByTokenHash,
        DateTime nowUtc,
        CancellationToken cancellationToken = default) =>
        RefreshTokens
            .Where(rt => rt.TokenHash == tokenHash && rt.RevokedAtUtc == null && rt.ExpiresAtUtc > nowUtc)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(rt => rt.RevokedAtUtc, nowUtc)
                .SetProperty(rt => rt.ReplacedByTokenHash, replacedByTokenHash)
                .SetProperty(rt => rt.UpdatedAtUtc, nowUtc), cancellationToken);

    public Task<int> TryTransitionProductionStatusAsync(
        Guid jobId,
        ProductionStatus expectedCurrent,
        ProductionStatus nextStatus,
        Guid userId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (nextStatus == ProductionStatus.Approved)
        {
            return CuttingJobs
                .Where(j => j.Id == jobId && j.ProductionStatus == expectedCurrent)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(j => j.ProductionStatus, nextStatus)
                    .SetProperty(j => j.ApprovedByUserId, userId)
                    .SetProperty(j => j.ApprovedAtUtc, nowUtc)
                    .SetProperty(j => j.UpdatedAtUtc, nowUtc), cancellationToken);
        }

        if (nextStatus == ProductionStatus.Draft)
        {
            return CuttingJobs
                .Where(j => j.Id == jobId && j.ProductionStatus == expectedCurrent)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(j => j.ProductionStatus, nextStatus)
                    .SetProperty(j => j.ApprovedByUserId, (Guid?)null)
                    .SetProperty(j => j.ApprovedAtUtc, (DateTime?)null)
                    .SetProperty(j => j.UpdatedAtUtc, nowUtc), cancellationToken);
        }

        return CuttingJobs
            .Where(j => j.Id == jobId && j.ProductionStatus == expectedCurrent)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(j => j.ProductionStatus, nextStatus)
                .SetProperty(j => j.ExecutedByUserId, userId)
                .SetProperty(j => j.ExecutedAtUtc, nowUtc)
                .SetProperty(j => j.UpdatedAtUtc, nowUtc), cancellationToken);
    }

    public Task<StockItem?> GetStockItemForUpdateAsync(
        Guid stockItemId,
        CancellationToken cancellationToken = default) =>
        StockItems
            .FromSqlInterpolated($"SELECT * FROM [StockItems] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {stockItemId}")
            .Include(s => s.MaterialType)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<int> TryDecrementAvailableStockAsync(
        Guid stockItemId,
        int requiredQuantity,
        DateTime nowUtc,
        CancellationToken cancellationToken = default) =>
        StockItems
            .Where(s => s.Id == stockItemId
                        && s.Status == StockStatus.Available
                        && s.Quantity >= requiredQuantity)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(s => s.Quantity, s => s.Quantity - requiredQuantity)
                .SetProperty(s => s.UpdatedAtUtc, nowUtc), cancellationToken);

    public Task<int> TryIncrementAvailableStockAsync(
        Guid stockItemId,
        int releaseQuantity,
        DateTime nowUtc,
        CancellationToken cancellationToken = default) =>
        StockItems
            .Where(s => s.Id == stockItemId)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(s => s.Quantity, s => s.Quantity + releaseQuantity)
                .SetProperty(s => s.Status, StockStatus.Available)
                .SetProperty(s => s.UpdatedAtUtc, nowUtc), cancellationToken);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CutOptimaDbContext).Assembly);
    }
}
