using CutOptima.Application.Common.Exceptions;
using CutOptima.Application.Common.Interfaces;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Entities;
using CutOptima.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CutOptima.Application.Services;

public sealed class MaterialService(IApplicationDbContext db)
{
    public async Task<List<MaterialTypeDto>> GetAllAsync(CancellationToken ct = default) =>
        await db.MaterialTypes.AsNoTracking()
            .OrderBy(m => m.Code)
            .Select(m => new MaterialTypeDto(
                m.Id, m.Code, m.Name, m.UnitPrice, m.ThicknessOrGrammage, m.Unit, m.Description, m.CreatedAtUtc))
            .ToListAsync(ct);

    public async Task<MaterialTypeDto> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var m = await db.MaterialTypes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"MaterialType '{id}' not found.");
        return new MaterialTypeDto(m.Id, m.Code, m.Name, m.UnitPrice, m.ThicknessOrGrammage, m.Unit, m.Description, m.CreatedAtUtc);
    }

    public async Task<MaterialTypeDto> CreateAsync(CreateMaterialTypeRequest req, CancellationToken ct = default)
    {
        if (await db.MaterialTypes.AnyAsync(x => x.Code == req.Code, ct))
            throw new ConflictException($"MaterialType code '{req.Code}' already exists.");

        var entity = new MaterialType
        {
            Code = req.Code.Trim(),
            Name = req.Name.Trim(),
            UnitPrice = req.UnitPrice,
            ThicknessOrGrammage = req.ThicknessOrGrammage,
            Unit = req.Unit.Trim(),
            Description = req.Description
        };
        db.MaterialTypes.Add(entity);
        await db.SaveChangesAsync(ct);
        return new MaterialTypeDto(entity.Id, entity.Code, entity.Name, entity.UnitPrice, entity.ThicknessOrGrammage, entity.Unit, entity.Description, entity.CreatedAtUtc);
    }

    public async Task<MaterialTypeDto> UpdateAsync(Guid id, UpdateMaterialTypeRequest req, CancellationToken ct = default)
    {
        var entity = await db.MaterialTypes.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"MaterialType '{id}' not found.");

        entity.Name = req.Name.Trim();
        entity.UnitPrice = req.UnitPrice;
        entity.ThicknessOrGrammage = req.ThicknessOrGrammage;
        entity.Unit = req.Unit.Trim();
        entity.Description = req.Description;
        entity.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        return new MaterialTypeDto(entity.Id, entity.Code, entity.Name, entity.UnitPrice, entity.ThicknessOrGrammage, entity.Unit, entity.Description, entity.CreatedAtUtc);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await db.MaterialTypes.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"MaterialType '{id}' not found.");
        db.MaterialTypes.Remove(entity);
        await db.SaveChangesAsync(ct);
    }
}

public sealed class MachineProfileService(IApplicationDbContext db)
{
    public async Task<List<MachineProfileDto>> GetAllAsync(CancellationToken ct = default) =>
        await db.MachineProfiles.AsNoTracking()
            .OrderBy(m => m.Code)
            .Select(m => Map(m))
            .ToListAsync(ct);

