using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Enums;
using CutOptima.Infrastructure.Persistence;
using CutOptima.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CutOptima.Tests;

public sealed class ProductionReadinessRegressionTests : IAsyncLifetime
{
    private Process? _solverProcess;
    private CutOptimaWebApplicationFactory _factory = null!;
    private int _port;

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async Task InitializeAsync()
    {
        _port = GetFreePort();
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", ".."));
        var solverDir = Path.Combine(repoRoot, "solver-service");
        var pythonExe = CutOptimaWebApplicationFactory.ResolveTestPythonExecutable(solverDir);

        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            Arguments = $"-m uvicorn app.main:app --host 127.0.0.1 --port {_port}",
            WorkingDirectory = solverDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.Environment["REQUIRE_API_KEY"] = "true";
        psi.Environment["SOLVER_API_KEY"] = CutOptimaWebApplicationFactory.SolverApiKey;

        _solverProcess = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Python solver-service.");

        using var probe = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_port}") };
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var healthy = false;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var r = await probe.GetAsync("/health");
                if (r.IsSuccessStatusCode) { healthy = true; break; }
            }
            catch { }
            await Task.Delay(250);
        }
        if (!healthy) throw new InvalidOperationException($"Python solver-service did not become healthy on port {_port}.");

        _factory = new CutOptimaWebApplicationFactory
        {
            SolverBaseUrl = $"http://127.0.0.1:{_port}",
            SolverTimeoutSeconds = 20
        };
        await _factory.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null) await _factory.DisposeAsync();
        if (_solverProcess is { HasExited: false })
        {
            try { _solverProcess.Kill(entireProcessTree: true); } catch { }
            _solverProcess.Dispose();
        }
    }

    [Fact]
    public async Task ReservedStock_CannotReduceWidthFrom2800To100_Returns409AndPreservesDimensions_CompatiblePlanCompletes()
    {
        var plannerClient = _factory.CreateClient();
        await _factory.LoginAsync(plannerClient, "planner", CutOptimaWebApplicationFactory.PlannerPassword);
        var operatorClient = _factory.CreateClient();
        await _factory.LoginAsync(operatorClient, "operator", CutOptimaWebApplicationFactory.OperatorPassword);

        var materials = await plannerClient.GetFromJsonAsync<List<MaterialTypeDto>>("/api/materials", CutOptimaWebApplicationFactory.JsonOpts);
        var machines = await plannerClient.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var orders = await plannerClient.GetFromJsonAsync<List<OrderDto>>("/api/orders", CutOptimaWebApplicationFactory.JsonOpts);

        var mdf = Assert.Single(materials!, m => m.Code == "MAT-MDF-18");
        var machine2D = Assert.Single(machines!, m => m.Code == "MCH-GUIL-01");
        var order2D = Assert.Single(orders!, o => o.OrderNumber == "ORD-2D-001");

        // Create dedicated 2800 x 2100 sheet stock
        var stockResp = await plannerClient.PostAsJsonAsync("/api/stocks", new CreateStockItemRequest(
            "STK-GUARD-2800", mdf.Id, CuttingMode.Sheet2D, 2800m, 2100m, null, 5, 1200m, false));
        Assert.Equal(HttpStatusCode.Created, stockResp.StatusCode);
        var stock = await stockResp.Content.ReadFromJsonAsync<StockItemDto>(CutOptimaWebApplicationFactory.JsonOpts);

        // Optimize & Approve
        var job = await (await plannerClient.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [stock!.Id], [order2D.Id], OptimizationMode.MinWaste, 10m)))
            .Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(HttpStatusCode.OK, (await plannerClient.PostAsync($"/api/cutting-jobs/{job!.Id}/approve", null)).StatusCode);

        // Attempt to shrink width from 2800mm -> 100mm while reserved -> MUST return 409 Conflict
        var shrinkResp = await plannerClient.PutAsJsonAsync($"/api/stocks/{stock.Id}",
            new UpdateStockItemRequest(100m, 2100m, null, 4, 1200m, false, StockStatus.Available));
        Assert.Equal(HttpStatusCode.Conflict, shrinkResp.StatusCode);

        // Attempt to mark status Consumed while reserved -> MUST return 409 Conflict
        var statusResp = await plannerClient.PutAsJsonAsync($"/api/stocks/{stock.Id}",
            new UpdateStockItemRequest(2800m, 2100m, null, 4, 1200m, false, StockStatus.Consumed));
        Assert.Equal(HttpStatusCode.Conflict, statusResp.StatusCode);

        // Verify dimensions & status remained unchanged
        var afterEdit = await plannerClient.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stock.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(2800m, afterEdit!.WidthMm);
        Assert.Equal(2100m, afterEdit.HeightMm);
        Assert.Equal(StockStatus.Available, afterEdit.Status);

        // Compatible plan still completes cleanly
        var completeResp = await operatorClient.PostAsync($"/api/cutting-jobs/{job.Id}/complete", null);
        Assert.Equal(HttpStatusCode.OK, completeResp.StatusCode);
        var completed = await completeResp.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(ProductionStatus.Executed, completed!.ProductionStatus);
    }

    [Fact]
    public async Task ConcurrentStockDimensionEdit_And_PlanApproval_NeverCommitIncompatibleState()
    {
        var planner1 = _factory.CreateClient();
        var planner2 = _factory.CreateClient();
        await _factory.LoginAsync(planner1, "planner", CutOptimaWebApplicationFactory.PlannerPassword);
        await _factory.LoginAsync(planner2, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var materials = await planner1.GetFromJsonAsync<List<MaterialTypeDto>>("/api/materials", CutOptimaWebApplicationFactory.JsonOpts);
        var machines = await planner1.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var orders = await planner1.GetFromJsonAsync<List<OrderDto>>("/api/orders", CutOptimaWebApplicationFactory.JsonOpts);

        var mdf = Assert.Single(materials!, m => m.Code == "MAT-MDF-18");
        var machine2D = Assert.Single(machines!, m => m.Code == "MCH-GUIL-01");
        var order2D = Assert.Single(orders!, o => o.OrderNumber == "ORD-2D-001");

        var stock = await (await planner1.PostAsJsonAsync("/api/stocks", new CreateStockItemRequest(
            "STK-RACE-EDIT-2800", mdf.Id, CuttingMode.Sheet2D, 2800m, 2100m, null, 5, 1200m, false)))
            .Content.ReadFromJsonAsync<StockItemDto>(CutOptimaWebApplicationFactory.JsonOpts);

        var job = await (await planner1.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [stock!.Id], [order2D.Id], OptimizationMode.MinWaste, 10m)))
            .Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);

        // Fire incompatible dimension edit (2800 -> 100) AND plan approval concurrently
        var approveTask = planner1.PostAsync($"/api/cutting-jobs/{job!.Id}/approve", null);
        var editTask = planner2.PutAsJsonAsync($"/api/stocks/{stock.Id}",
            new UpdateStockItemRequest(100m, 2100m, null, 5, 1200m, false, StockStatus.Available));

        var responses = await Task.WhenAll(approveTask, editTask);
        var approveCode = responses[0].StatusCode;
        var editCode = responses[1].StatusCode;

        // Exactly one succeeds (200) and the other conflicts (409)
        Assert.True(
            (approveCode == HttpStatusCode.OK && editCode == HttpStatusCode.Conflict) ||
            (approveCode == HttpStatusCode.Conflict && editCode == HttpStatusCode.OK),
            $"Expected exactly one 200 and one 409, got Approve={approveCode}, Edit={editCode}");

        var finalJob = await planner1.GetFromJsonAsync<CuttingJobDto>($"/api/cutting-jobs/{job.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        var finalStock = await planner1.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stock.Id}", CutOptimaWebApplicationFactory.JsonOpts);

        if (finalJob!.ProductionStatus == ProductionStatus.Approved)
        {
            Assert.Equal(2800m, finalStock!.WidthMm);
        }
        else
        {
            Assert.Equal(ProductionStatus.Draft, finalJob.ProductionStatus);
            Assert.Equal(100m, finalStock!.WidthMm);
            Assert.Empty(finalJob.Reservations!);
        }
    }

    [Fact]
    public async Task OperatorCompletion_WhenSourceStockDimensionsMismatchPattern_Returns409WithZeroConsumptionAndZeroRemnants()
    {
        var plannerClient = _factory.CreateClient();
        await _factory.LoginAsync(plannerClient, "planner", CutOptimaWebApplicationFactory.PlannerPassword);
        var operatorClient = _factory.CreateClient();
        await _factory.LoginAsync(operatorClient, "operator", CutOptimaWebApplicationFactory.OperatorPassword);

        var materials = await plannerClient.GetFromJsonAsync<List<MaterialTypeDto>>("/api/materials", CutOptimaWebApplicationFactory.JsonOpts);
        var machines = await plannerClient.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var orders = await plannerClient.GetFromJsonAsync<List<OrderDto>>("/api/orders", CutOptimaWebApplicationFactory.JsonOpts);

        var mdf = Assert.Single(materials!, m => m.Code == "MAT-MDF-18");
        var machine2D = Assert.Single(machines!, m => m.Code == "MCH-GUIL-01");
        var order2D = Assert.Single(orders!, o => o.OrderNumber == "ORD-2D-001");

        var stock = await (await plannerClient.PostAsJsonAsync("/api/stocks", new CreateStockItemRequest(
            "STK-MISMATCH-2800", mdf.Id, CuttingMode.Sheet2D, 2800m, 2100m, null, 3, 1200m, false)))
            .Content.ReadFromJsonAsync<StockItemDto>(CutOptimaWebApplicationFactory.JsonOpts);

        var job = await (await plannerClient.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [stock!.Id], [order2D.Id], OptimizationMode.MinWaste, 10m)))
            .Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(HttpStatusCode.OK, (await plannerClient.PostAsync($"/api/cutting-jobs/{job!.Id}/approve", null)).StatusCode);

        // Simulate out-of-band DB corruption shrinking stock width to 100mm
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
            await db.StockItems.Where(s => s.Id == stock.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WidthMm, 100m));
        }

        // Operator completion MUST abort with 409 Conflict and produce ZERO consumption or remnants
        var completeResp = await operatorClient.PostAsync($"/api/cutting-jobs/{job.Id}/complete", null);
        Assert.Equal(HttpStatusCode.Conflict, completeResp.StatusCode);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
            var persisted = await db.CuttingJobs.AsNoTracking()
                .Include(j => j.Reservations)
                .Include(j => j.StockMovements)
                .FirstAsync(j => j.Id == job.Id);

            Assert.Equal(ProductionStatus.Approved, persisted.ProductionStatus);
            Assert.All(persisted.Reservations, r => Assert.Equal(StockReservationStatus.Reserved, r.Status));
            Assert.DoesNotContain(persisted.StockMovements, m => m.MovementType == StockMovementType.Consumed);
            Assert.DoesNotContain(persisted.StockMovements, m => m.MovementType == StockMovementType.RemnantCreated);
            Assert.False(await db.StockItems.AnyAsync(s => s.SourceCuttingJobId == job.Id));
        }
    }

    [Fact]
    public async Task HealthEndpoint_Returns200WhenSqlReachable_And503WhenSqlUnreachable()
    {
        // 1. Healthy SQL Server -> HTTP 200
        var healthyClient = _factory.CreateClient();
        var okResp = await healthyClient.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        var okJson = JsonDocument.Parse(await okResp.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("healthy", okJson.GetProperty("status").GetString());
        Assert.Equal("connected", okJson.GetProperty("database").GetString());

        // 2. Unreachable SQL Server -> HTTP 503 ServiceUnavailable
        await using var downFactory = new CutOptimaWebApplicationFactory
        {
            CustomConnectionString = "Server=127.0.0.1,14999;Database=UnreachableDb;User Id=sa;Password=Dummy!123;TrustServerCertificate=True;Connect Timeout=1;"
        };
        var downClient = downFactory.CreateClient();
        var downResp = await downClient.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, downResp.StatusCode);
        var downJson = JsonDocument.Parse(await downResp.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("unhealthy", downJson.GetProperty("status").GetString());
        Assert.Equal("unreachable", downJson.GetProperty("database").GetString());
    }
}
