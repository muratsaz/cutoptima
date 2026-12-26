using System.Security.Claims;
using CutOptima.Application.Common.Exceptions;
using CutOptima.Application.Common.Interfaces;
using CutOptima.Application.DTOs;
using CutOptima.Application.Services;
using CutOptima.Domain.Enums;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CutOptima.Api.Controllers;

[ApiController]
[Route("api/cutting-jobs")]
[Authorize]
public sealed class CuttingJobsController(
    CuttingJobService service,
    IValidator<RunOptimizationRequest> runValidator,
    ISolverBudgetPolicy budgetPolicy) : ControllerBase
{
    [HttpGet("limits")]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public ActionResult<object> GetLimits() =>
        Ok(new
        {
            minSolveSeconds = budgetPolicy.MinSolveSeconds,
            maxSolveSeconds = budgetPolicy.MaxAllowedSolveSeconds,
            httpTimeoutBufferSeconds = budgetPolicy.HttpTimeoutBufferSeconds
        });

    [HttpGet]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<List<CuttingJobDto>>> GetAll(
        [FromQuery] ProductionStatus? productionStatus,
        CancellationToken ct) =>
        Ok(await service.GetAllAsync(productionStatus, ct));

    [HttpGet("{id:guid}")]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<CuttingJobDto>> GetById(Guid id, CancellationToken ct) =>
        Ok(await service.GetByIdAsync(id, ct));

    [HttpPost("optimize")]
    [Authorize(Roles = "Admin,Planner")]
    public async Task<ActionResult<CuttingJobDto>> Optimize([FromBody] RunOptimizationRequest req, CancellationToken ct)
    {
        await runValidator.ValidateAndThrowAsync(req, ct);
        var userId = GetUserIdOrThrow();
        var result = await service.RunOptimizationAsync(userId, req, ct);
        return CreatedAtAction(nameof(GetById), new { id = result.Id }, result);
    }

    [HttpPost("{id:guid}/approve")]
    [Authorize(Roles = "Admin,Planner")]
    public async Task<ActionResult<CuttingJobDto>> Approve(Guid id, CancellationToken ct)
    {
        var userId = GetUserIdOrThrow();
        return Ok(await service.ApproveAsync(id, userId, ct));
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Roles = "Admin,Planner")]
    public async Task<ActionResult<CuttingJobDto>> CancelApproval(Guid id, CancellationToken ct)
    {
        var userId = GetUserIdOrThrow();
        return Ok(await service.CancelApprovalAsync(id, userId, ct));
    }

    [HttpGet("{id:guid}/movements")]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<ActionResult<List<StockMovementDto>>> GetMovements(Guid id, CancellationToken ct) =>
        Ok(await service.GetMovementsByJobIdAsync(id, ct));

    [HttpPost("{id:guid}/complete")]
    [Authorize(Roles = "Admin,Operator")]
    public async Task<ActionResult<CuttingJobDto>> Complete(Guid id, CancellationToken ct)
    {
        var userId = GetUserIdOrThrow();
        return Ok(await service.CompleteAsync(id, userId, ct));
    }

    [HttpGet("{id:guid}/pdf")]
    [Authorize(Roles = "Admin,Planner,Operator")]
    public async Task<IActionResult> DownloadPdf(Guid id, CancellationToken ct)
    {
        var (fileName, pdfBytes) = await service.GenerateCutSheetPdfAsync(id, ct);
        return File(pdfBytes, "application/pdf", fileName);
    }

    private Guid GetUserIdOrThrow()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(raw, out var userId))
            throw new UnauthorizedException("Invalid user claim.");
        return userId;
    }
}