    public async Task<MachineProfileDto> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var m = await db.MachineProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"MachineProfile '{id}' not found.");
        return Map(m);
    }

    public async Task<MachineProfileDto> CreateAsync(CreateMachineProfileRequest req, CancellationToken ct = default)
    {
        if (await db.MachineProfiles.AnyAsync(x => x.Code == req.Code, ct))
            throw new ConflictException($"MachineProfile code '{req.Code}' already exists.");

        var entity = new MachineProfile
        {
            Code = req.Code.Trim(),
            Name = req.Name.Trim(),
            Mode = req.Mode,
            KerfMm = req.KerfMm,
            EdgeTrimLeftMm = req.EdgeTrimLeftMm,
            EdgeTrimRightMm = req.EdgeTrimRightMm,
            MaxKnives = req.MaxKnives,
            EdgeTrimsCountTowardMaxKnives = req.EdgeTrimsCountTowardMaxKnives,
            EdgeTrim2DMm = req.EdgeTrim2DMm,
            MinRemnantWidthMm = req.MinRemnantWidthMm,
            MinRemnantHeightMm = req.MinRemnantHeightMm
        };
        db.MachineProfiles.Add(entity);
        await db.SaveChangesAsync(ct);
        return Map(entity);
    }

    public async Task<MachineProfileDto> UpdateAsync(Guid id, UpdateMachineProfileRequest req, CancellationToken ct = default)
    {
        var entity = await db.MachineProfiles.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"MachineProfile '{id}' not found.");

        entity.Name = req.Name.Trim();
        entity.KerfMm = req.KerfMm;
        entity.EdgeTrimLeftMm = req.EdgeTrimLeftMm;
        entity.EdgeTrimRightMm = req.EdgeTrimRightMm;
        entity.MaxKnives = req.MaxKnives;
        entity.EdgeTrimsCountTowardMaxKnives = req.EdgeTrimsCountTowardMaxKnives;
        entity.EdgeTrim2DMm = req.EdgeTrim2DMm;
        entity.MinRemnantWidthMm = req.MinRemnantWidthMm;
        entity.MinRemnantHeightMm = req.MinRemnantHeightMm;
        entity.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        return Map(entity);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await db.MachineProfiles.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"MachineProfile '{id}' not found.");
        db.MachineProfiles.Remove(entity);
        await db.SaveChangesAsync(ct);
    }

    private static MachineProfileDto Map(MachineProfile m) => new(
        m.Id, m.Code, m.Name, m.Mode, m.KerfMm, m.EdgeTrimLeftMm, m.EdgeTrimRightMm,
        m.MaxKnives, m.EdgeTrimsCountTowardMaxKnives, m.EdgeTrim2DMm, m.MinRemnantWidthMm, m.MinRemnantHeightMm);
}

public sealed class StockService(IApplicationDbContext db)
{
    public async Task<List<StockItemDto>> GetAllAsync(bool? isRemnant = null, CuttingMode? mode = null, CancellationToken ct = default)
    {
        var query = db.StockItems.AsNoTracking().Include(s => s.MaterialType).AsQueryable();
        if (isRemnant.HasValue)
            query = query.Where(s => s.IsRemnant == isRemnant.Value);
        if (mode.HasValue)
            query = query.Where(s => s.Mode == mode.Value);

        return await query.OrderBy(s => s.Code)
            .Select(s => Map(s))
            .ToListAsync(ct);
    }

