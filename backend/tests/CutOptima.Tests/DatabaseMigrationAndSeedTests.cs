using System.Net;
using System.Net.Http.Json;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Enums;
using CutOptima.Infrastructure.Persistence;
using CutOptima.Infrastructure.Persistence.Seed;
using CutOptima.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CutOptima.Tests;

public sealed class DatabaseMigrationAndSeedTests : IClassFixture<CutOptimaWebApplicationFactory>
{
    private readonly CutOptimaWebApplicationFactory _factory;

    public DatabaseMigrationAndSeedTests(CutOptimaWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task EmptySqlServer_AppliesMigrations_And_IdempotentSeedDoesNotDuplicate()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
        var seeder = scope.ServiceProvider.GetRequiredService<DbSeeder>();

        var appliedMigrations = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.NotEmpty(appliedMigrations);
        Assert.Contains(appliedMigrations, m => m.Contains("InitialCreate"));

        var usersBefore = await db.Users.CountAsync();
        var materialsBefore = await db.MaterialTypes.CountAsync();
        var machinesBefore = await db.MachineProfiles.CountAsync();
        var stocksBefore = await db.StockItems.CountAsync();
        var ordersBefore = await db.Orders.CountAsync();

        // Run seed a second time -> must NOT duplicate records
        await seeder.SeedAsync();

        Assert.Equal(usersBefore, await db.Users.CountAsync());
        Assert.Equal(materialsBefore, await db.MaterialTypes.CountAsync());
        Assert.Equal(machinesBefore, await db.MachineProfiles.CountAsync());
        Assert.Equal(stocksBefore, await db.StockItems.CountAsync());
        Assert.Equal(ordersBefore, await db.Orders.CountAsync());
        Assert.True(usersBefore >= 3);
        Assert.True(materialsBefore >= 2);
        Assert.True(stocksBefore >= 4);
    }

    [Fact]
    public async Task RelatedStockAndOrderRecords_CanBeCreatedAndReadViaApi_WithExactPrecision()
    {
        var client = _factory.CreateClient();
        await _factory.LoginAsync(client, "admin", CutOptimaWebApplicationFactory.AdminPassword);

        // 1. Create MaterialType
        var matResp = await client.PostAsJsonAsync("/api/materials", new CreateMaterialTypeRequest(
            "MAT-TEST-STEEL", "Galvanized Sheet 1.5mm", 850.25m, 1.5m, "mm", "Test material"));
        Assert.Equal(HttpStatusCode.Created, matResp.StatusCode);
        var material = await matResp.Content.ReadFromJsonAsync<MaterialTypeDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(material);

        // 2. Create 1D Roll Stock (RollLengthM set, HeightMm null) & 2D Sheet Stock (HeightMm set, RollLengthM null)
        var stock1DResp = await client.PostAsJsonAsync("/api/stocks", new CreateStockItemRequest(
            "STK-TEST-1D-100", material!.Id, CuttingMode.Roll1D, 100.00m, null, 1500.0m, 5, 320.5m, false));
        Assert.Equal(HttpStatusCode.Created, stock1DResp.StatusCode);
        var stock1D = await stock1DResp.Content.ReadFromJsonAsync<StockItemDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(1500.0m, stock1D!.RollLengthM);
        Assert.Null(stock1D.HeightMm);

        var stock2DResp = await client.PostAsJsonAsync("/api/stocks", new CreateStockItemRequest(
            "STK-TEST-2D-100", material.Id, CuttingMode.Sheet2D, 100.04m, 100.00m, null, 3, 500m, true));
        Assert.Equal(HttpStatusCode.Created, stock2DResp.StatusCode);
        var stock2D = await stock2DResp.Content.ReadFromJsonAsync<StockItemDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(100.04m, stock2D!.WidthMm);
        Assert.Equal(100.00m, stock2D.HeightMm);
        Assert.Null(stock2D.RollLengthM);
        Assert.True(stock2D.IsRemnant);

        // 3. Create 1D Order preserving RequiredLengthM & 2D Order preserving AllowRotation
        var order1DResp = await client.PostAsJsonAsync("/api/orders", new CreateOrderRequest(
            "ORD-TEST-1D", "Test Customer", DateTime.UtcNow.AddDays(3), material.Id, CuttingMode.Roll1D, null,
            [new CreateOrderItemRequest("49.96mm Strip", 49.96m, null, 1500.0m, 2, true, 1)]));
        Assert.Equal(HttpStatusCode.Created, order1DResp.StatusCode);
        var order1D = await order1DResp.Content.ReadFromJsonAsync<OrderDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(49.96m, order1D!.Items[0].WidthMm);
        Assert.Equal(1500.0m, order1D.Items[0].RequiredLengthM);

        var order2DResp = await client.PostAsJsonAsync("/api/orders", new CreateOrderRequest(
            "ORD-TEST-2D", "Test Customer", DateTime.UtcNow.AddDays(3), material.Id, CuttingMode.Sheet2D, null,
            [new CreateOrderItemRequest("Grain Locked", 100.04m, 100.00m, null, 1, false, 1)]));
        Assert.Equal(HttpStatusCode.Created, order2DResp.StatusCode);
        var order2D = await order2DResp.Content.ReadFromJsonAsync<OrderDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.False(order2D!.Items[0].AllowRotation);

        // 4. Read back via GET
        var getOrder = await client.GetFromJsonAsync<OrderDto>($"/api/orders/{order2D.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(getOrder);
        Assert.Equal(100.04m, getOrder!.Items[0].WidthMm);
        Assert.False(getOrder.Items[0].AllowRotation);
    }
}
