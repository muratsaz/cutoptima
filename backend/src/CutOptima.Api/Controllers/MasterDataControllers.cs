using CutOptima.Application.DTOs;
using CutOptima.Application.Services;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CutOptima.Api.Controllers;

[ApiController]
[Route("api/materials")]
[Authorize]
public sealed class MaterialsController(
    MaterialService service,
    IValidator<CreateMaterialTypeRequest> createValidator,
    IValidator<UpdateMaterialTypeRequest> updateValidator) : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<List<MaterialTypeDto>>> GetAll(CancellationToken ct) =>
        Ok(await service.GetAllAsync(ct));

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<MaterialTypeDto>> GetById(Guid id, CancellationToken ct) =>
        Ok(await service.GetByIdAsync(id, ct));

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<MaterialTypeDto>> Create([FromBody] CreateMaterialTypeRequest req, CancellationToken ct)
    {
        await createValidator.ValidateAndThrowAsync(req, ct);
        var created = await service.CreateAsync(req, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<MaterialTypeDto>> Update(Guid id, [FromBody] UpdateMaterialTypeRequest req, CancellationToken ct)
    {
        await updateValidator.ValidateAndThrowAsync(req, ct);
        return Ok(await service.UpdateAsync(id, req, ct));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await service.DeleteAsync(id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/machine-profiles")]
[Authorize]
public sealed class MachineProfilesController(
    MachineProfileService service,
    IValidator<CreateMachineProfileRequest> createValidator,
    IValidator<UpdateMachineProfileRequest> updateValidator) : ControllerBase
{
    [HttpGet]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<List<MachineProfileDto>>> GetAll(CancellationToken ct) =>
        Ok(await service.GetAllAsync(ct));

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<MachineProfileDto>> GetById(Guid id, CancellationToken ct) =>
        Ok(await service.GetByIdAsync(id, ct));

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<MachineProfileDto>> Create([FromBody] CreateMachineProfileRequest req, CancellationToken ct)
    {
        await createValidator.ValidateAndThrowAsync(req, ct);
        var created = await service.CreateAsync(req, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<MachineProfileDto>> Update(Guid id, [FromBody] UpdateMachineProfileRequest req, CancellationToken ct)
    {
        await updateValidator.ValidateAndThrowAsync(req, ct);
        return Ok(await service.UpdateAsync(id, req, ct));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        await service.DeleteAsync(id, ct);
        return NoContent();
    }
}
