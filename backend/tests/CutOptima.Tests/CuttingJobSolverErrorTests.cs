using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Enums;
using CutOptima.Tests.Infrastructure;

namespace CutOptima.Tests;

internal sealed class StubHttpMessageHandler(
    Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{
    public int CallCount { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        CallCount++;
        return handler(request, cancellationToken);
    }
}

public sealed class CuttingJobSolverErrorTests
{
    private static async Task<(Guid MachineId, Guid StockId, Guid OrderId, int InitialQty)> GetSeeded2DIdsAsync(HttpClient client)
    {
        var machines = await client.GetFromJsonAsync<List<MachineProfileDto>>("/api/machine-profiles", CutOptimaWebApplicationFactory.JsonOpts);
        var stocks = await client.GetFromJsonAsync<List<StockItemDto>>("/api/stocks?mode=Sheet2D", CutOptimaWebApplicationFactory.JsonOpts);
        var orders = await client.GetFromJsonAsync<List<OrderDto>>("/api/orders?mode=Sheet2D", CutOptimaWebApplicationFactory.JsonOpts);

        var machine = machines!.First(m => m.Mode == CuttingMode.Sheet2D);
        var stock = stocks!.First(s => !s.IsRemnant);
        var order = orders!.First();
        return (machine.Id, stock.Id, order.Id, stock.Quantity);
    }

    [Fact]
    public async Task TimeoutWithValidatedCompleteAndPartialPlans_PreservesPlansAndLeavesInventoryUnchanged()
    {
        var callNum = 0;
        var stub = new StubHttpMessageHandler((req, ct) =>
        {
            callNum++;
            var json = callNum == 1
                ? """
                  {
                    "status": "FEASIBLE",
                    "status_reason": "Complete validated guillotine plan returned before time limit expired.",
                    "time_limit_reached": true,
                    "selected_strategy": "guillotine-BSSF-SAS-AREA",
                    "optimization_mode": "min_waste",
                    "objective_priority": "min_waste",
                    "solve_time_ms": 51.2,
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
                      "comparable": false,
                      "incomparable_reason": "Time budget expired before baseline calculation completed.",
                      "baseline_fulfilled_quantity": 0,
                      "optimized_fulfilled_quantity": 8,
                      "baseline_stock_used": 0,
                      "optimized_stock_used": 1,
                      "baseline_waste_percent": 0,
                      "optimized_waste_percent": 5.0,
                      "waste_reduction_percent": null,
                      "baseline_total_cost": 0,
                      "optimized_total_cost": 1200,
                      "cost_savings": null,
                      "cost_savings_percent": null
                    },
                    "sanity_check": {"passed": true, "errors": []}
                  }
                  """
                : """
                  {
                    "status": "PARTIAL",
                    "status_reason": "Partial validated guillotine plan returned before time limit expired.",
                    "time_limit_reached": true,
                    "selected_strategy": "guillotine-BSSF-SAS-AREA",
                    "optimization_mode": "min_waste",
                    "objective_priority": "min_waste",
                    "solve_time_ms": 50.8,
                    "total_sheets_used": 1,
                    "total_scrap_waste_area_mm2": 50000,
                    "total_reusable_remnant_area_mm2": 0,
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
                      "cut_steps": [],
                      "remnants": [],
                      "used_area_mm2": 403200,
                      "reusable_remnant_area_mm2": 0,
                      "scrap_waste_area_mm2": 5476800,
                      "waste_percent": 93.14,
                      "efficiency_percent": 6.86
                    }],
                    "remnants_generated": [],
                    "unfulfilled_orders": [{"order_item_id": "item-1", "requested_quantity": 4, "fulfilled_quantity": 1, "unfulfilled_quantity": 3}],
                    "baseline_comparison": {
                      "comparable": false,
                      "incomparable_reason": "Fulfilled items differ.",
                      "baseline_fulfilled_quantity": 2,
                      "optimized_fulfilled_quantity": 1,
                      "baseline_stock_used": 1,
                      "optimized_stock_used": 1,
                      "baseline_waste_percent": 50,
                      "optimized_waste_percent": 93.14,
                      "waste_reduction_percent": null,
                      "baseline_total_cost": 1200,
                      "optimized_total_cost": 1200,
                      "cost_savings": null,
                      "cost_savings_percent": null
                    },
                    "sanity_check": {"passed": true, "errors": []}
                  }
                  """;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        await using var factory = new CutOptimaWebApplicationFactory { CustomSolverHandler = stub };
        await factory.InitializeAsync();
        var client = factory.CreateClient();
        await factory.LoginAsync(client, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var (machineId, stockId, orderId, initialQty) = await GetSeeded2DIdsAsync(client);

        // 1. Complete plan with time_limit_reached=true -> FEASIBLE preserved, null savings preserved
        var r1 = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machineId, [stockId], [orderId], OptimizationMode.MinWaste, 0.05m));
        Assert.Equal(HttpStatusCode.Created, r1.StatusCode);
        var j1 = await r1.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(CuttingJobStatus.Completed, j1!.JobStatus);
        Assert.Equal(SolverOutcomeStatus.Feasible, j1.SolverStatus);
        Assert.True(j1.TimeLimitReached);
        Assert.Single(j1.Patterns);
        Assert.False(j1.BaselineComparable);
        Assert.Null(j1.WasteReductionPercent);
        Assert.Null(j1.CostSavings);

        // 2. Partial plan with time_limit_reached=true -> PARTIAL preserved, unfulfilled recorded
        var r2 = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machineId, [stockId], [orderId], OptimizationMode.MinWaste, 0.05m));
        Assert.Equal(HttpStatusCode.Created, r2.StatusCode);
        var j2 = await r2.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(CuttingJobStatus.Completed, j2!.JobStatus);
        Assert.Equal(SolverOutcomeStatus.Partial, j2.SolverStatus);
        Assert.True(j2.TimeLimitReached);
        Assert.Single(j2.Patterns);
        Assert.Equal(1, j2.UnfulfilledOrders.GetArrayLength());

        // Inventory must remain UNCHANGED!
        var stockAfter = await client.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stockId}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(initialQty, stockAfter!.Quantity);
        Assert.Equal(StockStatus.Available, stockAfter.Status);
    }

    [Fact]
    public async Task DistinctOutcomes_NoSolution_TransportTimeout_And_UnreachableSolver_LeaveInventoryUnchanged()
    {
        var mode = "no_solution";
        var stub = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (mode == "no_solution")
            {
                const string json = """
                {
                  "status": "NO_SOLUTION_WITHIN_TIME_LIMIT",
                  "status_reason": "Time budget expired before any validated plan could be found.",
                  "time_limit_reached": true,
                  "selected_strategy": "none",
                  "optimization_mode": "min_waste",
                  "objective_priority": "min_waste",
                  "solve_time_ms": 51.0,
                  "total_sheets_used": 0,
                  "total_scrap_waste_area_mm2": 0,
                  "total_reusable_remnant_area_mm2": 0,
                  "total_waste_percent": 0,
                  "total_efficiency_percent": 0,
                  "total_cost": 0,
                  "patterns": [],
                  "remnants_generated": [],
                  "unfulfilled_orders": [{"order_item_id": "item-1", "requested_quantity": 4, "fulfilled_quantity": 0, "unfulfilled_quantity": 4}],
                  "baseline_comparison": {"comparable": false, "baseline_fulfilled_quantity": 0, "optimized_fulfilled_quantity": 0, "baseline_stock_used": 0, "optimized_stock_used": 0, "baseline_waste_percent": 0, "optimized_waste_percent": 0, "baseline_total_cost": 0, "optimized_total_cost": 0},
                  "sanity_check": {"passed": true, "errors": []}
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }
            if (mode == "timeout")
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            throw new HttpRequestException("Connection refused (simulated unreachable solver)");
        });

        await using var factory = new CutOptimaWebApplicationFactory
        {
            CustomSolverHandler = stub,
            SolverTimeoutSeconds = 1,
            SolverMaxRetries = 1
        };
        await factory.InitializeAsync();
        var client = factory.CreateClient();
        await factory.LoginAsync(client, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var (machineId, stockId, orderId, initialQty) = await GetSeeded2DIdsAsync(client);

        // 1. Solver returned NO_SOLUTION_WITHIN_TIME_LIMIT (HTTP 201 with SolverStatus=NoSolutionWithinTimeLimit)
        mode = "no_solution";
        var respNoSol = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machineId, [stockId], [orderId], OptimizationMode.MinWaste, 0.05m));
        Assert.Equal(HttpStatusCode.Created, respNoSol.StatusCode);
        var jobNoSol = await respNoSol.Content.ReadFromJsonAsync<CuttingJobDto>(CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(SolverOutcomeStatus.NoSolutionWithinTimeLimit, jobNoSol!.SolverStatus);
        Assert.Empty(jobNoSol.Patterns);

        // 2. Transport timeout -> HTTP 504 GatewayTimeout + persisted as Failed/TransportTimeout
        mode = "timeout";
        var respTimeout = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machineId, [stockId], [orderId], OptimizationMode.MinWaste, 1m));
        Assert.Equal(HttpStatusCode.GatewayTimeout, respTimeout.StatusCode);
        var timeoutDoc = JsonDocument.Parse(await respTimeout.Content.ReadAsStringAsync());
        Assert.Equal("TransportTimeout", timeoutDoc.RootElement.GetProperty("solverStatus").GetString());
        var timeoutJobId = timeoutDoc.RootElement.GetProperty("jobId").GetGuid();
        var savedTimeoutJob = await client.GetFromJsonAsync<CuttingJobDto>($"/api/cutting-jobs/{timeoutJobId}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(CuttingJobStatus.Failed, savedTimeoutJob!.JobStatus);
        Assert.Equal(SolverOutcomeStatus.TransportTimeout, savedTimeoutJob.SolverStatus);

        // 3. Unreachable solver -> retries transient HttpRequestException, then HTTP 503 ServiceUnavailable
        mode = "unreachable";
        var callsBefore = stub.CallCount;
        var respUnreach = await client.PostAsJsonAsync("/api/cutting-jobs/optimize",
            new RunOptimizationRequest(machineId, [stockId], [orderId], OptimizationMode.MinWaste, 1m));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, respUnreach.StatusCode);
        Assert.Equal(2, stub.CallCount - callsBefore); // 1 initial + 1 retry!
        var unreachDoc = JsonDocument.Parse(await respUnreach.Content.ReadAsStringAsync());
        Assert.Equal("TransportUnavailable", unreachDoc.RootElement.GetProperty("solverStatus").GetString());

        // Inventory quantity must remain untouched across all 3 scenarios!
        var stockAfter = await client.GetFromJsonAsync<StockItemDto>($"/api/stocks/{stockId}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.Equal(initialQty, stockAfter!.Quantity);
    }
}
