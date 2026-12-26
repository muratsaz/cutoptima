using CutOptima.Domain.Entities;
using CutOptima.Domain.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CutOptima.Infrastructure.Persistence.Seed;

public sealed class SeedUsersOptions
{
    public const string SectionName = "SeedUsers";
    public string AdminPassword { get; set; } = string.Empty;
    public string PlannerPassword { get; set; } = string.Empty;
    public string OperatorPassword { get; set; } = string.Empty;
}

public sealed class DbSeeder(
    CutOptimaDbContext db,
    IPasswordHasher<User> passwordHasher,
    IOptions<SeedUsersOptions> seedUsersOptions)
{
    /// <summary>
    /// Documented Production bootstrap: applies EF Core migrations and creates the initial Admin account
    /// (plus optional Planner/Operator accounts if configured in external environment variables).
    /// Throws if no Admin user exists and SeedUsers:AdminPassword is missing.
    /// </summary>
    public async Task BootstrapProductionAsync(bool includeDemoData = false, CancellationToken ct = default)
    {
        await db.Database.MigrateAsync(ct);

        var opts = seedUsersOptions.Value;
        var hasAdmin = await db.Users.AnyAsync(u => u.Role == UserRole.Admin && u.IsActive, ct);
        if (!hasAdmin && string.IsNullOrWhiteSpace(opts.AdminPassword))
        {
            throw new InvalidOperationException(
                "Production bootstrap requires 'SeedUsers:AdminPassword' (environment variable SeedUsers__AdminPassword) to create the initial Admin account.");
        }

        await EnsureUserAsync("admin", "admin@cutoptima.local", "System Administrator", UserRole.Admin, opts.AdminPassword, ct);
        await EnsureUserAsync("planner", "planner@cutoptima.local", "Production Planner", UserRole.Planner, opts.PlannerPassword, ct);
        await EnsureUserAsync("operator", "operator@cutoptima.local", "Machine Operator", UserRole.Operator, opts.OperatorPassword, ct);

        if (includeDemoData)
        {
            await SeedAsync(ct);
        }
    }

    public async Task SeedAsync(CancellationToken ct = default)
    {
        var opts = seedUsersOptions.Value;

        // 1. Idempotent Users
        await EnsureUserAsync("admin", "admin@cutoptima.local", "System Administrator", UserRole.Admin, opts.AdminPassword, ct);
        await EnsureUserAsync("planner", "planner@cutoptima.local", "Production Planner", UserRole.Planner, opts.PlannerPassword, ct);
        await EnsureUserAsync("operator", "operator@cutoptima.local", "Machine Operator", UserRole.Operator, opts.OperatorPassword, ct);

        // 2. Idempotent MaterialTypes
        var bopp = await EnsureMaterialAsync(
            "MAT-BOPP-30", "BOPP Packaging Film 30µm", 450m, 30m, "micron", "High-clarity packaging film for 1D roll slitting", ct);
        var mdf = await EnsureMaterialAsync(
            "MAT-MDF-18", "Melamine Faced MDF 18mm", 1200m, 18m, "mm", "Furniture-grade 2D guillotine panel board", ct);

        // 3. Idempotent MachineProfiles
        await EnsureMachineAsync(new MachineProfile
        {
            Code = "MCH-SLIT-01",
            Name = "Kampf Primary Slitter 1600",
            Mode = CuttingMode.Roll1D,
            KerfMm = 2m,
            EdgeTrimLeftMm = 15m,
            EdgeTrimRightMm = 15m,
            MaxKnives = 7,
            EdgeTrimsCountTowardMaxKnives = true,
            EdgeTrim2DMm = 0m,
            MinRemnantWidthMm = 300m,
            MinRemnantHeightMm = 0m
        }, ct);

        await EnsureMachineAsync(new MachineProfile
        {
            Code = "MCH-GUIL-01",
            Name = "Holzma Panel Beam Saw 2800",
            Mode = CuttingMode.Sheet2D,
            KerfMm = 4m,
            EdgeTrimLeftMm = 0m,
            EdgeTrimRightMm = 0m,
            MaxKnives = 1,
            EdgeTrimsCountTowardMaxKnives = false,
            EdgeTrim2DMm = 10m,
            MinRemnantWidthMm = 300m,
            MinRemnantHeightMm = 300m
        }, ct);

        // 4. Idempotent StockItems (Mother rolls, sheets, and existing remnants)
        await EnsureStockAsync(new StockItem
        {
            Code = "STK-BOPP-1600",
            MaterialTypeId = bopp.Id,
            Mode = CuttingMode.Roll1D,
            WidthMm = 1600m,
            RollLengthM = 2000m,
            Quantity = 20,
            UnitCost = 450m,
            IsRemnant = false,
            Status = StockStatus.Available
        }, ct);

        await EnsureStockAsync(new StockItem
        {
            Code = "STK-BOPP-REM-620",
            MaterialTypeId = bopp.Id,
            Mode = CuttingMode.Roll1D,
            WidthMm = 620m,
            RollLengthM = 2000m,
            Quantity = 3,
            UnitCost = 140m,
            IsRemnant = true,
            Status = StockStatus.Available
        }, ct);

        await EnsureStockAsync(new StockItem
        {
            Code = "STK-MDF-2800x2100",
            MaterialTypeId = mdf.Id,
            Mode = CuttingMode.Sheet2D,
            WidthMm = 2800m,
            HeightMm = 2100m,
            Quantity = 15,
            UnitCost = 1200m,
            IsRemnant = false,
            Status = StockStatus.Available
        }, ct);

        await EnsureStockAsync(new StockItem
        {
            Code = "STK-MDF-REM-1200x900",
            MaterialTypeId = mdf.Id,
            Mode = CuttingMode.Sheet2D,
            WidthMm = 1200m,
            HeightMm = 900m,
            Quantity = 2,
            UnitCost = 250m,
            IsRemnant = true,
            Status = StockStatus.Available
        }, ct);

        // 5. Idempotent Sample Orders
        if (!await db.Orders.AnyAsync(o => o.OrderNumber == "ORD-1D-001", ct))
        {
            db.Orders.Add(new Order
            {
                OrderNumber = "ORD-1D-001",
                CustomerName = "SANKO Packaging Pilot",
                DueDateUtc = DateTime.UtcNow.AddDays(5),
                MaterialTypeId = bopp.Id,
                Mode = CuttingMode.Roll1D,
                Notes = "Sample 1D BOPP slitting order",
                Items =
                [
                    new OrderItem { Label = "450mm Film", WidthMm = 450m, RequiredLengthM = 2000m, Quantity = 4, Priority = 1 },
                    new OrderItem { Label = "360mm Film", WidthMm = 360m, RequiredLengthM = 2000m, Quantity = 6, Priority = 2 }
                ]
            });
            await db.SaveChangesAsync(ct);
        }

        if (!await db.Orders.AnyAsync(o => o.OrderNumber == "ORD-2D-001", ct))
        {
            db.Orders.Add(new Order
            {
                OrderNumber = "ORD-2D-001",
                CustomerName = "Anatolia Furniture Pilot",
                DueDateUtc = DateTime.UtcNow.AddDays(7),
                MaterialTypeId = mdf.Id,
                Mode = CuttingMode.Sheet2D,
                Notes = "Sample 2D MDF guillotine order with mixed grain direction",
                Items =
                [
                    new OrderItem { Label = "Cabinet Side", WidthMm = 720m, HeightMm = 560m, Quantity = 4, AllowRotation = false, Priority = 1 },
                    new OrderItem { Label = "Shelf Panel", WidthMm = 800m, HeightMm = 400m, Quantity = 4, AllowRotation = true, Priority = 2 }
                ]
            });
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task EnsureUserAsync(
        string username, string email, string fullName, UserRole role, string password, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(password))
            return;
        if (await db.Users.AnyAsync(u => u.Username == username, ct))
            return;

        var user = new User
        {
            Username = username,
            Email = email,
            FullName = fullName,
            Role = role,
            IsActive = true
        };
        user.PasswordHash = passwordHasher.HashPassword(user, password);
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
    }

    private async Task<MaterialType> EnsureMaterialAsync(
        string code, string name, decimal price, decimal thickness, string unit, string desc, CancellationToken ct)
    {
        var existing = await db.MaterialTypes.FirstOrDefaultAsync(m => m.Code == code, ct);
        if (existing is not null)
            return existing;

        var entity = new MaterialType
        {
            Code = code,
            Name = name,
            UnitPrice = price,
            ThicknessOrGrammage = thickness,
            Unit = unit,
            Description = desc
        };
        db.MaterialTypes.Add(entity);
        await db.SaveChangesAsync(ct);
        return entity;
    }

    private async Task EnsureMachineAsync(MachineProfile profile, CancellationToken ct)
    {
        if (await db.MachineProfiles.AnyAsync(m => m.Code == profile.Code, ct))
            return;
        db.MachineProfiles.Add(profile);
        await db.SaveChangesAsync(ct);
    }

    private async Task EnsureStockAsync(StockItem stock, CancellationToken ct)
    {
        if (await db.StockItems.AnyAsync(s => s.Code == stock.Code, ct))
            return;
        db.StockItems.Add(stock);
        await db.SaveChangesAsync(ct);
    }
}
