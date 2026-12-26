using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Enums;
using CutOptima.Infrastructure.Persistence;
using CutOptima.Infrastructure.Persistence.Seed;
using CutOptima.Tests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CutOptima.Tests;

public sealed class ArchitecturalReadinessTests
{
    private const string Valid2DFeasibleJson = """
    {
      "status": "FEASIBLE",
      "status_reason": "Complete validated guillotine plan returned within budget.",
      "time_limit_reached": false,
      "selected_strategy": "guillotine-BSSF-SAS-AREA",
      "optimization_mode": "min_waste",
      "objective_priority": "min_waste",
      "solve_time_ms": 1300.0,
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
        "remnants": [{"node_id": "N2", "x_mm": 724, "y_mm": 0, "width_mm": 2076, "height_mm": 2100, "area_mm2": 4359600, "source_stock_id": "STK-MDF-2800x2100"}],
        "used_area_mm2": 403200,
        "reusable_remnant_area_mm2": 4359600,
        "scrap_waste_area_mm2": 1117200,
        "waste_percent": 19.0,
        "efficiency_percent": 81.0
      }],
      "remnants_generated": [{"node_id": "N2", "x_mm": 724, "y_mm": 0, "width_mm": 2076, "height_mm": 2100, "area_mm2": 4359600, "source_stock_id": "STK-MDF-2800x2100"}],
      "unfulfilled_orders": [],
      "baseline_comparison": {
        "comparable": true,
        "incomparable_reason": null,
        "baseline_fulfilled_quantity": 8,
        "optimized_fulfilled_quantity": 8,
        "baseline_stock_used": 2,
        "optimized_stock_used": 1,
        "baseline_waste_percent": 15.0,
        "optimized_waste_percent": 5.0,
        "waste_reduction_percent": 10.0,
        "baseline_total_cost": 2400,
        "optimized_total_cost": 1200,
        "cost_savings": 1200,
        "cost_savings_percent": 50.0
      },
      "sanity_check": {"passed": true, "errors": []}
    }
    """;

    private static async Task<(Guid MachineId, Guid StockId, Guid OrderId)> GetSeeded2DIdsAsync(HttpClient client)
    {
        var machines = await client.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var stocks = await client.GetFromJsonAsync<List<StockItemDto>>("/api/stocks?mode=Sheet2D", CutOptimaWebApplicationFactory.JsonOpts);
        var orders = await client.GetFromJsonAsync<List<OrderDto>>("/api/orders?mode=Sheet2D", CutOptimaWebApplicationFactory.JsonOpts);
        return (machines!.First(m => m.Mode == CuttingMode.Sheet2D).Id, stocks!.First(s => !s.IsRemnant).Id, orders!.First().Id);
    }

