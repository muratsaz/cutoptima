using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Enums;
using CutOptima.Tests.Infrastructure;

namespace CutOptima.Tests;

public sealed class LivePythonSolverIntegrationTests : IAsyncLifetime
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
                if (r.IsSuccessStatusCode)
                {
                    healthy = true;
                    break;
                }
            }
            catch
            {
                // Wait for uvicorn startup
            }
            await Task.Delay(250);
        }

        if (!healthy)
            throw new InvalidOperationException("Python solver-service did not become healthy in time.");

        _factory = new CutOptimaWebApplicationFactory
        {
            SolverBaseUrl = $"http://127.0.0.1:{_port}",
            SolverTimeoutSeconds = 20
        };
        await _factory.InitializeAsync();
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await _factory.DisposeAsync();
        if (_solverProcess is not null && !_solverProcess.HasExited)
        {
            _solverProcess.Kill(entireProcessTree: true);
            _solverProcess.Dispose();
        }
    }

    [Fact]
    public async Task LivePythonSolver_1D_And_2D_Optimize_PersistAndReloadCleanly()
    {
        var client = _factory.CreateClient();
        await _factory.LoginAsync(client, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var machines = await client.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var stocks1D = await client.GetFromJsonAsync<List<StockItemDto>>("/api/stocks?mode=Roll1D", CutOptimaWebApplicationFactory.JsonOpts);
        var orders1D = await client.GetFromJsonAsync<List<OrderDto>>("/api/orders?mode=Roll1D", CutOptimaWebApplicationFactory.JsonOpts);
        var stocks2D = await client.GetFromJsonAsync<List<StockItemDto>>("/api/stocks?mode=Sheet2D", CutOptimaWebApplicationFactory.JsonOpts);
        var orders2D = await client.GetFromJsonAsync<List<OrderDto>>("/api/orders?mode=Sheet2D", CutOptimaWebApplicationFactory.JsonOpts);

        // --- 1. Live 1D Roll Slitting ---
        var m1d = machines!.First(m => m.Mode == CuttingMode.Roll1D);
        var initial1DQty = stocks1D!.First(s => !s.IsRemnant).Quantity;

        var resp1D = await client.PostAsJsonAsync("/api/cutting-jobs/optimize", new RunOptimizationRequest(
            m1d.Id,
            stocks1D!.Select(s => s.Id).ToList(),
            [orders1D!.First().Id],
            OptimizationMode.MinWaste,
            10m));
        Assert.Equal(HttpStatusCode.Created, resp1D.StatusCode);

        var job1D = await resp1D.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(job1D);
        Assert.Equal(CuttingJobStatus.Completed, job1D!.JobStatus);
        Assert.Contains(job1D.SolverStatus, new[] { SolverOutcomeStatus.Optimal, SolverOutcomeStatus.Feasible });
        Assert.True(job1D.SanityCheckPassed);
        Assert.NotEmpty(job1D.Patterns);
        Assert.All(job1D.Patterns, p => Assert.Equal(2000m, p.StockLengthM));

        // Re-read persisted 1D job from SQL Server
        var reloaded1D = await client.GetFromJsonAsync<CuttingJobDto>($"/api/cutting-jobs/{job1D.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(job1D.Patterns.Count, reloaded1D!.Patterns.Count);
        Assert.Equal(2000m, reloaded1D.Patterns[0].StockLengthM);

        // Verify 1D stock quantity unchanged
        var stock1DAfter = await client.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stocks1D!.First(s => !s.IsRemnant).Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(initial1DQty, stock1DAfter!.Quantity);

        // --- 2. Live 2D Guillotine Sheet Cutting ---
        var m2d = machines!.First(m => m.Mode == CuttingMode.Sheet2D);
        var main2DStock = stocks2D!.First(s => !s.IsRemnant);
        var initial2DQty = main2DStock.Quantity;

        var resp2D = await client.PostAsJsonAsync("/api/cutting-jobs/optimize", new RunOptimizationRequest(
            m2d.Id,
            stocks2D!.Select(s => s.Id).ToList(),
            [orders2D!.First().Id],
            OptimizationMode.MinWaste,
            10m));
        Assert.Equal(HttpStatusCode.Created, resp2D.StatusCode);

        var job2D = await resp2D.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(job2D);
        Assert.Equal(CuttingJobStatus.Completed, job2D!.JobStatus);
        Assert.Equal(SolverOutcomeStatus.Feasible, job2D.SolverStatus);
        Assert.True(job2D.SanityCheckPassed);
        Assert.NotEmpty(job2D.Patterns);

        // Re-read persisted 2D job and verify CutSteps & Remnants survived SQL persistence
        var reloaded2D = await client.GetFromJsonAsync<CuttingJobDto>($"/api/cutting-jobs/{job2D.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotEmpty(reloaded2D!.Patterns);
        Assert.True(reloaded2D.Patterns[0].CutSteps.GetArrayLength() > 0);
        Assert.True(reloaded2D.RemnantsGenerated.GetArrayLength() > 0);

        // Verify 2D stock quantity unchanged
        var stock2DAfter = await client.GetFromJsonAsync<StockItemDto>($"/api/stocks/{main2DStock.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(initial2DQty, stock2DAfter!.Quantity);
    }
}
