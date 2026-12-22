using System.Net;
using System.Net.Http.Json;
using CutOptima.Application.DTOs;
using CutOptima.Infrastructure.Persistence;
using CutOptima.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CutOptima.Tests;

public sealed class OrderUpdateRegressionTests : IClassFixture<CutOptimaWebApplicationFactory>
{
    private readonly CutOptimaWebApplicationFactory _factory;

    public OrderUpdateRegressionTests(CutOptimaWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Planner_UpdatesExisting1DAnd2DOrderItemQuantitiesFrom4To5_PreservesFieldsAndCounts()
    {
        var client = _factory.CreateClient();
        await _factory.LoginAsync(client, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var initialOrders = await client.GetFromJsonAsync<List<OrderDto>>("/api/orders", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(initialOrders);
        var order1D = Assert.Single(initialOrders!, o => o.OrderNumber == "ORD-1D-001");
        var order2D = Assert.Single(initialOrders!, o => o.OrderNumber == "ORD-2D-001");

        int totalOrdersBefore;
        int totalItemsBefore;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
            totalOrdersBefore = await db.Orders.CountAsync();
            totalItemsBefore = await db.OrderItems.CountAsync();
        }

        // 1) Update 1D order: change 450mm Film quantity 4 -> 5, keep 360mm Film at 6 and RequiredLengthM = 2000
        var req1D = new UpdateOrderRequest(
            order1D.CustomerName,
            order1D.DueDateUtc,
            order1D.Notes,
            order1D.Items.Select(i => new CreateOrderItemRequest(
                i.Label,
                i.WidthMm,
                i.HeightMm,
                i.RequiredLengthM,
                i.Label == "450mm Film" ? 5 : i.Quantity,
                i.AllowRotation,
                i.Priority)).ToList());

        var put1DResp = await client.PutAsJsonAsync($"/api/orders/{order1D.Id}", req1D);
        var put1DBody = await put1DResp.Content.ReadAsStringAsync();
        Assert.True(put1DResp.StatusCode == HttpStatusCode.OK,
            $"Expected 200 OK for 1D PUT, got {(int)put1DResp.StatusCode}: {put1DBody}");

        // 2) Update 2D order: change Cabinet Side quantity 4 -> 5, keep Shelf Panel at 4 and dimensions/AllowRotation
        var req2D = new UpdateOrderRequest(
            order2D.CustomerName,
            order2D.DueDateUtc,
            order2D.Notes,
            order2D.Items.Select(i => new CreateOrderItemRequest(
                i.Label,
                i.WidthMm,
                i.HeightMm,
                i.RequiredLengthM,
                i.Label == "Cabinet Side" ? 5 : i.Quantity,
                i.AllowRotation,
                i.Priority)).ToList());

        var put2DResp = await client.PutAsJsonAsync($"/api/orders/{order2D.Id}", req2D);
        var put2DBody = await put2DResp.Content.ReadAsStringAsync();
        Assert.True(put2DResp.StatusCode == HttpStatusCode.OK,
            $"Expected 200 OK for 2D PUT, got {(int)put2DResp.StatusCode}: {put2DBody}");

        // 3) Separate GET requests verify same IDs, updated quantities, preserved fields, untouched items
        var fetched1D = await client.GetFromJsonAsync<OrderDto>($"/api/orders/{order1D.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(fetched1D);
        Assert.Equal(order1D.Id, fetched1D!.Id);
        Assert.Equal(2, fetched1D.Items.Count);
        var film450 = Assert.Single(fetched1D.Items, i => i.Label == "450mm Film");
        var film360 = Assert.Single(fetched1D.Items, i => i.Label == "360mm Film");
        Assert.Equal(5, film450.Quantity);
        Assert.Equal(2000m, film450.RequiredLengthM);
        Assert.Equal(450m, film450.WidthMm);
        Assert.Null(film450.HeightMm);
        Assert.Equal(6, film360.Quantity);
        Assert.Equal(2000m, film360.RequiredLengthM);

        var fetched2D = await client.GetFromJsonAsync<OrderDto>($"/api/orders/{order2D.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(fetched2D);
        Assert.Equal(order2D.Id, fetched2D!.Id);
        Assert.Equal(2, fetched2D.Items.Count);
        var cabinetSide = Assert.Single(fetched2D.Items, i => i.Label == "Cabinet Side");
        var shelfPanel = Assert.Single(fetched2D.Items, i => i.Label == "Shelf Panel");
        Assert.Equal(5, cabinetSide.Quantity);
        Assert.Equal(720m, cabinetSide.WidthMm);
        Assert.Equal(560m, cabinetSide.HeightMm);
        Assert.Null(cabinetSide.RequiredLengthM);
        Assert.False(cabinetSide.AllowRotation);
        Assert.Equal(4, shelfPanel.Quantity);
        Assert.Equal(800m, shelfPanel.WidthMm);
        Assert.Equal(400m, shelfPanel.HeightMm);
        Assert.True(shelfPanel.AllowRotation);

        // 4) Order count and total OrderItem count must NOT increase
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
            Assert.Equal(totalOrdersBefore, await db.Orders.CountAsync());
            Assert.Equal(totalItemsBefore, await db.OrderItems.CountAsync());
        }
    }

    [Fact]
    public async Task Planner_UpdateWithInvalidItem_ReturnsValidationError_AndPreservesPreviousOrderState()
    {
        var client = _factory.CreateClient();
        await _factory.LoginAsync(client, "planner", CutOptimaWebApplicationFactory.PlannerPassword);

        var orders = await client.GetFromJsonAsync<List<OrderDto>>("/api/orders", CutOptimaWebApplicationFactory.JsonOpts);
        var order2D = Assert.Single(orders!, o => o.OrderNumber == "ORD-2D-001");
        var originalCustomer = order2D.CustomerName;
        var originalNotes = order2D.Notes;
        var originalItemsSnapshot = order2D.Items
            .OrderBy(i => i.Priority).ThenBy(i => i.Label)
            .Select(i => (i.Label, i.WidthMm, i.HeightMm, i.Quantity, i.AllowRotation))
            .ToList();

        // Attempt 1: FluentValidation error (Quantity = 0) with modified header
        var invalidQtyReq = new UpdateOrderRequest(
            "Should Not Persist Customer",
            order2D.DueDateUtc.AddDays(10),
            "Should Not Persist Notes",
            [new CreateOrderItemRequest("Bad Qty Item", 720m, 560m, null, 0, false, 1)]);

        var resp1 = await client.PutAsJsonAsync($"/api/orders/{order2D.Id}", invalidQtyReq);
        Assert.Equal(HttpStatusCode.BadRequest, resp1.StatusCode);

        // Attempt 2: Domain/mode validation error (2D order with HeightMm = null) with modified header
        var invalidModeReq = new UpdateOrderRequest(
            "Should Not Persist Customer 2",
            order2D.DueDateUtc.AddDays(10),
            "Should Not Persist Notes 2",
            [new CreateOrderItemRequest("Missing Height 2D", 720m, null, null, 3, false, 1)]);

        var resp2 = await client.PutAsJsonAsync($"/api/orders/{order2D.Id}", invalidModeReq);
        Assert.Equal(HttpStatusCode.BadRequest, resp2.StatusCode);

        // Verify subsequent GET still returns exact previous header and items
        var afterInvalid = await client.GetFromJsonAsync<OrderDto>($"/api/orders/{order2D.Id}", CutOptimaWebApplicationFactory.JsonOpts);
        Assert.NotNull(afterInvalid);
        Assert.Equal(originalCustomer, afterInvalid!.CustomerName);
        Assert.Equal(originalNotes, afterInvalid.Notes);
        var afterItemsSnapshot = afterInvalid.Items
            .OrderBy(i => i.Priority).ThenBy(i => i.Label)
            .Select(i => (i.Label, i.WidthMm, i.HeightMm, i.Quantity, i.AllowRotation))
            .ToList();
        Assert.Equal(originalItemsSnapshot, afterItemsSnapshot);
    }
}
