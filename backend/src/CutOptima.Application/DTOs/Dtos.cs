using System.Text.Json;
using CutOptima.Domain.Enums;

namespace CutOptima.Application.DTOs;

// -------- Auth --------
public sealed record LoginRequest(string Username, string Password);
public sealed record RefreshTokenRequest(string RefreshToken);
public sealed record LogoutRequest(string RefreshToken);
public sealed record AuthResponse(
    string AccessToken,
    DateTime AccessTokenExpiresAtUtc,
    string RefreshToken,
    DateTime RefreshTokenExpiresAtUtc,
    UserProfileDto User);
public sealed record UserProfileDto(Guid Id, string Username, string Email, string FullName, string Role);

// -------- MaterialType --------
public sealed record CreateMaterialTypeRequest(
    string Code,
    string Name,
    decimal UnitPrice,
    decimal ThicknessOrGrammage,
    string Unit,
    string? Description);

public sealed record UpdateMaterialTypeRequest(
    string Name,
    decimal UnitPrice,
    decimal ThicknessOrGrammage,
    string Unit,
    string? Description);

public sealed record MaterialTypeDto(
    Guid Id,
    string Code,
    string Name,
    decimal UnitPrice,
    decimal ThicknessOrGrammage,
    string Unit,
    string? Description,
    DateTime CreatedAtUtc);

// -------- MachineProfile --------
public sealed record CreateMachineProfileRequest(
    string Code,
    string Name,
    CuttingMode Mode,
    decimal KerfMm,
    decimal EdgeTrimLeftMm,
    decimal EdgeTrimRightMm,
    int MaxKnives,
    bool EdgeTrimsCountTowardMaxKnives,
    decimal EdgeTrim2DMm,
    decimal MinRemnantWidthMm,
    decimal MinRemnantHeightMm);

public sealed record UpdateMachineProfileRequest(
    string Name,
    decimal KerfMm,
    decimal EdgeTrimLeftMm,
    decimal EdgeTrimRightMm,
    int MaxKnives,
    bool EdgeTrimsCountTowardMaxKnives,
    decimal EdgeTrim2DMm,
    decimal MinRemnantWidthMm,
    decimal MinRemnantHeightMm);

public sealed record MachineProfileDto(
    Guid Id,
    string Code,
    string Name,
    CuttingMode Mode,
    decimal KerfMm,
    decimal EdgeTrimLeftMm,
    decimal EdgeTrimRightMm,
    int MaxKnives,
    bool EdgeTrimsCountTowardMaxKnives,
    decimal EdgeTrim2DMm,
    decimal MinRemnantWidthMm,
    decimal MinRemnantHeightMm);

// -------- StockItem --------
public sealed record CreateStockItemRequest(
    string Code,
    Guid MaterialTypeId,
    CuttingMode Mode,
    decimal WidthMm,
    decimal? HeightMm,
    decimal? RollLengthM,
    int Quantity,
    decimal UnitCost,
    bool IsRemnant,
    StockStatus Status = StockStatus.Available);

public sealed record UpdateStockItemRequest(
    decimal WidthMm,
    decimal? HeightMm,
    decimal? RollLengthM,
    int Quantity,
    decimal UnitCost,
    bool IsRemnant,
    StockStatus Status);

public sealed record StockItemDto(
    Guid Id,
    string Code,
    Guid MaterialTypeId,
    string MaterialTypeName,
    CuttingMode Mode,
    decimal WidthMm,
    decimal? HeightMm,
    decimal? RollLengthM,
    int Quantity,
    decimal UnitCost,
    bool IsRemnant,
    StockStatus Status,
    Guid? SourceCuttingJobId = null,
    Guid? SourceStockItemId = null);

// -------- Order & OrderItem --------
public sealed record CreateOrderItemRequest(
    string Label,
    decimal WidthMm,
    decimal? HeightMm,
    decimal? RequiredLengthM,
    int Quantity,
    bool AllowRotation = true,
    int Priority = 1);