    public async Task<StockItemDto> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var s = await db.StockItems.AsNoTracking().Include(x => x.MaterialType)
            .FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"StockItem '{id}' not found.");
        return Map(s);
    }

    public async Task<StockItemDto> CreateAsync(CreateStockItemRequest req, CancellationToken ct = default)
    {
        if (await db.StockItems.AnyAsync(x => x.Code == req.Code, ct))
            throw new ConflictException($"StockItem code '{req.Code}' already exists.");

        var material = await db.MaterialTypes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == req.MaterialTypeId, ct)
            ?? throw new NotFoundException($"MaterialType '{req.MaterialTypeId}' not found.");

        var entity = new StockItem
        {
            Code = req.Code.Trim(),
            MaterialTypeId = req.MaterialTypeId,
            Mode = req.Mode,
            WidthMm = req.WidthMm,
            HeightMm = req.HeightMm,
            RollLengthM = req.RollLengthM,
            Quantity = req.Quantity,
            UnitCost = req.UnitCost,
            IsRemnant = req.IsRemnant,
            Status = req.Status
        };
        db.StockItems.Add(entity);
        await db.SaveChangesAsync(ct);
        entity.MaterialType = material;
        return Map(entity);
    }

    public async Task<StockItemDto> UpdateAsync(Guid id, UpdateStockItemRequest req, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Acquire SQL Server UPDLOCK/ROWLOCK so concurrent ApproveAsync cannot race with dimension/status edits
            var entity = await db.GetStockItemForUpdateAsync(id, ct)
                ?? throw new NotFoundException($"StockItem '{id}' not found.");

            if (entity.Mode == CuttingMode.Roll1D && (!req.RollLengthM.HasValue || req.HeightMm.HasValue))
                throw new BadRequestException("1D roll stock requires RollLengthM and must have HeightMm = null.");
            if (entity.Mode == CuttingMode.Sheet2D && (!req.HeightMm.HasValue || req.RollLengthM.HasValue))
                throw new BadRequestException("2D sheet stock requires HeightMm and must have RollLengthM = null.");

            var hasActiveReservation = await db.StockReservations.AsNoTracking()
                .AnyAsync(r => r.StockItemId == id && r.Status == StockReservationStatus.Reserved, ct);

            if (hasActiveReservation)
            {
                var widthChanged = Math.Abs(entity.WidthMm - req.WidthMm) > 0.001m;
                var heightChanged = Math.Abs((entity.HeightMm ?? 0m) - (req.HeightMm ?? 0m)) > 0.001m
                    || entity.HeightMm.HasValue != req.HeightMm.HasValue;
                var lengthChanged = Math.Abs((entity.RollLengthM ?? 0m) - (req.RollLengthM ?? 0m)) > 0.001m
                    || entity.RollLengthM.HasValue != req.RollLengthM.HasValue;
                var statusIncompatible = req.Status != StockStatus.Available;
                var remnantFlagChanged = entity.IsRemnant != req.IsRemnant;

                if (widthChanged || heightChanged || lengthChanged || statusIncompatible || remnantFlagChanged)
                {
                    throw new ConflictException(
                        $"Stock '{entity.Code}' has active reserved cutting plan(s); physical dimensions, remnant flag, and non-Available status cannot be modified until reservations are completed or cancelled.");
                }
            }

            entity.WidthMm = req.WidthMm;
            entity.HeightMm = req.HeightMm;
            entity.RollLengthM = req.RollLengthM;
            entity.Quantity = req.Quantity;
            entity.UnitCost = req.UnitCost;
            entity.IsRemnant = req.IsRemnant;
            entity.Status = req.Status;
            entity.UpdatedAtUtc = DateTime.UtcNow;

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Map(entity);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await db.StockItems.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"StockItem '{id}' not found.");
        db.StockItems.Remove(entity);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<StockMovementDto>> GetMovementsAsync(Guid stockItemId, CancellationToken ct = default)
    {
        if (!await db.StockItems.AsNoTracking().AnyAsync(s => s.Id == stockItemId, ct))
            throw new NotFoundException($"StockItem '{stockItemId}' not found.");

        var list = await db.StockMovements.AsNoTracking()
            .Include(m => m.StockItem)
            .Where(m => m.StockItemId == stockItemId)
            .OrderByDescending(m => m.OccurredAtUtc)
            .ToListAsync(ct);

        return list.Select(m => new StockMovementDto(
            m.Id,
            m.StockItemId,
            m.StockItem?.Code ?? string.Empty,
            m.MovementType,
            m.Quantity,
            m.SourceStockItemId,
            m.PerformedByUserId,
            m.Notes,
            m.OccurredAtUtc)).ToList();
    }

    private static StockItemDto Map(StockItem s) => new(
        s.Id, s.Code, s.MaterialTypeId, s.MaterialType?.Name ?? string.Empty,
        s.Mode, s.WidthMm, s.HeightMm, s.RollLengthM, s.Quantity, s.UnitCost, s.IsRemnant, s.Status,
        s.SourceCuttingJobId, s.SourceStockItemId);
}

public sealed class OrderService(IApplicationDbContext db)
{
    public async Task<List<OrderDto>> GetAllAsync(CuttingMode? mode = null, CancellationToken ct = default)
    {
        var query = db.Orders.AsNoTracking()
            .Include(o => o.MaterialType)
            .Include(o => o.Items)
            .AsQueryable();

        if (mode.HasValue)
            query = query.Where(o => o.Mode == mode.Value);

        var list = await query.OrderByDescending(o => o.CreatedAtUtc).ToListAsync(ct);
        return list.Select(Map).ToList();
    }

