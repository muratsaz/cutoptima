using CutOptima.Domain.Entities;
using CutOptima.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace CutOptima.Application.Common.Interfaces;

public interface IApplicationDbContext
{
    DbSet<MaterialType> MaterialTypes { get; }
    DbSet<MachineProfile> MachineProfiles { get; }
    DbSet<StockItem> StockItems { get; }
    DbSet<Order> Orders { get; }
    DbSet<OrderItem> OrderItems { get; }
    DbSet<CuttingJob> CuttingJobs { get; }
    DbSet<CuttingPattern> CuttingPatterns { get; }
    DbSet<StockReservation> StockReservations { get; }
    DbSet<StockMovement> StockMovements { get; }
    DbSet<User> Users { get; }
    DbSet<RefreshToken> RefreshTokens { get; }
    DatabaseFacade Database { get; }

    Task<int> TryConsumeRefreshTokenAsync(
        string tokenHash,
        string replacedByTokenHash,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    Task<int> TryTransitionProductionStatusAsync(
        Guid jobId,
        ProductionStatus expectedCurrent,
        ProductionStatus nextStatus,
        Guid userId,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    Task<StockItem?> GetStockItemForUpdateAsync(
        Guid stockItemId,
        CancellationToken cancellationToken = default);

    Task<int> TryDecrementAvailableStockAsync(
        Guid stockItemId,
        int requiredQuantity,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    Task<int> TryIncrementAvailableStockAsync(
        Guid stockItemId,
        int releaseQuantity,
        DateTime nowUtc,
        CancellationToken cancellationToken = default);

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
