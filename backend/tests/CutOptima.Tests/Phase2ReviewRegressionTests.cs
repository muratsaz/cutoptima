using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Enums;
using CutOptima.Infrastructure.Persistence;
using CutOptima.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CutOptima.Tests;

public sealed class Phase2ReviewRegressionTests
{
    private const string Valid2DSolverJson = """
    {
      "status": "FEASIBLE",
      "status_reason": "Complete validated guillotine plan.",
      "time_limit_reached": false,
      "selected_strategy": "guillotine-BSSF-SAS-AREA",
      "optimization_mode": "min_waste",
      "objective_priority": "min_waste",
      "solve_time_ms": 4.2,
      "total_sheets_used": 1,
      "total_scrap_waste_area_mm2": 50000,
      "total_reusable_remnant_area_mm2": 100000,
      "total_waste_percent": 5.0,
      "total_efficiency_percent": 95.0,
      "total_cost": 1200,
      "patterns": [{
        "pattern_index": 1,
        "stock_id": "STK-MDF-2800x2100",
        "stock_width_mm": 2800,
        "stock_height_mm": 2100,
        "is_remnant_stock": false,
        "pieces": [{"order_item_id": "item-1", "label": "Side", "node_id": "N1", "x_mm": 0, "y_mm": 0, "width_mm": 720, "height_mm": 560, "rotated": false}],
        "cut_steps": [{"step_index": 1, "parent_node_id": "S0", "axis": "vertical", "offset_mm": 720, "position_mm": 720, "kerf_mm": 4, "child_a_id": "N1", "child_b_id": "N2", "child_a_width_mm": 720, "child_a_height_mm": 2100, "child_b_width_mm": 2076, "child_b_height_mm": 2100}],
        "remnants": [],
        "used_area_mm2": 403200,
        "reusable_remnant_area_mm2": 0,
        "scrap_waste_area_mm2": 5476800,
        "waste_percent": 93.14,
        "efficiency_percent": 6.86
      }],
      "remnants_generated": [],
      "unfulfilled_orders": [],
      "baseline_comparison": {
        "comparable": true,
        "baseline_fulfilled_quantity": 8,
        "optimized_fulfilled_quantity": 8,
        "baseline_stock_used": 1,
        "optimized_stock_used": 1,
        "baseline_waste_percent": 10.0,
        "optimized_waste_percent": 5.0,
        "waste_reduction_percent": 5.0,
        "baseline_total_cost": 1200,
        "optimized_total_cost": 1200,
        "cost_savings": 0.0,
        "cost_savings_percent": 0.0
      },
      "sanity_check": {"passed": true, "errors": []}
    }
    """;