    [Fact]
    public async Task SolveBudgetContract_Allows1_3sResponseWithin2sBudget_AndRejectsExceedingConfiguredCapBeforeCreatingJob()
    {
        // Part A: Controlled solver responds after 1.3s, request asks for 2s budget, base TimeoutSeconds=1s.
        // Because 2s <= MaxAllowedSolveSeconds (120s), backend grants (2s + buffer) HTTP window and saves result to SQL Server!
        var delayedStub = new StubHttpMessageHandler(async (req, ct) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1300), ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Valid2DFeasibleJson, Encoding.UTF8, "application/json")
            };
        });

        await using (var factory = new CutOptimaWebApplicationFactory
        {
            CustomSolverHandler = delayedStub,
            SolverTimeoutSeconds = 1,
            SolverMaxAllowedSolveSeconds = 120m,
            SolverHttpTimeoutBufferSeconds = 2
        })
        {
            await factory.InitializeAsync();
            var client = factory.CreateClient();
            await factory.LoginAsync(client, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

            var limitsResp = await client.GetAsync("/api/cutting-jobs/limits");
            Assert.Equal(HttpStatusCode.OK, limitsResp.StatusCode);
            var limitsJson = JsonDocument.Parse(await limitsResp.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal(120m, limitsJson.GetProperty("maxSolveSeconds").GetDecimal());

            var (machineId, stockId, orderId) = await GetSeeded2DIdsAsync(client);
            var resp = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
                new RunOptimizationRequest(machineId, [stockId], [orderId], OptimizationMode.MinWaste, 2m));
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);

            var saved = await resp.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
            Assert.NotNull(saved);
            Assert.Equal(CuttingJobStatus.Completed, saved!.JobStatus);
            Assert.Equal(SolverOutcomeStatus.Feasible, saved.SolverStatus);
            Assert.Single(saved.Patterns);

            // Re-read from SQL Server
            var reloaded = await client.GetFromJsonAsync<CuttingJobDto>($"/api/cutting-jobs/{saved.Id}", CutOptimaWebApplicationFactory.JsonOpts);
            Assert.Equal(saved.Id, reloaded!.Id);
            Assert.Equal(SolverOutcomeStatus.Feasible, reloaded.SolverStatus);
        }

        // Part B: Configuration caps MaxAllowedSolveSeconds at 1.5s -> 2s request MUST be rejected with 400 BEFORE creating any job!
        var shouldNotBeCalledStub = new StubHttpMessageHandler((req, ct) =>
            throw new InvalidOperationException("Solver must not be called when request exceeds MaxAllowedSolveSeconds."));

        await using (var cappedFactory = new CutOptimaWebApplicationFactory
        {
            CustomSolverHandler = shouldNotBeCalledStub,
            SolverMaxAllowedSolveSeconds = 1.5m
        })
        {
            await cappedFactory.InitializeAsync();
            var client = cappedFactory.CreateClient();
            await cappedFactory.LoginAsync(client, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

            var limitsJson = JsonDocument.Parse(await (await client.GetAsync("/api/cutting-jobs/limits")).Content.ReadAsStringAsync()).RootElement;
            Assert.Equal(1.5m, limitsJson.GetProperty("maxSolveSeconds").GetDecimal());

            var (machineId, stockId, orderId) = await GetSeeded2DIdsAsync(client);
            var rejected = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
                new RunOptimizationRequest(machineId, [stockId], [orderId], OptimizationMode.MinWaste, 2m));
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal(0, shouldNotBeCalledStub.CallCount);

            using var scope = cappedFactory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
            Assert.Equal(0, await db.CuttingJobs.CountAsync());
        }
    }

    [Fact]
    public async Task ClientDisconnectMidSolve_MarksJobFailedCancelled_DistinctFromTimeout_NoStockMovements()
    {
        var solverStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStub = new StubHttpMessageHandler(async (req, ct) =>
        {
            solverStarted.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(15), ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Valid2DFeasibleJson, Encoding.UTF8, "application/json")
            };
        });

        await using var factory = new CutOptimaWebApplicationFactory
        {
            CustomSolverHandler = slowStub,
            SolverTimeoutSeconds = 30
        };
        await factory.InitializeAsync();

        var client = factory.CreateClient();
        await factory.LoginAsync(client, "planner", CutOptimaWebApplicationFactory.PlannerPassword);
        var (machineId, stockId, orderId) = await GetSeeded2DIdsAsync(client);

        using var clientAbortCts = new CancellationTokenSource();
        var optimizeTask = client.PostAsJsonAsync(
            "/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machineId, [stockId], [orderId], OptimizationMode.MinWaste, 10m),
            clientAbortCts.Token);

        // Wait until the CuttingJob row has been persisted as Running and the solver HTTP call has started
        await solverStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        clientAbortCts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await optimizeTask);

        // Give the server's catch(OperationCanceledException) handler a brief moment to commit the Failed/Cancelled state
        CuttingJobDto? finalJob = null;
        for (var i = 0; i < 20; i++)
        {
            var jobs = await client.GetFromJsonAsync<List<CuttingJobDto>>("/api/cutting-jobs", CutOptimaWebApplicationFactory.JsonOpts);
            finalJob = jobs?.FirstOrDefault();
            if (finalJob is not null && finalJob.JobStatus != CuttingJobStatus.Running)
                break;
            await Task.Delay(100);
        }

        Assert.NotNull(finalJob);
        Assert.Equal(CuttingJobStatus.Failed, finalJob!.JobStatus);
        Assert.Equal(SolverOutcomeStatus.Cancelled, finalJob.SolverStatus);
        Assert.NotEqual(SolverOutcomeStatus.TransportTimeout, finalJob.SolverStatus);
        Assert.Contains("cancelled", finalJob.StatusReason, StringComparison.OrdinalIgnoreCase);

        // Zero stock movements or reservations created
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
        Assert.Equal(0, await db.StockMovements.CountAsync());
        Assert.Equal(0, await db.StockReservations.CountAsync());
    }

    [Fact]
    public async Task ProductionMode_EmptyDatabaseHealthReturns503_BootstrapMakesHealth200AndAllowsAdminLogin()
    {
        var dbName = $"CutOptima_Test_{Guid.NewGuid():N}";
        await using var emptyPassFactory = new CutOptimaWebApplicationFactory
        {
            EnvironmentName = "Production",
            OverrideAdminPassword = string.Empty
        };

        // Use a single shared SQL Server database across the entire bootstrap lifecycle
        var sharedConnectionString = emptyPassFactory.ConnectionString.Replace(emptyPassFactory.DatabaseName, dbName);
        emptyPassFactory.CustomConnectionString = sharedConnectionString;

        // 1. Create an EMPTY SQL Server database (0 tables, 0 migrations, 0 admins)
        var masterCsb = new SqlConnectionStringBuilder(sharedConnectionString) { InitialCatalog = "master" };
        await using (var conn = new SqlConnection(masterCsb.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE [{dbName}]";
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            var clientNoPass = emptyPassFactory.CreateClient();

            // 1a. Before bootstrap: /health MUST return HTTP 503 (schemaReady=false, adminInitialized=false)
            var beforeResp = await clientNoPass.GetAsync("/health");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, beforeResp.StatusCode);
            var beforeJson = JsonDocument.Parse(await beforeResp.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("unhealthy", beforeJson.GetProperty("status").GetString());
            Assert.Equal("connected", beforeJson.GetProperty("database").GetString());
            Assert.False(beforeJson.GetProperty("schemaReady").GetBoolean());
            Assert.False(beforeJson.GetProperty("adminInitialized").GetBoolean());

            // 2. Bootstrap WITHOUT AdminPassword -> fails with clear configuration error;
            //    even though migrations were applied, /health MUST STILL return HTTP 503 (adminInitialized=false)!
            using (var scope = emptyPassFactory.Services.CreateScope())
            {
                var seeder = scope.ServiceProvider.GetRequiredService<DbSeeder>();
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => seeder.BootstrapProductionAsync(includeDemoData: false));
                Assert.Contains("AdminPassword", ex.Message, StringComparison.OrdinalIgnoreCase);
            }

            var afterFailedBootstrap = await clientNoPass.GetAsync("/health");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, afterFailedBootstrap.StatusCode);
            var failedJson = JsonDocument.Parse(await afterFailedBootstrap.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("unhealthy", failedJson.GetProperty("status").GetString());
            Assert.True(failedJson.GetProperty("schemaReady").GetBoolean());
            Assert.False(failedJson.GetProperty("adminInitialized").GetBoolean());

            // 3. Re-run bootstrap on the SAME database WITH AdminPassword -> /health 200, Admin login 200, NO demo data!
            await using var prodFactory = new CutOptimaWebApplicationFactory
            {
                EnvironmentName = "Production",
                CustomConnectionString = sharedConnectionString,
                OverrideAdminPassword = CutOptimaWebApplicationFactory.AdminPassword
            };
            using (var scope = prodFactory.Services.CreateScope())
            {
                var seeder = scope.ServiceProvider.GetRequiredService<DbSeeder>();
                await seeder.BootstrapProductionAsync(includeDemoData: false);
            }

            var clientProd = prodFactory.CreateClient();
            var afterResp = await clientProd.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, afterResp.StatusCode);
            var afterJson = JsonDocument.Parse(await afterResp.Content.ReadAsStringAsync()).RootElement;
            Assert.Equal("healthy", afterJson.GetProperty("status").GetString());
            Assert.True(afterJson.GetProperty("schemaReady").GetBoolean());
            Assert.True(afterJson.GetProperty("adminInitialized").GetBoolean());

            var loginResp = await clientProd.PostAsJsonAsync("/api/auth/login",
                new LoginRequest("admin", CutOptimaWebApplicationFactory.AdminPassword));
            Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
            var auth = await loginResp.Content.ReadFromJsonAsync<AuthResponse>(CutOptimaWebApplicationFactory.JsonOpts);
            Assert.Equal("Admin", auth!.User.Role);

            // Default bootstrap must NOT seed demo materials, machines, stocks, or orders
            using (var scope = prodFactory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
                Assert.Equal(1, await db.Users.CountAsync(u => u.Role == UserRole.Admin));
                Assert.Equal(0, await db.MaterialTypes.CountAsync());
                Assert.Equal(0, await db.MachineProfiles.CountAsync());
                Assert.Equal(0, await db.StockItems.CountAsync());
                Assert.Equal(0, await db.Orders.CountAsync());
            }

            // 4. Re-run bootstrap again on the SAME database with a DIFFERENT password:
            //    no second Admin created, existing password NOT overwritten, /health stays 200!
            await using var secondBootstrapFactory = new CutOptimaWebApplicationFactory
            {
                EnvironmentName = "Production",
                CustomConnectionString = sharedConnectionString,
                OverrideAdminPassword = "DifferentSecondPassword!999"
            };
            using (var scope = secondBootstrapFactory.Services.CreateScope())
            {
                var seeder = scope.ServiceProvider.GetRequiredService<DbSeeder>();
                await seeder.BootstrapProductionAsync(includeDemoData: false);
            }

            using (var scope = secondBootstrapFactory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
                Assert.Equal(1, await db.Users.CountAsync(u => u.Role == UserRole.Admin));
            }

            // Original password still succeeds; second password rejected
            var origLogin = await clientProd.PostAsJsonAsync("/api/auth/login",
                new LoginRequest("admin", CutOptimaWebApplicationFactory.AdminPassword));
            Assert.Equal(HttpStatusCode.OK, origLogin.StatusCode);
            var changedLogin = await clientProd.PostAsJsonAsync("/api/auth/login",
                new LoginRequest("admin", "DifferentSecondPassword!999"));
            Assert.Equal(HttpStatusCode.Unauthorized, changedLogin.StatusCode);

            var finalHealth = await clientProd.GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, finalHealth.StatusCode);
        }
        finally
        {
            await using var conn = new SqlConnection(masterCsb.ConnectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"IF DB_ID(N'{dbName}') IS NOT NULL BEGIN ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{dbName}]; END";
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