public sealed record CreateOrderRequest(
    string OrderNumber,
    string CustomerName,
    DateTime DueDateUtc,
    Guid MaterialTypeId,
    CuttingMode Mode,
    string? Notes,
    List<CreateOrderItemRequest> Items);

public sealed record UpdateOrderRequest(
    string CustomerName,
    DateTime DueDateUtc,
    string? Notes,
    List<CreateOrderItemRequest> Items);

public sealed record OrderItemDto(
    Guid Id,
    string Label,
    decimal WidthMm,
    decimal? HeightMm,
    decimal? RequiredLengthM,
    int Quantity,
    bool AllowRotation,
    int Priority);

public sealed record OrderDto(
    Guid Id,
    string OrderNumber,
    string CustomerName,
    DateTime DueDateUtc,
    Guid MaterialTypeId,
    string MaterialTypeName,
    CuttingMode Mode,
    string? Notes,
    List<OrderItemDto> Items);

// -------- CuttingJob & CuttingPattern --------
public sealed record RunOptimizationRequest(
    Guid MachineProfileId,
    List<Guid> StockItemIds,
    List<Guid> OrderIds,
    OptimizationMode OptimizationMode = OptimizationMode.MinWaste,
    decimal MaxSolveSeconds = 10m);

public sealed record CuttingPatternDto(
    Guid Id,
    int PatternIndex,
    Guid? StockItemId,
    string StockCode,
    string PatternSignature,
    string? PhysicalSetupKey,
    int RepeatCount,
    decimal StockWidthMm,
    decimal? StockHeightMm,
    decimal? StockLengthM,
    bool IsRemnantStock,
    int? KnivesUsed,
    decimal WastePercent,
    decimal EfficiencyPercent,
    JsonElement Layout,
    JsonElement CutSteps,
    JsonElement Remnants);

public sealed record StockReservationDto(
    Guid Id,
    Guid StockItemId,
    string StockCode,
    int Quantity,
    StockReservationStatus Status,
    DateTime ReservedAtUtc,
    DateTime? ConsumedAtUtc);

public sealed record StockMovementDto(
    Guid Id,
    Guid StockItemId,
    string StockCode,
    StockMovementType MovementType,
    int Quantity,
    Guid? SourceStockItemId,
    Guid PerformedByUserId,
    string Notes,
    DateTime OccurredAtUtc);

public sealed record CuttingJobDto(
    Guid Id,
    string JobNumber,
    Guid MachineProfileId,
    string MachineProfileName,
    Guid CreatedByUserId,
    CuttingMode Mode,
    OptimizationMode OptimizationMode,
    decimal MaxSolveSeconds,
    CuttingJobStatus JobStatus,
    SolverOutcomeStatus SolverStatus,
    string StatusReason,
    bool TimeLimitReached,
    string SelectedStrategy,
    string ObjectivePriority,
    decimal SolveTimeMs,
    int TotalStockUsed,
    int? UniqueSetups,
    int? KnifeChanges,
    decimal TotalScrapWaste,
    decimal TotalReusableRemnant,
    decimal TotalWastePercent,
    decimal TotalEfficiencyPercent,
    decimal TotalCost,
    bool BaselineComparable,
    string? BaselineIncomparableReason,
    int BaselineStockUsed,
    decimal BaselineWastePercent,
    decimal? WasteReductionPercent,
    decimal BaselineTotalCost,
    decimal? CostSavings,
    decimal? CostSavingsPercent,
    bool SanityCheckPassed,
    JsonElement SanityCheckErrors,
    JsonElement RequestPayload,
    JsonElement BaselineComparison,
    JsonElement UnfulfilledOrders,
    JsonElement RemnantsGenerated,
    DateTime CreatedAtUtc,
    List<CuttingPatternDto> Patterns,
    ProductionStatus ProductionStatus = ProductionStatus.Draft,
    Guid? ApprovedByUserId = null,
    DateTime? ApprovedAtUtc = null,
    Guid? ExecutedByUserId = null,
    DateTime? ExecutedAtUtc = null,
    List<StockReservationDto>? Reservations = null,
    List<StockMovementDto>? StockMovements = null);
