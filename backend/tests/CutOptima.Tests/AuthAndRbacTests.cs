using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Enums;
using CutOptima.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace CutOptima.Tests;

public sealed class AuthAndRbacTests : IClassFixture<CutOptimaWebApplicationFactory>
{
    private readonly CutOptimaWebApplicationFactory _factory;

    public AuthAndRbacTests(CutOptimaWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task UnauthenticatedRequests_Return401_And_HealthReturns200()
    {
        var client = _factory.CreateClient();

        var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var materials = await client.GetAsync("/api/materials");
        Assert.Equal(HttpStatusCode.Unauthorized, materials.StatusCode);

        var orders = await client.GetAsync("/api/orders");
        Assert.Equal(HttpStatusCode.Unauthorized, orders.StatusCode);
    }

    [Fact]
    public async Task RbacEnforces403_ForInsufficientRoles()
    {
        var operatorClient = _factory.CreateClient();
        await _factory.LoginAsync(operatorClient, "operator", CutOptimaWebApplicationFactory.OperatorPassword);

        // Operator can read
        Assert.Equal(HttpStatusCode.OK, (await operatorClient.GetAsync("/api/stocks")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await operatorClient.GetAsync("/api/cutting-jobs")).StatusCode);

        // Operator CANNOT create materials, stocks, or run optimization -> 403
        var opCreateMat = await operatorClient.PostAsJsonAsync("/api/materials",
            new CreateMaterialTypeRequest("OP-MAT", "Forbidden", 10, 1, "mm", null));
        Assert.Equal(HttpStatusCode.Forbidden, opCreateMat.StatusCode);

        var opOptimize = await operatorClient.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(Guid.NewGuid(), [Guid.NewGuid()], [Guid.NewGuid()]));
        Assert.Equal(HttpStatusCode.Forbidden, opOptimize.StatusCode);

        // Planner CANNOT create material types (Admin-only) -> 403
        var plannerClient = _factory.CreateClient();
        await _factory.LoginAsync(plannerClient, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var plannerCreateMat = await plannerClient.PostAsJsonAsync("/api/materials",
            new CreateMaterialTypeRequest("PL-MAT", "Forbidden", 10, 1, "mm", null));
        Assert.Equal(HttpStatusCode.Forbidden, plannerCreateMat.StatusCode);

        // Planner CAN create stocks -> 201
        var materials = await plannerClient.GetFromJsonAsync<List<MaterialTypeDto>>("/api/materials", CutOptimaWebApplicationFactory.JsonOpts);
        var plannerStock = await plannerClient.PostAsJsonAsync("/api/stocks",
            new CreateStockItemRequest("STK-PL-01", materials![0].Id, CuttingMode.Roll1D, 1200m, null, 1000m, 5, 300m, false));
        Assert.Equal(HttpStatusCode.Created, plannerStock.StatusCode);
    }

    [Fact]
    public async Task RotatedRefreshToken_CannotBeReused()
    {
        var client = _factory.CreateClient();
        var initialAuth = await _factory.LoginAsync(client, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        // First refresh succeeds and rotates the token
        var refreshResp1 = await client.PostAsJsonAsync("/api/auth/refresh",
            new RefreshTokenRequest(initialAuth.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refreshResp1.StatusCode);
        var rotatedAuth = await refreshResp1.Content.ReadFromJsonAsync<AuthResponse>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(rotatedAuth);
        Assert.NotEqual(initialAuth.RefreshToken, rotatedAuth!.RefreshToken);

        // Reusing the OLD rotated refresh token MUST be rejected with 401
        var reuseResp = await client.PostAsJsonAsync("/api/auth/refresh",
            new RefreshTokenRequest(initialAuth.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResp.StatusCode);
    }

    [Fact]
    public async Task InvalidCrudInputs_ReturnConsistentProblemDetails()
    {
        var client = _factory.CreateClient();
        await _factory.LoginAsync(client, "admin", CutOptimaWebApplicationFactory.AdminPassword);

        // Invalid 1D stock: HeightMm provided and RollLengthM missing
        var badStockResp = await client.PostAsJsonAsync("/api/stocks", new CreateStockItemRequest(
            "STK-BAD", Guid.NewGuid(), CuttingMode.Roll1D, -10m, 500m, null, 0, -5m, false));
        Assert.Equal(HttpStatusCode.BadRequest, badStockResp.StatusCode);

        var body = await badStockResp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("Validation Failed", doc.RootElement.GetProperty("title").GetString());
        Assert.True(doc.RootElement.TryGetProperty("errors", out var errors));
        Assert.True(errors.TryGetProperty("RollLengthM", out _));
        Assert.True(errors.TryGetProperty("HeightMm", out _));
    }
}
