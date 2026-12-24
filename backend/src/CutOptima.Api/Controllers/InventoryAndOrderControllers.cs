using CutOptima.Application.DTOs;
using CutOptima.Application.Services;
using CutOptima.Domain.Enums;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CutOptima.Api.Controllers;

[ApiController]
[Route("api/stocks")]
[Authorize]
public sealed class StocksController(
    StockService service,
    IValidator<CreateStockItemRequest> createValidator,
    IValidator<UpdateStockItemRequest> updateValidator) : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<List<StockItemDto>>> GetAll(
        [FromQuery] bool? isRemnant,
        [FromQuery] CuttingMode? mode,
        CancellationToken ct) =>
        Ok(await service.GetAllAsync(isRemnant, mode, ct));

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<StockItemDto>> GetById(Guid id, CancellationToken ct) =>
        Ok(await service.GetByIdAsync(id, ct));

    [HttpGet("{id:guid}/movements")]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<List<StockMovementDto>>> GetMovements(Guid id, CancellationToken ct) =>
        Ok(await service.GetMovementsAsync(id, ct));

    [HttpPost]
    [Authorize(Roles = "Admin,Planner")]
    public async Task<ActionResult<StockItemDto>> Create([FromBody] CreateStockItemRequest req, CancellationToken ct)
    {
        await createValidator.ValidateAndThrowAsync(req, ct);
        var created = await service.CreateAsync(req, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin,Planner")]
    public async Task<ActionResult<StockItemDto>> Update(Guid id, [FromBody] UpdateStockItemRequest req, CancellationToken ct)
    {
        await updateValidator.ValidateAndThrowAsync(req, ct);
        return Ok(await service.UpdateAsync(id, req, ct));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin,Planner")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await service.DeleteAsync(id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/orders")]
[Authorize]
public sealed class OrdersController(
    OrderService service,
    IValidator<CreateOrderRequest> createValidator,
    IValidator<UpdateOrderRequest> updateValidator) : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<List<OrderDto>>> GetAll([FromQuery] CuttingMode? mode, CancellationToken ct) =>
        Ok(await service.GetAllAsync(mode, ct));

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<OrderDto>> GetById(Guid id, CancellationToken ct) =>
        Ok(await service.GetByIdAsync(id, ct));

    [HttpPost]
    [Authorize(Roles = "Admin,Planner")]
    public async Task<ActionResult<OrderDto>> Create([FromBody] CreateOrderRequest req, CancellationToken ct)
    {
        await createValidator.ValidateAndThrowAsync(req, ct);
        var created = await service.CreateAsync(req, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin,Planner")]
    public async Task<ActionResult<OrderDto>> Update(Guid id, [FromBody] UpdateOrderRequest req, CancellationToken ct)
    {
        await updateValidator.ValidateAndThrowAsync(req, ct);
        return Ok(await service.UpdateAsync(id, req, ct));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin,Planner")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await service.DeleteAsync(id, ct);
        return NoContent();
    }
}
