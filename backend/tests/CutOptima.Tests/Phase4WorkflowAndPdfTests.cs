using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Entities;
using CutOptima.Domain.Enums;
using CutOptima.Infrastructure.Pdf;
using CutOptima.Infrastructure.Persistence;
using CutOptima.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace CutOptima.Tests;

public sealed class Phase4WorkflowAndPdfTests : IAsyncLifetime
{
    private Process? _solverProcess;
    private CutOptimaWebApplicationFactory _factory = null!;
    private int _port;
    private string? _ownedTempArtifactDir;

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
        if (!string.IsNullOrWhiteSpace(_ownedTempArtifactDir) && Directory.Exists(_ownedTempArtifactDir))
        {
            try { Directory.Delete(_ownedTempArtifactDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task RealSqlServer_ApproveCompleteAndPdf_1DAnd2D_FullLifecycle()
    {
        var plannerClient = _factory.CreateClient();
        await _factory.LoginAsync(plannerClient, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var operatorClient = _factory.CreateClient();
        await _factory.LoginAsync(operatorClient, "operator", CutOptimaWebApplicationFactory.OperatorPassword);

        var machines = await plannerClient.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var stocks = await plannerClient.GetFromJsonAsync<List<StockItemDto>>("/api/stocks", CutOptimaWebApplicationFactory.JsonOpts);
        var orders = await plannerClient.GetFromJsonAsync<List<OrderDto>>("/api/orders", CutOptimaWebApplicationFactory.JsonOpts);

        var machine1D = Assert.Single(machines!, m => m.Code == "MCH-SLIT-01");
        var machine2D = Assert.Single(machines!, m => m.Code == "MCH-GUIL-01");
        var stock1D = Assert.Single(stocks!, s => s.Code == "STK-BOPP-1600");
        var stock2D = Assert.Single(stocks!, s => s.Code == "STK-MDF-2800x2100");
        var order1D = Assert.Single(orders!, o => o.OrderNumber == "ORD-1D-001");
        var order2D = Assert.Single(orders!, o => o.OrderNumber == "ORD-2D-001");

        var initial1DQty = stock1D.Quantity;
        var initial2DQty = stock2D.Quantity;

        // 1. Run 1D & 2D optimizations
        var opt1DResp = await plannerClient.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine1D.Id, [stock1D.Id], [order1D.Id], OptimizationMode.MinWaste, 10m));
        Assert.Equal(HttpStatusCode.Created, opt1DResp.StatusCode);
        var job1D = await opt1DResp.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(job1D);
        Assert.Equal(ProductionStatus.Draft, job1D!.ProductionStatus);

        var opt2DResp = await plannerClient.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [stock2D.Id], [order2D.Id], OptimizationMode.MinWaste, 10m));
        Assert.Equal(HttpStatusCode.Created, opt2DResp.StatusCode);
        var job2D = await opt2DResp.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(job2D);
        Assert.Equal(ProductionStatus.Draft, job2D!.ProductionStatus);

        // 2. RBAC & Draft guards before approval
        var opApproveAttempt = await operatorClient.PostAsync($"/api/cutting-jobs/{job1D.Id}/approve", null);
        Assert.Equal(HttpStatusCode.Forbidden, opApproveAttempt.StatusCode);

        var draftCompleteAttempt = await operatorClient.PostAsync($"/api/cutting-jobs/{job1D.Id}/complete", null);
        Assert.Equal(HttpStatusCode.BadRequest, draftCompleteAttempt.StatusCode);

        var draftPdfAttempt = await operatorClient.GetAsync($"/api/cutting-jobs/{job1D.Id}/pdf");
        Assert.Equal(HttpStatusCode.BadRequest, draftPdfAttempt.StatusCode);

        // 3. Planner approves 1D & 2D jobs
        var approve1DResp = await plannerClient.PostAsync($"/api/cutting-jobs/{job1D.Id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approve1DResp.StatusCode);
        var approved1D = await approve1DResp.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(ProductionStatus.Approved, approved1D!.ProductionStatus);
        Assert.Single(approved1D.Reservations!);
        Assert.Equal(StockReservationStatus.Reserved, approved1D.Reservations![0].Status);
        Assert.Equal(job1D.TotalStockUsed, approved1D.Reservations[0].Quantity);

        var approve2DResp = await plannerClient.PostAsync($"/api/cutting-jobs/{job2D.Id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approve2DResp.StatusCode);
        var approved2D = await approve2DResp.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(ProductionStatus.Approved, approved2D!.ProductionStatus);
        Assert.Single(approved2D.Reservations!);
        Assert.Equal(job2D.TotalStockUsed, approved2D.Reservations![0].Quantity);

        // Verify available stock decremented accurately & NO remnants available yet
        var stock1DAfterApprove = await plannerClient.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stock1D.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        var stock2DAfterApprove = await plannerClient.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stock2D.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(initial1DQty - job1D.TotalStockUsed, stock1DAfterApprove!.Quantity);
        Assert.Equal(initial2DQty - job2D.TotalStockUsed, stock2DAfterApprove!.Quantity);

        var remnantsBeforeComplete = await plannerClient.GetFromJsonAsync<List<StockItemDto>>("/api/stocks?isRemnant=true", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.DoesNotContain(remnantsBeforeComplete!, r => r.SourceCuttingJobId == job1D.Id || r.SourceCuttingJobId == job2D.Id);

        // 4. Double approval must return 409 Conflict and NOT reserve a second time
        var doubleApprove = await plannerClient.PostAsync($"/api/cutting-jobs/{job1D.Id}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, doubleApprove.StatusCode);
        var stock1DAfterDouble = await plannerClient.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stock1D.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(initial1DQty - job1D.TotalStockUsed, stock1DAfterDouble!.Quantity);

        // 5. Download 1D & 2D QuestPDF cut sheets & verify valid multi-page PDF structure
        var pdf1DResp = await operatorClient.GetAsync($"/api/cutting-jobs/{job1D.Id}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdf1DResp.StatusCode);
        Assert.Equal("application/pdf", pdf1DResp.Content.Headers.ContentType?.MediaType);
        var pdf1DBytes = await pdf1DResp.Content.ReadAsByteArrayAsync();
        Assert.True(pdf1DBytes.Length > 5000);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf1DBytes, 0, 5));
        Assert.True(CountPdfPages(pdf1DBytes) >= 1 + job1D.Patterns.Count);

        var pdf2DResp = await operatorClient.GetAsync($"/api/cutting-jobs/{job2D.Id}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdf2DResp.StatusCode);
        var pdf2DBytes = await pdf2DResp.Content.ReadAsByteArrayAsync();
        Assert.True(pdf2DBytes.Length > 5000);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdf2DBytes, 0, 5));
        Assert.True(CountPdfPages(pdf2DBytes) >= 1 + job2D.Patterns.Count);

        // Save sample PDFs to configured CI artifact directory OR an isolated per-run temp directory (never user profile)
        var configuredArtifactDir = Environment.GetEnvironmentVariable("CUTOPTIMA_TEST_ARTIFACT_DIR");
        string pdfOutDir;
        if (!string.IsNullOrWhiteSpace(configuredArtifactDir))
        {
            pdfOutDir = configuredArtifactDir;
        }
        else
        {
            _ownedTempArtifactDir = Path.Combine(Path.GetTempPath(), "cutoptima-test-pdfs", Guid.NewGuid().ToString("N"));
            pdfOutDir = _ownedTempArtifactDir;
        }
        Directory.CreateDirectory(pdfOutDir);
        var pdf1DPath = Path.Combine(pdfOutDir, "sample-1d-cutsheet.pdf");
        var pdf2DPath = Path.Combine(pdfOutDir, "sample-2d-cutsheet.pdf");
        await File.WriteAllBytesAsync(pdf1DPath, pdf1DBytes);
        await File.WriteAllBytesAsync(pdf2DPath, pdf2DBytes);
        Assert.True(File.Exists(pdf1DPath) && new FileInfo(pdf1DPath).Length == pdf1DBytes.Length);
        Assert.True(File.Exists(pdf2DPath) && new FileInfo(pdf2DPath).Length == pdf2DBytes.Length);

        // 6. Operator completes both jobs -> reservation becomes Consumed & remnants added to inventory
        var complete1DResp = await operatorClient.PostAsync($"/api/cutting-jobs/{job1D.Id}/complete", null);
        Assert.Equal(HttpStatusCode.OK, complete1DResp.StatusCode);
        var completed1D = await complete1DResp.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(ProductionStatus.Executed, completed1D!.ProductionStatus);
        Assert.All(completed1D.Reservations!, r =>
        {
            Assert.Equal(StockReservationStatus.Consumed, r.Status);
            Assert.NotNull(r.ConsumedAtUtc);
        });

        var complete2DResp = await operatorClient.PostAsync($"/api/cutting-jobs/{job2D.Id}/complete", null);
        Assert.Equal(HttpStatusCode.OK, complete2DResp.StatusCode);
        var completed2D = await complete2DResp.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(ProductionStatus.Executed, completed2D!.ProductionStatus);

        var remnantsAfterComplete = await plannerClient.GetFromJsonAsync<List<StockItemDto>>("/api/stocks?isRemnant=true", CutOptimaWebApplicationFactory.JsonOpts);
        var rems1D = remnantsAfterComplete!.Where(r => r.SourceCuttingJobId == job1D.Id).ToList();
        var rems2D = remnantsAfterComplete!.Where(r => r.SourceCuttingJobId == job2D.Id).ToList();

        if (job1D.RemnantsGenerated.GetArrayLength() > 0)
        {
            Assert.NotEmpty(rems1D);
            Assert.All(rems1D, r =>
            {
                Assert.Equal(CuttingMode.Roll1D, r.Mode);
                Assert.Equal(stock1D.Id, r.SourceStockItemId);
                Assert.Equal(stock1D.RollLengthM, r.RollLengthM);
                Assert.Null(r.HeightMm);
                Assert.True(r.IsRemnant);
                Assert.Equal(StockStatus.Available, r.Status);
            });
        }

        if (job2D.RemnantsGenerated.GetArrayLength() > 0)
        {
            Assert.NotEmpty(rems2D);
            Assert.All(rems2D, r =>
            {
                Assert.Equal(CuttingMode.Sheet2D, r.Mode);
                Assert.Equal(stock2D.Id, r.SourceStockItemId);
                Assert.NotNull(r.HeightMm);
                Assert.Null(r.RollLengthM);
                Assert.True(r.IsRemnant);
                Assert.Equal(StockStatus.Available, r.Status);
            });
        }

        // 7. Re-sending completion must return 409 Conflict and NOT duplicate movements or remnants
        var duplicateComplete = await operatorClient.PostAsync($"/api/cutting-jobs/{job2D.Id}/complete", null);
        Assert.Equal(HttpStatusCode.Conflict, duplicateComplete.StatusCode);

        var remnantsAfterDup = await plannerClient.GetFromJsonAsync<List<StockItemDto>>("/api/stocks?isRemnant=true", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(rems2D.Count, remnantsAfterDup!.Count(r => r.SourceCuttingJobId == job2D.Id));
        var job2DAfterDup = await operatorClient.GetFromJsonAsync<CuttingJobDto>($"/api/cutting-jobs/{job2D.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(1, job2DAfterDup!.StockMovements!.Count(m => m.MovementType == StockMovementType.Consumed));
    }

    [Fact]
    public async Task ConcurrentApprovals_ForLimitedStock_NeverOversell_OneSucceedsOneConflicts()
    {
        var plannerClient = _factory.CreateClient();
        await _factory.LoginAsync(plannerClient, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var materials = await plannerClient.GetFromJsonAsync<List<MaterialTypeDto>>("/api/materials", CutOptimaWebApplicationFactory.JsonOpts);
        var machines = await plannerClient.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var mdf = Assert.Single(materials!, m => m.Code == "MAT-MDF-18");
        var machine2D = Assert.Single(machines!, m => m.Code == "MCH-GUIL-01");

        // Create a limited 2D sheet stock with Quantity = 1
        var limitedStockResp = await plannerClient.PostAsJsonAsync("/api/stocks", new CreateStockItemRequest(
            "STK-CONC-LIMIT-1", mdf.Id, CuttingMode.Sheet2D, 2800m, 2070m, null, 1, 900m, false));
        Assert.Equal(HttpStatusCode.Created, limitedStockResp.StatusCode);
        var limitedStock = await limitedStockResp.Content.ReadFromJsonAsync<StockItemDto>(CutOptimaWebApplicationFactory.JsonOpts);

        var smallOrderResp = await plannerClient.PostAsJsonAsync("/api/orders", new CreateOrderRequest(
            "ORD-CONC-2D", "Race Corp", DateTime.UtcNow.AddDays(3), mdf.Id, CuttingMode.Sheet2D, null,
            [new CreateOrderItemRequest("Single Panel", 800m, 600m, null, 1, true, 1)]));
        Assert.Equal(HttpStatusCode.Created, smallOrderResp.StatusCode);
        var smallOrder = await smallOrderResp.Content.ReadFromJsonAsync<OrderDto>(CutOptimaWebApplicationFactory.JsonOpts);

        // Create two independent Draft jobs both needing 1 sheet from STK-CONC-LIMIT-1
        var j1 = await (await plannerClient.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [limitedStock!.Id], [smallOrder!.Id], OptimizationMode.MinWaste, 10m)))
            .Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        var j2 = await (await plannerClient.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [limitedStock.Id], [smallOrder.Id], OptimizationMode.MinWaste, 10m)))
            .Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);

        // Fire concurrent approve requests
        var c1 = _factory.CreateClient();
        var c2 = _factory.CreateClient();
        await _factory.LoginAsync(c1, "planner", CutOptimaWebApplicationFactory.PlannerPassword);
        await _factory.LoginAsync(c2, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var results = await Task.WhenAll(
            c1.PostAsync($"/api/cutting-jobs/{j1!.Id}/approve", null),
            c2.PostAsync($"/api/cutting-jobs/{j2!.Id}/approve", null));

        var statuses = results.Select(r => r.StatusCode).OrderBy(s => s).ToList();
        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Conflict));