    // -----------------------------------------------------------------------
    // 1. MaterialType compatibility (main stock + remnant stock)
    // -----------------------------------------------------------------------
    [Fact]
    public async Task MaterialTypeMismatch_MainAndRemnantStock_Returns400_NoSolverCall_NoJob_InventoryUnchanged()
    {
        var stub = new StubHttpMessageHandler((req, ct) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Valid2DSolverJson, Encoding.UTF8, "application/json")
            }));

        await using var factory = new CutOptimaWebApplicationFactory { CustomSolverHandler = stub };
        await factory.InitializeAsync();
        var client = factory.CreateClient();
        await _loginAdmin(factory, client);

        // Create a different 2D material (Glass) with both primary and remnant 2D stocks
        var glassMat = await (await client.PostAsJsonAsync("/api/materials",
            new CreateMaterialTypeRequest("MAT-GLASS-6", "Tempered Glass 6mm", 900m, 6m, "mm", "Glass")))
            .Content.ReadFromJsonAsync<MaterialTypeDto>(CutOptimaWebApplicationFactory.JsonOpts);

        var glassMain = await (await client.PostAsJsonAsync("/api/stocks",
            new CreateStockItemRequest("STK-GLASS-MAIN", glassMat!.Id, CuttingMode.Sheet2D, 3000m, 2200m, null, 10, 900m, false)))
            .Content.ReadFromJsonAsync<StockItemDto>(CutOptimaWebApplicationFactory.JsonOpts);

        var glassRemnant = await (await client.PostAsJsonAsync("/api/stocks",
            new CreateStockItemRequest("STK-GLASS-REM", glassMat.Id, CuttingMode.Sheet2D, 2800m, 2100m, null, 5, 300m, true)))
            .Content.ReadFromJsonAsync<StockItemDto>(CutOptimaWebApplicationFactory.JsonOpts);

        var machines = await client.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var mdfStocks = await client.GetFromJsonAsync<List<StockItemDto>>("/api/stocks?mode=Sheet2D", CutOptimaWebApplicationFactory.JsonOpts);
        var mdfOrders = await client.GetFromJsonAsync<List<OrderDto>>("/api/orders?mode=Sheet2D", CutOptimaWebApplicationFactory.JsonOpts);

        var machine2D = machines!.First(m => m.Mode == CuttingMode.Sheet2D);
        var mdfOrder = mdfOrders!.First();
        var mdfMain = mdfStocks!.First(s => s.Code == "STK-MDF-2800x2100");

        var jobsBefore = (await client.GetFromJsonAsync<List<CuttingJobDto>>("/api/cutting-jobs", CutOptimaWebApplicationFactory.JsonOpts))!.Count;

        // A. Mismatched primary stock -> HTTP 400 ProblemDetails, 0 solver calls, 0 jobs created
        var respMainMismatch = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [glassMain!.Id], [mdfOrder.Id]));
        Assert.Equal(HttpStatusCode.BadRequest, respMainMismatch.StatusCode);
        var bodyMain = await respMainMismatch.Content.ReadAsStringAsync();
        Assert.Contains("MaterialTypeId", bodyMain);
        Assert.Equal(0, stub.CallCount);

        // B. Mismatched remnant stock -> HTTP 400 ProblemDetails, 0 solver calls, 0 jobs created
        var respRemMismatch = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [mdfMain.Id, glassRemnant!.Id], [mdfOrder.Id]));
        Assert.Equal(HttpStatusCode.BadRequest, respRemMismatch.StatusCode);
        var bodyRem = await respRemMismatch.Content.ReadAsStringAsync();
        Assert.Contains("MaterialTypeId", bodyRem);
        Assert.Equal(0, stub.CallCount);

        var jobsAfterRejected = (await client.GetFromJsonAsync<List<CuttingJobDto>>("/api/cutting-jobs", CutOptimaWebApplicationFactory.JsonOpts))!.Count;
        Assert.Equal(jobsBefore, jobsAfterRejected);

        // Stock quantities unchanged
        var glassMainAfter = await client.GetFromJsonAsync<StockItemDto>($"/api/stocks/{glassMain.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        var glassRemAfter = await client.GetFromJsonAsync<StockItemDto>($"/api/stocks/{glassRemnant.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(10, glassMainAfter!.Quantity);
        Assert.Equal(5, glassRemAfter!.Quantity);

        // C. Matching material -> succeeds with 201 Created!
        var respMatch = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [mdfMain.Id], [mdfOrder.Id]));
        Assert.Equal(HttpStatusCode.Created, respMatch.StatusCode);
        Assert.Equal(1, stub.CallCount);
    }

    // -----------------------------------------------------------------------
    // 2. Malformed JSON, empty body, missing top-level or pattern fields -> HTTP 502
    // -----------------------------------------------------------------------
    [Theory]
    [InlineData("{broken_json INTERNAL_SECRET_TRACE_XYZ")]
    [InlineData("")]
    [InlineData("{\"status\":\"FEASIBLE\",\"raw_hint\":\"INTERNAL_RAW_HINT_999\"}")]
    [InlineData("""
        {
          "status": "FEASIBLE",
          "status_reason": "Valid top-level but empty pattern object",
          "time_limit_reached": false,
          "selected_strategy": "guillotine-BSSF-SAS-AREA",
          "optimization_mode": "min_waste",
          "objective_priority": "min_waste",
          "solve_time_ms": 2.0,
          "total_sheets_used": 1,
          "total_scrap_waste_area_mm2": 0,
          "total_reusable_remnant_area_mm2": 0,
          "total_waste_percent": 0,
          "total_efficiency_percent": 100,
          "total_cost": 100,
          "patterns": [{}],
          "remnants_generated": [],
          "unfulfilled_orders": [],
          "baseline_comparison": {"comparable": false},
          "sanity_check": {"passed": true, "errors": []}
        }
        """)]
    [InlineData("""
        {
          "status": "FEASIBLE",
          "status_reason": "Valid top-level but null pattern element",
          "time_limit_reached": false,
          "selected_strategy": "guillotine-BSSF-SAS-AREA",
          "optimization_mode": "min_waste",
          "objective_priority": "min_waste",
          "solve_time_ms": 2.0,
          "total_sheets_used": 1,
          "total_scrap_waste_area_mm2": 0,
          "total_reusable_remnant_area_mm2": 0,
          "total_waste_percent": 0,
          "total_efficiency_percent": 100,
          "total_cost": 100,
          "patterns": [null],
          "remnants_generated": [],
          "unfulfilled_orders": [],
          "baseline_comparison": {"comparable": false},
          "sanity_check": {"passed": true, "errors": []}
        }
        """)]
    public async Task MalformedEmptyOrIncompleteSolverResponse_Returns502_Sanitized_FailedTransportError(
        string rawPayload)
    {
        var stub = new StubHttpMessageHandler((req, ct) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(rawPayload, Encoding.UTF8, "application/json")
            }));

        await using var factory = new CutOptimaWebApplicationFactory { CustomSolverHandler = stub };
        await factory.InitializeAsync();
        var client = factory.CreateClient();
        await factory.LoginAsync(client, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var machines = await client.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var stocks = await client.GetFromJsonAsync<List<StockItemDto>>("/api/stocks?mode=Sheet2D", CutOptimaWebApplicationFactory.JsonOpts);
        var orders = await client.GetFromJsonAsync<List<OrderDto>>("/api/orders?mode=Sheet2D", CutOptimaWebApplicationFactory.JsonOpts);

        var machine = machines!.First(m => m.Mode == CuttingMode.Sheet2D);
        var stock = stocks!.First(s => !s.IsRemnant);
        var initialQty = stock.Quantity;
        var order = orders!.First();

        var resp = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine.Id, [stock.Id], [order.Id]));

        Assert.Equal(HttpStatusCode.BadGateway, resp.StatusCode);
        var body = await resp.Content.ReadAsStringAsync();

        // Must NOT leak raw upstream body
        Assert.DoesNotContain("INTERNAL_SECRET_TRACE_XYZ", body);
        Assert.DoesNotContain("INTERNAL_RAW_HINT_999", body);

        using var doc = JsonDocument.Parse(body);
        Assert.Equal(502, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("TransportError", doc.RootElement.GetProperty("solverStatus").GetString());
        var jobId = doc.RootElement.GetProperty("jobId").GetGuid();

        // Reload job via GET -> Failed / TransportError, 0 patterns, inventory unchanged
        var savedJob = await client.GetFromJsonAsync<CuttingJobDto>($"/api/cutting-jobs/{jobId}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(savedJob);
        Assert.Equal(CuttingJobStatus.Failed, savedJob!.JobStatus);
        Assert.Equal(SolverOutcomeStatus.TransportError, savedJob.SolverStatus);
        Assert.Empty(savedJob.Patterns);

        var stockAfter = await client.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stock.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(initialQty, stockAfter!.Quantity);
    }

    // -----------------------------------------------------------------------
    // 3. JWT startup validation & zero hardcoded secrets in appsettings files
    // -----------------------------------------------------------------------
    [Theory]
    [InlineData("")]
    [InlineData("too-short")]
    [InlineData("CHANGE_ME_IN_ENVIRONMENT_MINIMUM_32_CHARS_KEY!")]
    [InlineData("CutOptimaDevJwtSecretKeyMinimum32CharactersLong!")]
    public void Startup_RejectsMissingShortOrExampleJwtSecretKey(string badKey)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, cfg) =>
            {
                cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Jwt:SecretKey"] = badKey
                });
            });
        });

        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    [Fact]
    public void AppSettingsFiles_ContainNoUsableHardcodedJwtKeyOrSeedPasswords()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var apiDir = Path.Combine(repoRoot, "backend", "src", "CutOptima.Api");

        foreach (var fileName in new[] { "appsettings.json", "appsettings.Development.json" })
        {
            var fullPath = Path.Combine(apiDir, fileName);
            using var doc = JsonDocument.Parse(File.ReadAllText(fullPath));
            var root = doc.RootElement;

            if (root.TryGetProperty("Jwt", out var jwt) && jwt.TryGetProperty("SecretKey", out var sk))
                Assert.True(string.IsNullOrWhiteSpace(sk.GetString()), $"{fileName} must not contain a hardcoded Jwt:SecretKey.");

            if (root.TryGetProperty("SeedUsers", out var su))
            {
                foreach (var prop in new[] { "AdminPassword", "PlannerPassword", "OperatorPassword" })
                {
                    if (su.TryGetProperty(prop, out var pw))
                        Assert.True(string.IsNullOrWhiteSpace(pw.GetString()), $"{fileName} must not contain hardcoded SeedUsers:{prop}.");
                }
            }
        }
    }

    // -----------------------------------------------------------------------
    // 4. Atomic concurrent refresh token rotation on real SQL Server
    // -----------------------------------------------------------------------
    [Fact]
    public async Task ConcurrentRefreshTokenRotation_OnRealSqlServer_AllowsExactlyOneSuccessAndOneActiveSuccessor()
    {
        await using var factory = new CutOptimaWebApplicationFactory();
        await factory.InitializeAsync();

        var client1 = factory.CreateClient();
        var client2 = factory.CreateClient();
        var auth = await factory.LoginAsync(client1, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        // Fire two concurrent refresh calls using the EXACT same refresh token
        var task1 = client1.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(auth.RefreshToken));
        var task2 = client2.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(auth.RefreshToken));
        var responses = await Task.WhenAll(task1, task2);

        var okCount = responses.Count(r => r.StatusCode == HttpStatusCode.OK);
        var unauthCount = responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized);

        Assert.Equal(1, okCount);
        Assert.Equal(1, unauthCount);

        // Verify in real SQL Server: old token revoked, and ONLY ONE active successor exists
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
        var tokens = await db.RefreshTokens
            .Where(rt => rt.UserId == auth.User.Id)
            .ToListAsync();

        Assert.Equal(2, tokens.Count); // 1 revoked original + 1 active successor
        Assert.Equal(1, tokens.Count(t => t.RevokedAtUtc != null));
        Assert.Equal(1, tokens.Count(t => t.RevokedAtUtc == null));

        // Sequential reuse of the old token is still rejected with 401
        var seqReuse = await client1.PostAsJsonAsync("/api/auth/refresh", new RefreshTokenRequest(auth.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, seqReuse.StatusCode);
    }

    private static Task<AuthResponse> _loginAdmin(CutOptimaWebApplicationFactory factory, HttpClient client) =>
        factory.LoginAsync(client, "admin", CutOptimaWebApplicationFactory.AdminPassword);
}
