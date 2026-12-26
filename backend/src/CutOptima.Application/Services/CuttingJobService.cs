using System.Data;
using System.Text.Json;
using CutOptima.Application.Common.Exceptions;
using CutOptima.Application.Common.Interfaces;
using CutOptima.Application.DTOs;
using CutOptima.Application.SolverContracts;
using CutOptima.Domain.Entities;
using CutOptima.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CutOptima.Application.Services;

public sealed class CuttingJobService(
    IApplicationDbContext db,
    ISolverClient solverClient,
    ICutSheetPdfGenerator pdfGenerator)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<List<CuttingJobDto>> GetAllAsync(
        ProductionStatus? productionStatus = null,
        CancellationToken ct = default)
    {
        var query = db.CuttingJobs.AsNoTracking()
            .Include(j => j.MachineProfile)
            .Include(j => j.Patterns)
            .Include(j => j.Reservations).ThenInclude(r => r.StockItem)
            .Include(j => j.StockMovements).ThenInclude(m => m.StockItem)
            .AsQueryable();

        if (productionStatus.HasValue)
            query = query.Where(j => j.ProductionStatus == productionStatus.Value);

        var jobs = await query
            .OrderByDescending(j => j.CreatedAtUtc)
            .ToListAsync(ct);

        return jobs.Select(MapJob).ToList();
    }

    public async Task<CuttingJobDto> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var job = await db.CuttingJobs.AsNoTracking()
            .Include(j => j.MachineProfile)
            .Include(j => j.Patterns)
            .Include(j => j.Reservations).ThenInclude(r => r.StockItem)
            .Include(j => j.StockMovements).ThenInclude(m => m.StockItem)
            .FirstOrDefaultAsync(j => j.Id == id, ct)
            ?? throw new NotFoundException($"CuttingJob '{id}' not found.");

        return MapJob(job);
    }

    public async Task<CuttingJobDto> ApproveAsync(Guid jobId, Guid userId, CancellationToken ct = default)
    {
        var job = await db.CuttingJobs.AsNoTracking()
            .Include(j => j.Patterns)
            .FirstOrDefaultAsync(j => j.Id == jobId, ct)
            ?? throw new NotFoundException($"CuttingJob '{jobId}' not found.");

        if (job.ProductionStatus != ProductionStatus.Draft)
            throw new ConflictException($"CuttingJob '{job.JobNumber}' is already {job.ProductionStatus} and cannot be approved again.");

        var isApprovableOutcome = job.SolverStatus is SolverOutcomeStatus.Optimal
            or SolverOutcomeStatus.Feasible
            or SolverOutcomeStatus.Partial;

        if (job.JobStatus != CuttingJobStatus.Completed || !job.SanityCheckPassed || !isApprovableOutcome || job.Patterns.Count == 0)
            throw new BadRequestException(
                $"CuttingJob '{job.JobNumber}' cannot be approved (JobStatus={job.JobStatus}, SolverStatus={job.SolverStatus}, SanityCheckPassed={job.SanityCheckPassed}, Patterns={job.Patterns.Count}).");

        if (job.Patterns.Any(p => !p.StockItemId.HasValue))
            throw new BadRequestException("One or more cutting patterns are missing a StockItem reference.");

        // Compute required stock quantity per StockItemId from persisted patterns
        var requiredByStock = job.Patterns
            .GroupBy(p => p.StockItemId!.Value)
            .Select(g => new
            {
                StockItemId = g.Key,
                RequiredQty = job.Mode == CuttingMode.Roll1D
                    ? g.Sum(p => Math.Max(1, p.RepeatCount))
                    : g.Count(),
                SamplePattern = g.First()
            })
            .OrderBy(x => x.StockItemId) // Deterministic lock ordering to avoid deadlocks
            .ToList();

        var nowUtc = DateTime.UtcNow;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // 1. Atomic state transition: Draft -> Approved (prevents double approval of same job)
            var transitioned = await db.TryTransitionProductionStatusAsync(
                jobId, ProductionStatus.Draft, ProductionStatus.Approved, userId, nowUtc, ct);
            if (transitioned == 0)
                throw new ConflictException($"CuttingJob '{job.JobNumber}' was already approved or executed.");

            // 2. Lock each required stock row (UPDLOCK/ROWLOCK), verify compatibility & atomically reserve
            foreach (var item in requiredByStock)
            {
                var stock = await db.GetStockItemForUpdateAsync(item.StockItemId, ct)
                    ?? throw new ConflictException($"StockItem '{item.SamplePattern.StockCode}' no longer exists.");

                if (stock.Mode != job.Mode || stock.Status != StockStatus.Available)
                    throw new ConflictException($"Stock '{stock.Code}' is no longer Available for mode {job.Mode}.");

                if (!StockMatchesPattern(job.Mode, stock, item.SamplePattern))
                    throw new ConflictException($"Stock '{stock.Code}' dimensions no longer match the saved cutting plan.");

                var decremented = await db.TryDecrementAvailableStockAsync(item.StockItemId, item.RequiredQty, nowUtc, ct);
                if (decremented == 0)
                    throw new ConflictException(
                        $"Insufficient available stock for '{stock.Code}' (required: {item.RequiredQty}).");

                db.StockReservations.Add(new StockReservation
                {
                    CuttingJobId = jobId,
                    StockItemId = item.StockItemId,
                    Quantity = item.RequiredQty,
                    Status = StockReservationStatus.Reserved,
                    ReservedAtUtc = nowUtc
                });

                db.StockMovements.Add(new StockMovement
                {
                    CuttingJobId = jobId,
                    StockItemId = item.StockItemId,
                    MovementType = StockMovementType.Reserved,
                    Quantity = item.RequiredQty,
                    PerformedByUserId = userId,
                    Notes = $"Plan {job.JobNumber} approved; reserved {item.RequiredQty} unit(s) of {stock.Code}.",
                    OccurredAtUtc = nowUtc
                });
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }

        return await GetByIdAsync(jobId, ct);
    }

    public async Task<CuttingJobDto> CompleteAsync(Guid jobId, Guid userId, CancellationToken ct = default)
    {
        var job = await db.CuttingJobs.AsNoTracking()
            .Include(j => j.Patterns)
            .FirstOrDefaultAsync(j => j.Id == jobId, ct)
            ?? throw new NotFoundException($"CuttingJob '{jobId}' not found.");

        if (job.ProductionStatus == ProductionStatus.Draft)
            throw new BadRequestException($"CuttingJob '{job.JobNumber}' must be approved before operator completion.");

        if (job.ProductionStatus == ProductionStatus.Executed)
            throw new ConflictException($"CuttingJob '{job.JobNumber}' is already completed.");

        var nowUtc = DateTime.UtcNow;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // 1. Atomic state transition: Approved -> Executed (prevents duplicate consumption/remnants)
            var transitioned = await db.TryTransitionProductionStatusAsync(
                jobId, ProductionStatus.Approved, ProductionStatus.Executed, userId, nowUtc, ct);
            if (transitioned == 0)
                throw new ConflictException($"CuttingJob '{job.JobNumber}' is already completed or no longer approved.");

            // 2. Re-verify source stocks with row locks BEFORE consuming or generating remnants
            var sourceStockIds = job.Patterns
                .Where(p => p.StockItemId.HasValue)
                .Select(p => p.StockItemId!.Value)
                .Distinct()
                .OrderBy(id => id)
                .ToList();

            var sourceStocks = new Dictionary<Guid, StockItem>();
            foreach (var stockId in sourceStockIds)
            {
                var lockedStock = await db.GetStockItemForUpdateAsync(stockId, ct)
                    ?? throw new ConflictException($"Source StockItem '{stockId}' no longer exists; completion aborted.");
                sourceStocks[stockId] = lockedStock;
            }

            foreach (var p in job.Patterns)
            {
                if (!p.StockItemId.HasValue || !sourceStocks.TryGetValue(p.StockItemId.Value, out var src))
                    throw new ConflictException($"Pattern #{p.PatternIndex} references missing StockItem '{p.StockCode}'; completion aborted.");

                if (src.Mode != job.Mode || !StockMatchesPattern(job.Mode, src, p))
                    throw new ConflictException(
                        $"Source stock '{src.Code}' physical dimensions no longer match saved pattern #{p.PatternIndex}; completion aborted with no consumption or remnant creation.");
            }

            // 3. Convert reservations from Reserved -> Consumed
            var reservations = await db.StockReservations
                .Include(r => r.StockItem)
                .Where(r => r.CuttingJobId == jobId)
                .ToListAsync(ct);

            if (reservations.Count == 0 || reservations.Any(r => r.Status != StockReservationStatus.Reserved))
                throw new ConflictException($"CuttingJob '{job.JobNumber}' has missing or already consumed stock reservations.");

            foreach (var r in reservations)
            {
                r.Status = StockReservationStatus.Consumed;
                r.ConsumedAtUtc = nowUtc;
                r.UpdatedAtUtc = nowUtc;

                db.StockMovements.Add(new StockMovement
                {
                    CuttingJobId = jobId,
                    StockItemId = r.StockItemId,
                    MovementType = StockMovementType.Consumed,
                    Quantity = r.Quantity,
                    PerformedByUserId = userId,
                    Notes = $"Operator completed {job.JobNumber}; consumed {r.Quantity} reserved unit(s) of {r.StockItem?.Code ?? r.StockItemId.ToString()}.",
                    OccurredAtUtc = nowUtc
                });
            }

            // 4. Recover physical reusable remnants into inventory as Available StockItems
            var remnantGroups = ExtractRemnantGroups(job, sourceStocks);
            var jobTag = job.JobNumber.Length >= 6 ? job.JobNumber[^6..] : job.JobNumber;
            var seq = 1;

            foreach (var rem in remnantGroups)
            {
                var remnantCode = $"REM-{jobTag}-{seq:D2}";
                seq++;

                var remnantEntity = new StockItem
                {
                    Code = remnantCode,
                    MaterialTypeId = rem.MaterialTypeId,
                    Mode = job.Mode,
                    WidthMm = rem.WidthMm,
                    HeightMm = rem.HeightMm,
                    RollLengthM = rem.RollLengthM,
                    Quantity = rem.Quantity,
                    UnitCost = rem.UnitCost,
                    IsRemnant = true,
                    Status = StockStatus.Available,
                    SourceCuttingJobId = job.Id,
                    SourceStockItemId = rem.SourceStockItemId
                };

                db.StockItems.Add(remnantEntity);
                db.StockMovements.Add(new StockMovement
                {
                    CuttingJobId = jobId,
                    StockItemId = remnantEntity.Id,
                    SourceStockItemId = rem.SourceStockItemId,
                    MovementType = StockMovementType.RemnantCreated,
                    Quantity = rem.Quantity,
                    PerformedByUserId = userId,
                    Notes = job.Mode == CuttingMode.Roll1D
                        ? $"Recovered {rem.Quantity}x 1D remnant ({rem.WidthMm:0.##}mm x {rem.RollLengthM:0.##}m) from {rem.SourceStockCode}."
                        : $"Recovered {rem.Quantity}x 2D remnant ({rem.WidthMm:0.##}x{rem.HeightMm:0.##}mm) from {rem.SourceStockCode}.",
                    OccurredAtUtc = nowUtc
                });
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }

        return await GetByIdAsync(jobId, ct);
    }

    public async Task<(string FileName, byte[] Content)> GenerateCutSheetPdfAsync(Guid jobId, CancellationToken ct = default)
    {
        var job = await db.CuttingJobs.AsNoTracking()
            .Include(j => j.MachineProfile)
            .Include(j => j.Patterns)
            .Include(j => j.Reservations).ThenInclude(r => r.StockItem)
            .Include(j => j.ApprovedByUser)
            .Include(j => j.ExecutedByUser)
            .FirstOrDefaultAsync(j => j.Id == jobId, ct)
            ?? throw new NotFoundException($"CuttingJob '{jobId}' not found.");

        if (job.ProductionStatus == ProductionStatus.Draft)
            throw new BadRequestException(
                $"Production cut sheet PDF is only available for approved or executed jobs (current status: {job.ProductionStatus}).");

        var bytes = pdfGenerator.GenerateCutSheetPdf(job);
        return ($"{job.JobNumber}-CutSheet.pdf", bytes);
    }

    public async Task<List<StockMovementDto>> GetMovementsByJobIdAsync(Guid jobId, CancellationToken ct = default)
    {
        if (!await db.CuttingJobs.AsNoTracking().AnyAsync(j => j.Id == jobId, ct))
            throw new NotFoundException($"CuttingJob '{jobId}' not found.");

        var list = await db.StockMovements.AsNoTracking()
            .Include(m => m.StockItem)
            .Where(m => m.CuttingJobId == jobId)
            .OrderBy(m => m.OccurredAtUtc)
            .ToListAsync(ct);

        return list.Select(m => new StockMovementDto(
            m.Id,
            m.StockItemId,
            m.StockItem?.Code ?? string.Empty,
            m.MovementType,
            m.Quantity,
            m.SourceStockItemId,
            m.PerformedByUserId,
            m.Notes,
            m.OccurredAtUtc)).ToList();
    }

    public async Task<CuttingJobDto> CancelApprovalAsync(Guid jobId, Guid userId, CancellationToken ct = default)
    {
        var job = await db.CuttingJobs.AsNoTracking()
            .FirstOrDefaultAsync(j => j.Id == jobId, ct)
            ?? throw new NotFoundException($"CuttingJob '{jobId}' not found.");

        if (job.ProductionStatus == ProductionStatus.Draft)
            throw new BadRequestException($"CuttingJob '{job.JobNumber}' is not approved and has no active reservation to cancel.");

        if (job.ProductionStatus == ProductionStatus.Executed)
            throw new ConflictException($"CuttingJob '{job.JobNumber}' is already executed and cannot be cancelled.");

        var nowUtc = DateTime.UtcNow;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // 1. Atomic state transition: Approved -> Draft
            var transitioned = await db.TryTransitionProductionStatusAsync(
                jobId, ProductionStatus.Approved, ProductionStatus.Draft, userId, nowUtc, ct);
            if (transitioned == 0)
                throw new ConflictException($"CuttingJob '{job.JobNumber}' is no longer in Approved state.");

            // 2. Restore reserved stock quantities atomically in deterministic order
            var reservations = await db.StockReservations
                .Include(r => r.StockItem)
                .Where(r => r.CuttingJobId == jobId && r.Status == StockReservationStatus.Reserved)
                .OrderBy(r => r.StockItemId)
                .ToListAsync(ct);

            foreach (var r in reservations)
            {
                await db.TryIncrementAvailableStockAsync(r.StockItemId, r.Quantity, nowUtc, ct);
                db.StockMovements.Add(new StockMovement
                {
                    CuttingJobId = jobId,
                    StockItemId = r.StockItemId,
                    MovementType = StockMovementType.Released,
                    Quantity = r.Quantity,
                    PerformedByUserId = userId,
                    Notes = $"Approval cancelled for {job.JobNumber}; released {r.Quantity} unit(s) back to {r.StockItem?.Code ?? r.StockItemId.ToString()}.",
                    OccurredAtUtc = nowUtc
                });
            }

            db.StockReservations.RemoveRange(reservations);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }

        return await GetByIdAsync(jobId, ct);
    }

    private static bool StockMatchesPattern(CuttingMode mode, StockItem stock, CuttingPattern pattern)
    {
        var widthMatches = Math.Abs(stock.WidthMm - pattern.StockWidthMm) <= 0.001m;
        return mode == CuttingMode.Roll1D
            ? widthMatches && Math.Abs((stock.RollLengthM ?? 0m) - (pattern.StockLengthM ?? 0m)) <= 0.001m
            : widthMatches && Math.Abs((stock.HeightMm ?? 0m) - (pattern.StockHeightMm ?? 0m)) <= 0.001m;
    }

    private sealed record RemnantSpec(
        Guid SourceStockItemId,
        string SourceStockCode,
        Guid MaterialTypeId,
        decimal WidthMm,
        decimal? HeightMm,
        decimal? RollLengthM,
        int Quantity,
        decimal UnitCost);

    private static List<RemnantSpec> ExtractRemnantGroups(CuttingJob job, Dictionary<Guid, StockItem> sourceStocks)
    {
        var rawItems = new List<RemnantSpec>();

        foreach (var p in job.Patterns)
        {
            if (!p.StockItemId.HasValue || !sourceStocks.TryGetValue(p.StockItemId.Value, out var src))
                continue;

            if (string.IsNullOrWhiteSpace(p.RemnantsJson))
                continue;

            using var doc = JsonDocument.Parse(p.RemnantsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (!el.TryGetProperty("width_mm", out var wProp) || !wProp.TryGetDecimal(out var w) || w <= 0m)
                    continue;

                var roundedW = Math.Round(w, 4);

                if (job.Mode == CuttingMode.Roll1D)
                {
                    var lenM = Math.Round(p.StockLengthM ?? src.RollLengthM ?? 0m, 4);
                    if (lenM <= 0m) continue;
                    var qty = Math.Max(1, p.RepeatCount);
                    var ratio = p.StockWidthMm > 0m ? roundedW / p.StockWidthMm : 0m;
                    var unitCost = Math.Round(src.UnitCost * ratio, 4);
                    rawItems.Add(new RemnantSpec(src.Id, src.Code, src.MaterialTypeId, roundedW, null, lenM, qty, unitCost));
                }
                else
                {
                    if (!el.TryGetProperty("height_mm", out var hProp) || !hProp.TryGetDecimal(out var h) || h <= 0m)
                        continue;
                    var roundedH = Math.Round(h, 4);
                    var sheetArea = p.StockWidthMm * (p.StockHeightMm ?? 0m);
                    var ratio = sheetArea > 0m ? (roundedW * roundedH) / sheetArea : 0m;
                    var unitCost = Math.Round(src.UnitCost * ratio, 4);
                    rawItems.Add(new RemnantSpec(src.Id, src.Code, src.MaterialTypeId, roundedW, roundedH, null, 1, unitCost));
                }
            }
        }

        return rawItems
            .GroupBy(r => (r.SourceStockItemId, r.WidthMm, r.HeightMm, r.RollLengthM))
            .Select(g =>
            {
                var first = g.First();
                return first with { Quantity = g.Sum(x => x.Quantity) };
            })
            .ToList();
    }

    public async Task<CuttingJobDto> RunOptimizationAsync(
        Guid userId,
        RunOptimizationRequest req,
        CancellationToken ct = default)
    {
        var machine = await db.MachineProfiles.AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == req.MachineProfileId, ct)
            ?? throw new NotFoundException($"MachineProfile '{req.MachineProfileId}' not found.");

        var distinctStockIds = req.StockItemIds.Distinct().ToList();
        var stocks = await db.StockItems.AsNoTracking()
            .Where(s => distinctStockIds.Contains(s.Id))
            .ToListAsync(ct);

        if (stocks.Count != distinctStockIds.Count)
            throw new NotFoundException("One or more selected StockItems were not found.");

        if (stocks.Any(s => s.Mode != machine.Mode))
            throw new BadRequestException($"All selected stocks must match machine mode '{machine.Mode}'.");

        if (stocks.Any(s => s.Status != StockStatus.Available || s.Quantity <= 0))
            throw new BadRequestException("All selected stocks must be Available with Quantity > 0.");

        var distinctOrderIds = req.OrderIds.Distinct().ToList();
        var orders = await db.Orders.AsNoTracking()
            .Include(o => o.Items)
            .Where(o => distinctOrderIds.Contains(o.Id))
            .ToListAsync(ct);

        if (orders.Count != distinctOrderIds.Count)
            throw new NotFoundException("One or more selected Orders were not found.");

        if (orders.Any(o => o.Mode != machine.Mode))
            throw new BadRequestException($"All selected orders must match machine mode '{machine.Mode}'.");

        var orderItems = orders.SelectMany(o => o.Items).ToList();
        if (orderItems.Count == 0)
            throw new BadRequestException("Selected orders contain no order items.");

        // Enforce single MaterialTypeId across all selected orders and stocks (including remnants)
        var orderMaterialIds = orders.Select(o => o.MaterialTypeId).Distinct().ToList();
        if (orderMaterialIds.Count != 1)
            throw new BadRequestException(
                "MaterialTypeId mismatch: all selected orders in a single cutting job must share the same MaterialTypeId.");

        var requiredMaterialTypeId = orderMaterialIds[0];
        var mismatchedStocks = stocks.Where(s => s.MaterialTypeId != requiredMaterialTypeId).ToList();
        if (mismatchedStocks.Count > 0)
        {
            var codes = string.Join(", ", mismatchedStocks.Select(s => $"{s.Code} (IsRemnant={s.IsRemnant})"));
            throw new BadRequestException(
                $"MaterialTypeId mismatch: selected stock(s) [{codes}] do not match order MaterialTypeId '{requiredMaterialTypeId}'.");
        }

        var optModeStr = req.OptimizationMode switch
        {
            OptimizationMode.MinWaste => "min_waste",
            OptimizationMode.MinSetups => "min_setups",
            OptimizationMode.Balanced => "balanced",
            _ => "min_waste"
        };

        var job = new CuttingJob
        {
            JobNumber = $"JOB-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            MachineProfileId = machine.Id,
            CreatedByUserId = userId,
            Mode = machine.Mode,
            OptimizationMode = req.OptimizationMode,
            MaxSolveSeconds = req.MaxSolveSeconds,
            JobStatus = CuttingJobStatus.Running,
            SolverStatus = SolverOutcomeStatus.Pending
        };

        var stockByCode = stocks.ToDictionary(s => s.Code, StringComparer.OrdinalIgnoreCase);

        if (machine.Mode == CuttingMode.Roll1D)
        {
            // Validate 1D mixed roll length contract before calling solver
            var distinctLengths = stocks.Select(s => Math.Round(s.RollLengthM ?? 0m, 3)).Distinct().ToList();
            if (distinctLengths.Count > 1 && orderItems.Any(i => !i.RequiredLengthM.HasValue))
                throw new BadRequestException(
                    "Mixed stock roll lengths detected; every 1D order item must specify RequiredLengthM.");

            var solverReq = new Solver1DRequest
            {
                Stocks = stocks.Select(s => new SolverStockRoll1D
                {
                    Id = s.Code,
                    WidthMm = s.WidthMm,
                    LengthM = s.RollLengthM ?? 1000m,
                    Quantity = s.Quantity,
                    UnitCost = s.UnitCost,
                    IsRemnant = s.IsRemnant
                }).ToList(),
                Orders = orderItems.Select(i => new SolverOrderItem1D
                {
                    Id = i.Id.ToString(),
                    Label = i.Label,
                    WidthMm = i.WidthMm,
                    Quantity = i.Quantity,
                    RequiredLengthM = i.RequiredLengthM,
                    Priority = i.Priority
                }).ToList(),
                Constraints = new SolverMachineConstraints1D
                {
                    EdgeTrimLeftMm = machine.EdgeTrimLeftMm,
                    EdgeTrimRightMm = machine.EdgeTrimRightMm,
                    KerfMm = machine.KerfMm,
                    MaxKnives = machine.MaxKnives,
                    EdgeTrimsCountTowardMaxKnives = machine.EdgeTrimsCountTowardMaxKnives,
                    MinRemnantWidthMm = machine.MinRemnantWidthMm
                },
                OptimizationMode = optModeStr,
                MaxSolveSeconds = req.MaxSolveSeconds
            };

            job.RequestPayloadJson = JsonSerializer.Serialize(solverReq, JsonOpts);
            db.CuttingJobs.Add(job);
            await db.SaveChangesAsync(ct);

            try
            {
                var call = await solverClient.Solve1DAsync(solverReq, ct);
                if (!call.TransportSucceeded || call.Response is null)
                {
                    var failureStatus = call.TransportFailureStatus ?? SolverOutcomeStatus.TransportError;
                    job.JobStatus = CuttingJobStatus.Failed;
                    job.SolverStatus = failureStatus;
                    job.StatusReason = call.TransportErrorMessage ?? "Solver transport failure.";
                    job.UpdatedAtUtc = DateTime.UtcNow;
                    await db.SaveChangesAsync(CancellationToken.None);
                    throw new SolverTransportException(job.Id, failureStatus, job.StatusReason);
                }

                Apply1DResponse(db, job, call.Response, stockByCode);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await MarkJobCancelledAsync(job);
                throw;
            }
        }
        else
        {
            var solverReq = new Solver2DRequest
            {
                Stocks = stocks.Select(s => new SolverStockSheet2D
                {
                    Id = s.Code,
                    WidthMm = s.WidthMm,
                    HeightMm = s.HeightMm ?? throw new BadRequestException($"2D Stock '{s.Code}' missing HeightMm."),
                    Quantity = s.Quantity,
                    UnitCost = s.UnitCost,
                    IsRemnant = s.IsRemnant
                }).ToList(),
                Orders = orderItems.Select(i => new SolverOrderItem2D
                {
                    Id = i.Id.ToString(),
                    Label = i.Label,
                    WidthMm = i.WidthMm,
                    HeightMm = i.HeightMm ?? throw new BadRequestException($"2D OrderItem '{i.Label}' missing HeightMm."),
                    Quantity = i.Quantity,
                    AllowRotation = i.AllowRotation,
                    Priority = i.Priority
                }).ToList(),
                Constraints = new SolverMachineConstraints2D
                {
                    KerfMm = machine.KerfMm,
                    EdgeTrimMm = machine.EdgeTrim2DMm,
                    MinRemnantWidthMm = machine.MinRemnantWidthMm,
                    MinRemnantHeightMm = machine.MinRemnantHeightMm
                },
                OptimizationMode = optModeStr,
                MaxSolveSeconds = req.MaxSolveSeconds
            };

            job.RequestPayloadJson = JsonSerializer.Serialize(solverReq, JsonOpts);
            db.CuttingJobs.Add(job);
            await db.SaveChangesAsync(ct);

            try
            {
                var call = await solverClient.Solve2DAsync(solverReq, ct);
                if (!call.TransportSucceeded || call.Response is null)
                {
                    var failureStatus = call.TransportFailureStatus ?? SolverOutcomeStatus.TransportError;
                    job.JobStatus = CuttingJobStatus.Failed;
                    job.SolverStatus = failureStatus;
                    job.StatusReason = call.TransportErrorMessage ?? "Solver transport failure.";
                    job.UpdatedAtUtc = DateTime.UtcNow;
                    await db.SaveChangesAsync(CancellationToken.None);
                    throw new SolverTransportException(job.Id, failureStatus, job.StatusReason);
                }

                Apply2DResponse(db, job, call.Response, stockByCode);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await MarkJobCancelledAsync(job);
                throw;
            }
        }

        // IMPORTANT (Phase 2): Inventory quantities and statuses are NEVER mutated here.
        job.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(CancellationToken.None);

        job.MachineProfile = machine;
        return MapJob(job);
    }

    private async Task MarkJobCancelledAsync(CuttingJob job)
    {
        using var persistCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        job.JobStatus = CuttingJobStatus.Failed;
        job.SolverStatus = SolverOutcomeStatus.Cancelled;
        job.StatusReason = "Optimization request was cancelled by the client before completion.";
        job.UpdatedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(persistCts.Token);
    }

    private static void Apply1DResponse(
        IApplicationDbContext db,
        CuttingJob job,
        Solver1DResponse res,
        Dictionary<string, StockItem> stockByCode)
    {
        var outcome = ParseSolverStatus(res.Status);
        job.SolverStatus = outcome;
        job.JobStatus = outcome == SolverOutcomeStatus.Invalid
            ? CuttingJobStatus.Failed
            : CuttingJobStatus.Completed;
        job.StatusReason = res.StatusReason;
        job.TimeLimitReached = res.TimeLimitReached;
        job.SelectedStrategy = res.SolverName;
        job.ObjectivePriority = res.ObjectivePriority;
        job.SolveTimeMs = res.SolveTimeMs;

        job.TotalStockUsed = res.TotalRollsUsed;
        job.UniqueSetups = res.UniqueSetups;
        job.KnifeChanges = res.KnifeChanges;
        job.TotalScrapWaste = res.TotalScrapWasteMm;
        job.TotalReusableRemnant = res.TotalReusableRemnantMm;
        job.TotalWastePercent = res.TotalWastePercent;
        job.TotalEfficiencyPercent = res.TotalEfficiencyPercent;
        job.TotalCost = res.TotalCost;

        ApplyBaseline(job, res.BaselineComparison);

        job.SanityCheckPassed = res.SanityCheck.Passed;
        job.SanityCheckErrorsJson = JsonSerializer.Serialize(res.SanityCheck.Errors, JsonOpts);
        job.UnfulfilledOrdersJson = JsonSerializer.Serialize(res.UnfulfilledOrders, JsonOpts);
        job.RemnantsGeneratedJson = JsonSerializer.Serialize(res.RemnantsGenerated, JsonOpts);

        foreach (var p in res.Patterns)
        {
            stockByCode.TryGetValue(p.StockId, out var stock);
            var layoutObj = new
            {
                strips = p.Strips,
                knife_positions_mm = p.KnifePositionsMm,
                edge_trim_left_mm = p.EdgeTrimLeftMm,
                edge_trim_right_mm = p.EdgeTrimRightMm,
                used_width_mm = p.UsedWidthMm,
                kerf_loss_mm = p.KerfLossMm,
                reusable_remnant_width_mm = p.ReusableRemnantWidthMm,
                scrap_waste_mm = p.ScrapWasteMm
            };
            var remnantsList = p.Remnant is not null ? new[] { p.Remnant } : Array.Empty<SolverRemnant1D>();

            var pattern = new CuttingPattern
            {
                CuttingJobId = job.Id,
                StockItemId = stock?.Id,
                StockCode = p.StockId,
                PatternIndex = p.PatternIndex,
                PatternSignature = p.PatternSignature,
                PhysicalSetupKey = p.PhysicalSetupKey,
                RepeatCount = p.RepeatCount,
                StockWidthMm = p.StockWidthMm,
                StockLengthM = p.StockLengthM,
                IsRemnantStock = p.IsRemnantStock,
                KnivesUsed = p.KnivesUsed,
                WastePercent = p.WastePercent,
                EfficiencyPercent = p.EfficiencyPercent,
                LayoutJson = JsonSerializer.Serialize(layoutObj, JsonOpts),
                CutStepsJson = "[]",
                RemnantsJson = JsonSerializer.Serialize(remnantsList, JsonOpts)
            };
            db.CuttingPatterns.Add(pattern);
        }
    }

    private static void Apply2DResponse(
        IApplicationDbContext db,
        CuttingJob job,
        Solver2DResponse res,
        Dictionary<string, StockItem> stockByCode)
    {
        var outcome = ParseSolverStatus(res.Status);
        job.SolverStatus = outcome;
        job.JobStatus = outcome == SolverOutcomeStatus.Invalid
            ? CuttingJobStatus.Failed
            : CuttingJobStatus.Completed;
        job.StatusReason = res.StatusReason;
        job.TimeLimitReached = res.TimeLimitReached;
        job.SelectedStrategy = res.SelectedStrategy;
        job.ObjectivePriority = res.ObjectivePriority;
        job.SolveTimeMs = res.SolveTimeMs;

        job.TotalStockUsed = res.TotalSheetsUsed;
        job.TotalScrapWaste = res.TotalScrapWasteAreaMm2;
        job.TotalReusableRemnant = res.TotalReusableRemnantAreaMm2;
        job.TotalWastePercent = res.TotalWastePercent;
        job.TotalEfficiencyPercent = res.TotalEfficiencyPercent;
        job.TotalCost = res.TotalCost;

        ApplyBaseline(job, res.BaselineComparison);

        job.SanityCheckPassed = res.SanityCheck.Passed;
        job.SanityCheckErrorsJson = JsonSerializer.Serialize(res.SanityCheck.Errors, JsonOpts);
        job.UnfulfilledOrdersJson = JsonSerializer.Serialize(res.UnfulfilledOrders, JsonOpts);
        job.RemnantsGeneratedJson = JsonSerializer.Serialize(res.RemnantsGenerated, JsonOpts);

        foreach (var p in res.Patterns)
        {
            stockByCode.TryGetValue(p.StockId, out var stock);
            var layoutObj = new
            {
                pieces = p.Pieces,
                used_area_mm2 = p.UsedAreaMm2,
                reusable_remnant_area_mm2 = p.ReusableRemnantAreaMm2,
                scrap_waste_area_mm2 = p.ScrapWasteAreaMm2
            };

            var pattern = new CuttingPattern
            {
                CuttingJobId = job.Id,
                StockItemId = stock?.Id,
                StockCode = p.StockId,
                PatternIndex = p.PatternIndex,
                PatternSignature = $"{p.StockId}:sheet-{p.PatternIndex}",
                RepeatCount = 1,
                StockWidthMm = p.StockWidthMm,
                StockHeightMm = p.StockHeightMm,
                IsRemnantStock = p.IsRemnantStock,
                WastePercent = p.WastePercent,
                EfficiencyPercent = p.EfficiencyPercent,
                LayoutJson = JsonSerializer.Serialize(layoutObj, JsonOpts),
                CutStepsJson = JsonSerializer.Serialize(p.CutSteps, JsonOpts),
                RemnantsJson = JsonSerializer.Serialize(p.Remnants, JsonOpts)
            };
            db.CuttingPatterns.Add(pattern);
        }
    }

    private static void ApplyBaseline(CuttingJob job, SolverBaselineComparison b)
    {
        job.BaselineComparable = b.Comparable;
        job.BaselineIncomparableReason = b.IncomparableReason;
        job.BaselineStockUsed = b.BaselineStockUsed;
        job.BaselineWastePercent = b.BaselineWastePercent;
        job.BaselineTotalCost = b.BaselineTotalCost;

        // Preserve null savings when plans are not comparable!
        job.WasteReductionPercent = b.Comparable ? b.WasteReductionPercent : null;
        job.CostSavings = b.Comparable ? b.CostSavings : null;
        job.CostSavingsPercent = b.Comparable ? b.CostSavingsPercent : null;
        job.BaselineComparisonJson = JsonSerializer.Serialize(b, JsonOpts);
    }

    private static SolverOutcomeStatus ParseSolverStatus(string status) => status.ToUpperInvariant() switch
    {
        "OPTIMAL" => SolverOutcomeStatus.Optimal,
        "FEASIBLE" => SolverOutcomeStatus.Feasible,
        "PARTIAL" => SolverOutcomeStatus.Partial,
        "INFEASIBLE" => SolverOutcomeStatus.Infeasible,
        "NO_SOLUTION_WITHIN_TIME_LIMIT" => SolverOutcomeStatus.NoSolutionWithinTimeLimit,
        "NO_SOLUTION_FOUND" => SolverOutcomeStatus.NoSolutionFound,
        "INVALID" => SolverOutcomeStatus.Invalid,
        _ => SolverOutcomeStatus.Invalid
    };

    private static JsonElement ParseJson(string json, string fallback = "{}")
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? fallback : json);
        return doc.RootElement.Clone();
    }

    private static CuttingJobDto MapJob(CuttingJob j) => new(
        j.Id,
        j.JobNumber,
        j.MachineProfileId,
        j.MachineProfile?.Name ?? string.Empty,
        j.CreatedByUserId,
        j.Mode,
        j.OptimizationMode,
        j.MaxSolveSeconds,
        j.JobStatus,
        j.SolverStatus,
        j.StatusReason,
        j.TimeLimitReached,
        j.SelectedStrategy,
        j.ObjectivePriority,
        j.SolveTimeMs,
        j.TotalStockUsed,
        j.UniqueSetups,
        j.KnifeChanges,
        j.TotalScrapWaste,
        j.TotalReusableRemnant,
        j.TotalWastePercent,
        j.TotalEfficiencyPercent,
        j.TotalCost,
        j.BaselineComparable,
        j.BaselineIncomparableReason,
        j.BaselineStockUsed,
        j.BaselineWastePercent,
        j.WasteReductionPercent,
        j.BaselineTotalCost,
        j.CostSavings,
        j.CostSavingsPercent,
        j.SanityCheckPassed,
        ParseJson(j.SanityCheckErrorsJson, "[]"),
        ParseJson(j.RequestPayloadJson, "{}"),
        ParseJson(j.BaselineComparisonJson, "{}"),
        ParseJson(j.UnfulfilledOrdersJson, "[]"),
        ParseJson(j.RemnantsGeneratedJson, "[]"),
        j.CreatedAtUtc,
        j.Patterns.OrderBy(p => p.PatternIndex).Select(p => new CuttingPatternDto(
            p.Id,
            p.PatternIndex,
            p.StockItemId,
            p.StockCode,
            p.PatternSignature,
            p.PhysicalSetupKey,
            p.RepeatCount,
            p.StockWidthMm,
            p.StockHeightMm,
            p.StockLengthM,
            p.IsRemnantStock,
            p.KnivesUsed,
            p.WastePercent,
            p.EfficiencyPercent,
            ParseJson(p.LayoutJson, "{}"),
            ParseJson(p.CutStepsJson, "[]"),
            ParseJson(p.RemnantsJson, "[]")
        )).ToList(),
        j.ProductionStatus,
        j.ApprovedByUserId,
        j.ApprovedAtUtc,
        j.ExecutedByUserId,
        j.ExecutedAtUtc,
        j.Reservations.OrderBy(r => r.ReservedAtUtc).Select(r => new StockReservationDto(
            r.Id,
            r.StockItemId,
            r.StockItem?.Code ?? string.Empty,
            r.Quantity,
            r.Status,
            r.ReservedAtUtc,
            r.ConsumedAtUtc)).ToList(),
        j.StockMovements.OrderBy(m => m.OccurredAtUtc).Select(m => new StockMovementDto(
            m.Id,
            m.StockItemId,
            m.StockItem?.Code ?? string.Empty,
            m.MovementType,
            m.Quantity,
            m.SourceStockItemId,
            m.PerformedByUserId,
            m.Notes,
            m.OccurredAtUtc)).ToList());
}