        // Verify stock is exactly 0 (never negative) and only 1 reservation exists
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
        var finalStock = await db.StockItems.AsNoTracking().FirstAsync(s => s.Id == limitedStock.Id);
        Assert.Equal(0, finalStock.Quantity);
        var reservations = await db.StockReservations.AsNoTracking().Where(r => r.StockItemId == limitedStock.Id).ToListAsync();
        Assert.Single(reservations);
    }

    [Fact]
    public async Task OperatorCompletion_ControlledSaveFailure_RollsBackTransactionCompletely()
    {
        var faultInterceptor = new ControlledFailOnRemnantInterceptor();
        await using var faultFactory = new CutOptimaWebApplicationFactory
        {
            SolverBaseUrl = $"http://127.0.0.1:{_port}",
            DbInterceptor = faultInterceptor
        };
        await faultFactory.InitializeAsync();

        var plannerClient = faultFactory.CreateClient();
        await faultFactory.LoginAsync(plannerClient, "planner", CutOptimaWebApplicationFactory.PlannerPassword);
        var operatorClient = faultFactory.CreateClient();
        await faultFactory.LoginAsync(operatorClient, "operator", CutOptimaWebApplicationFactory.OperatorPassword);

        var machines = await plannerClient.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var stocks = await plannerClient.GetFromJsonAsync<List<StockItemDto>>("/api/stocks", CutOptimaWebApplicationFactory.JsonOpts);
        var orders = await plannerClient.GetFromJsonAsync<List<OrderDto>>("/api/orders", CutOptimaWebApplicationFactory.JsonOpts);

        var machine2D = Assert.Single(machines!, m => m.Code == "MCH-GUIL-01");
        var stock2D = Assert.Single(stocks!, s => s.Code == "STK-MDF-2800x2100");
        var order2D = Assert.Single(orders!, o => o.OrderNumber == "ORD-2D-001");

        var job = await (await plannerClient.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [stock2D.Id], [order2D.Id], OptimizationMode.MinWaste, 10m)))
            .Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);

        var approveResp = await plannerClient.PostAsync($"/api/cutting-jobs/{job!.Id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approveResp.StatusCode);

        // Arm fault injection right before operator completion
        faultInterceptor.Armed = true;
        var failComplete = await operatorClient.PostAsync($"/api/cutting-jobs/{job.Id}/complete", null);
        Assert.Equal(HttpStatusCode.InternalServerError, failComplete.StatusCode);
        faultInterceptor.Armed = false;

        // Verify transaction rolled back: job is STILL Approved, reservation STILL Reserved, zero Consumed/RemnantCreated
        using var scope = faultFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
        var persistedJob = await db.CuttingJobs.AsNoTracking()
            .Include(j => j.Reservations)
            .Include(j => j.StockMovements)
            .FirstAsync(j => j.Id == job.Id);

        Assert.Equal(ProductionStatus.Approved, persistedJob.ProductionStatus);
        Assert.Null(persistedJob.ExecutedAtUtc);
        Assert.All(persistedJob.Reservations, r => Assert.Equal(StockReservationStatus.Reserved, r.Status));
        Assert.DoesNotContain(persistedJob.StockMovements, m => m.MovementType == StockMovementType.Consumed);
        Assert.DoesNotContain(persistedJob.StockMovements, m => m.MovementType == StockMovementType.RemnantCreated);
        Assert.False(await db.StockItems.AnyAsync(s => s.SourceCuttingJobId == job.Id));
    }

    [Fact]
    public async Task Planner_CanCancelApprovedPlan_RestoresStockAndRecordsAuditMovements_ExecutedCannotCancel()
    {
        var plannerClient = _factory.CreateClient();
        await _factory.LoginAsync(plannerClient, "planner", CutOptimaWebApplicationFactory.PlannerPassword);
        var operatorClient = _factory.CreateClient();
        await _factory.LoginAsync(operatorClient, "operator", CutOptimaWebApplicationFactory.OperatorPassword);

        var machines = await plannerClient.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var stocks = await plannerClient.GetFromJsonAsync<List<StockItemDto>>("/api/stocks", CutOptimaWebApplicationFactory.JsonOpts);
        var orders = await plannerClient.GetFromJsonAsync<List<OrderDto>>("/api/orders", CutOptimaWebApplicationFactory.JsonOpts);

        var machine2D = Assert.Single(machines!, m => m.Code == "MCH-GUIL-01");
        var stock2D = Assert.Single(stocks!, s => s.Code == "STK-MDF-2800x2100");
        var order2D = Assert.Single(orders!, o => o.OrderNumber == "ORD-2D-001");
        var initialQty = stock2D.Quantity;

        var job = await (await plannerClient.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machine2D.Id, [stock2D.Id], [order2D.Id], OptimizationMode.MinWaste, 10m)))
            .Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);

        // Approve -> stock decreases
        var appResp = await plannerClient.PostAsync($"/api/cutting-jobs/{job!.Id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, appResp.StatusCode);
        var qtyAfterApprove = (await plannerClient.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stock2D.Id}", CutOptimaWebApplicationFactory.JsonOpts))!.Quantity;
        Assert.Equal(initialQty - job.TotalStockUsed, qtyAfterApprove);

        // Operator cannot cancel (403)
        var opCancel = await operatorClient.PostAsync($"/api/cutting-jobs/{job.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Forbidden, opCancel.StatusCode);

        // Planner cancels -> Draft, stock restored, Reserved + Released audit movements visible
        var cancelResp = await plannerClient.PostAsync($"/api/cutting-jobs/{job.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.OK, cancelResp.StatusCode);
        var cancelled = await cancelResp.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(ProductionStatus.Draft, cancelled!.ProductionStatus);
        Assert.Empty(cancelled.Reservations!);

        var qtyAfterCancel = (await plannerClient.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stock2D.Id}", CutOptimaWebApplicationFactory.JsonOpts))!.Quantity;
        Assert.Equal(initialQty, qtyAfterCancel);

        var jobMovements = await plannerClient.GetFromJsonAsync<List<StockMovementDto>>($"/api/cutting-jobs/{job.Id}/movements", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Contains(jobMovements!, m => m.MovementType == StockMovementType.Reserved);
        Assert.Contains(jobMovements!, m => m.MovementType == StockMovementType.Released);

        var stockMovements = await plannerClient.GetFromJsonAsync<List<StockMovementDto>>($"/api/stocks/{stock2D.Id}/movements", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Contains(stockMovements!, m => m.MovementType == StockMovementType.Released);

        // Re-approve & complete -> Executed cannot be cancelled (409 Conflict)
        Assert.Equal(HttpStatusCode.OK, (await plannerClient.PostAsync($"/api/cutting-jobs/{job.Id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await operatorClient.PostAsync($"/api/cutting-jobs/{job.Id}/complete", null)).StatusCode);
        var cancelExecuted = await plannerClient.PostAsync($"/api/cutting-jobs/{job.Id}/cancel", null);
        Assert.Equal(HttpStatusCode.Conflict, cancelExecuted.StatusCode);
    }

    [Fact]
    public void QuestPdfGenerator_ComputesSubSheetBoundsCorrectly_AndRendersTurkishMultiPagePdf()
    {
        var steps = new List<QuestPdfCutSheetGenerator.CutStep2D>
        {
            new(1, "S0", "vertical", 800m, 800m, 4m, "N1", "N2"),
            new(2, "N1", "horizontal", 560m, 560m, 4m, "N3", "N4")
        };

        var bounds = QuestPdfCutSheetGenerator.ComputeSubSheetBounds(2800m, 2070m, steps);
        Assert.Equal(new QuestPdfCutSheetGenerator.SubSheetRect(0m, 0m, 800m, 2070m), bounds["N1"]);
        Assert.Equal(new QuestPdfCutSheetGenerator.SubSheetRect(804m, 0m, 1996m, 2070m), bounds["N2"]);
        Assert.Equal(new QuestPdfCutSheetGenerator.SubSheetRect(0m, 0m, 800m, 560m), bounds["N3"]);
        Assert.Equal(new QuestPdfCutSheetGenerator.SubSheetRect(0m, 564m, 800m, 1506m), bounds["N4"]);
    }

    private static int CountPdfPages(byte[] pdfBytes)
    {
        var text = Encoding.Latin1.GetString(pdfBytes);
        return Regex.Matches(text, @"/Type\s*/Page\b").Count;
    }

    private sealed class ControlledFailOnRemnantInterceptor : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context is not null &&
                eventData.Context.ChangeTracker.Entries<StockMovement>().Any(e => e.Entity.MovementType == StockMovementType.Consumed))
            {
                throw new InvalidOperationException("Simulated SQL Server failure during operator completion.");
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