    public async Task<OrderDto> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var o = await db.Orders.AsNoTracking()
            .Include(x => x.MaterialType)
            .Include(x => x.Items)
            .FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"Order '{id}' not found.");
        return Map(o);
    }

    public async Task<OrderDto> CreateAsync(CreateOrderRequest req, CancellationToken ct = default)
    {
        if (await db.Orders.AnyAsync(x => x.OrderNumber == req.OrderNumber, ct))
            throw new ConflictException($"Order number '{req.OrderNumber}' already exists.");

        var material = await db.MaterialTypes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == req.MaterialTypeId, ct)
            ?? throw new NotFoundException($"MaterialType '{req.MaterialTypeId}' not found.");

        var entity = new Order
        {
            OrderNumber = req.OrderNumber.Trim(),
            CustomerName = req.CustomerName.Trim(),
            DueDateUtc = req.DueDateUtc,
            MaterialTypeId = req.MaterialTypeId,
            Mode = req.Mode,
            Notes = req.Notes,
            Items = req.Items.Select(i => new OrderItem
            {
                Label = i.Label.Trim(),
                WidthMm = i.WidthMm,
                HeightMm = i.HeightMm,
                RequiredLengthM = i.RequiredLengthM,
                Quantity = i.Quantity,
                AllowRotation = i.AllowRotation,
                Priority = i.Priority
            }).ToList()
        };

        db.Orders.Add(entity);
        await db.SaveChangesAsync(ct);
        entity.MaterialType = material;
        return Map(entity);
    }

    public async Task<OrderDto> UpdateAsync(Guid id, UpdateOrderRequest req, CancellationToken ct = default)
    {
        var entity = await db.Orders
            .Include(x => x.MaterialType)
            .Include(x => x.Items)
            .FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"Order '{id}' not found.");

        foreach (var i in req.Items)
        {
            if (entity.Mode == CuttingMode.Roll1D && i.HeightMm.HasValue)
                throw new BadRequestException("HeightMm must be null for 1D roll order items.");
            if (entity.Mode == CuttingMode.Sheet2D && (!i.HeightMm.HasValue || i.RequiredLengthM.HasValue))
                throw new BadRequestException("2D sheet order items require HeightMm and must have RequiredLengthM = null.");
        }

        entity.CustomerName = req.CustomerName.Trim();
        entity.DueDateUtc = req.DueDateUtc;
        entity.Notes = req.Notes;
        entity.UpdatedAtUtc = DateTime.UtcNow;

        var existingItems = entity.Items.ToList();
        db.OrderItems.RemoveRange(existingItems);
        entity.Items.Clear();

        var newItems = req.Items.Select(i => new OrderItem
        {
            OrderId = entity.Id,
            Label = i.Label.Trim(),
            WidthMm = i.WidthMm,
            HeightMm = i.HeightMm,
            RequiredLengthM = i.RequiredLengthM,
            Quantity = i.Quantity,
            AllowRotation = i.AllowRotation,
            Priority = i.Priority
        }).ToList();

        db.OrderItems.AddRange(newItems);
        foreach (var item in newItems)
        {
            entity.Items.Add(item);
        }

        await db.SaveChangesAsync(ct);
        return Map(entity);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var entity = await db.Orders.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException($"Order '{id}' not found.");
        db.Orders.Remove(entity);
        await db.SaveChangesAsync(ct);
    }

    private static OrderDto Map(Order o) => new(
        o.Id, o.OrderNumber, o.CustomerName, o.DueDateUtc, o.MaterialTypeId,
        o.MaterialType?.Name ?? string.Empty, o.Mode, o.Notes,
        o.Items.OrderBy(i => i.Priority).ThenBy(i => i.Label)
            .Select(i => new OrderItemDto(i.Id, i.Label, i.WidthMm, i.HeightMm, i.RequiredLengthM, i.Quantity, i.AllowRotation, i.Priority))
            .ToList());
}
