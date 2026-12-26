using CutOptima.Application.Common.Interfaces;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Enums;
using FluentValidation;

namespace CutOptima.Application.Validators;

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Username).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(200);
    }
}

public sealed class RefreshTokenRequestValidator : AbstractValidator<RefreshTokenRequest>
{
    public RefreshTokenRequestValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty().MaximumLength(500);
    }
}

public sealed class CreateMaterialTypeRequestValidator : AbstractValidator<CreateMaterialTypeRequest>
{
    public CreateMaterialTypeRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.UnitPrice).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.ThicknessOrGrammage).GreaterThan(0m);
        RuleFor(x => x.Unit).NotEmpty().MaximumLength(20);
        RuleFor(x => x.Description).MaximumLength(500);
    }
}

public sealed class UpdateMaterialTypeRequestValidator : AbstractValidator<UpdateMaterialTypeRequest>
{
    public UpdateMaterialTypeRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.UnitPrice).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.ThicknessOrGrammage).GreaterThan(0m);
        RuleFor(x => x.Unit).NotEmpty().MaximumLength(20);
        RuleFor(x => x.Description).MaximumLength(500);
    }
}

public sealed class CreateMachineProfileRequestValidator : AbstractValidator<CreateMachineProfileRequest>
{
    public CreateMachineProfileRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.KerfMm).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.EdgeTrimLeftMm).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.EdgeTrimRightMm).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.EdgeTrim2DMm).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.MaxKnives).GreaterThanOrEqualTo(1);
        RuleFor(x => x.MinRemnantWidthMm).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.MinRemnantHeightMm).GreaterThanOrEqualTo(0m);
    }
}

public sealed class UpdateMachineProfileRequestValidator : AbstractValidator<UpdateMachineProfileRequest>
{
    public UpdateMachineProfileRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.KerfMm).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.EdgeTrimLeftMm).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.EdgeTrimRightMm).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.EdgeTrim2DMm).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.MaxKnives).GreaterThanOrEqualTo(1);
        RuleFor(x => x.MinRemnantWidthMm).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.MinRemnantHeightMm).GreaterThanOrEqualTo(0m);
    }
}

public sealed class CreateStockItemRequestValidator : AbstractValidator<CreateStockItemRequest>
{
    public CreateStockItemRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(60);
        RuleFor(x => x.MaterialTypeId).NotEmpty();
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.WidthMm).GreaterThan(0m);
        RuleFor(x => x.Quantity).GreaterThanOrEqualTo(1);
        RuleFor(x => x.UnitCost).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.Status).IsInEnum();

        When(x => x.Mode == CuttingMode.Roll1D, () =>
        {
            RuleFor(x => x.RollLengthM)
                .NotNull().WithMessage("RollLengthM is required for 1D roll stock.")
                .GreaterThan(0m);
            RuleFor(x => x.HeightMm)
                .Null().WithMessage("HeightMm must be null for 1D roll stock (use RollLengthM).");
        });

        When(x => x.Mode == CuttingMode.Sheet2D, () =>
        {
            RuleFor(x => x.HeightMm)
                .NotNull().WithMessage("HeightMm is required for 2D sheet stock.")
                .GreaterThan(0m);
            RuleFor(x => x.RollLengthM)
                .Null().WithMessage("RollLengthM must be null for 2D sheet stock (use HeightMm).");
        });
    }
}

public sealed class UpdateStockItemRequestValidator : AbstractValidator<UpdateStockItemRequest>
{
    public UpdateStockItemRequestValidator()
    {
        RuleFor(x => x.WidthMm).GreaterThan(0m);
        RuleFor(x => x.Quantity).GreaterThanOrEqualTo(0);
        RuleFor(x => x.UnitCost).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.Status).IsInEnum();
        RuleFor(x => x.HeightMm).GreaterThan(0m).When(x => x.HeightMm.HasValue);
        RuleFor(x => x.RollLengthM).GreaterThan(0m).When(x => x.RollLengthM.HasValue);
    }
}

public sealed class CreateOrderRequestValidator : AbstractValidator<CreateOrderRequest>
{
    public CreateOrderRequestValidator()
    {
        RuleFor(x => x.OrderNumber).NotEmpty().MaximumLength(60);
        RuleFor(x => x.CustomerName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.MaterialTypeId).NotEmpty();
        RuleFor(x => x.Mode).IsInEnum();
        RuleFor(x => x.Items).NotEmpty().WithMessage("Order must contain at least one item.");

        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.Label).NotEmpty().MaximumLength(150);
            item.RuleFor(i => i.WidthMm).GreaterThan(0m);
            item.RuleFor(i => i.Quantity).GreaterThanOrEqualTo(1);
            item.RuleFor(i => i.Priority).GreaterThanOrEqualTo(1);
            item.RuleFor(i => i.RequiredLengthM).GreaterThan(0m).When(i => i.RequiredLengthM.HasValue);
            item.RuleFor(i => i.HeightMm).GreaterThan(0m).When(i => i.HeightMm.HasValue);
        });

        When(x => x.Mode == CuttingMode.Roll1D, () =>
        {
            RuleForEach(x => x.Items).ChildRules(item =>
            {
                item.RuleFor(i => i.HeightMm)
                    .Null().WithMessage("HeightMm must be null for 1D roll order items.");
            });
        });

        When(x => x.Mode == CuttingMode.Sheet2D, () =>
        {
            RuleForEach(x => x.Items).ChildRules(item =>
            {
                item.RuleFor(i => i.HeightMm)
                    .NotNull().WithMessage("HeightMm is required for 2D sheet order items.")
                    .GreaterThan(0m);
                item.RuleFor(i => i.RequiredLengthM)
                    .Null().WithMessage("RequiredLengthM must be null for 2D sheet order items.");
            });
        });
    }
}

public sealed class UpdateOrderRequestValidator : AbstractValidator<UpdateOrderRequest>
{
    public UpdateOrderRequestValidator()
    {
        RuleFor(x => x.CustomerName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.Items).NotEmpty();
        RuleForEach(x => x.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.Label).NotEmpty().MaximumLength(150);
            item.RuleFor(i => i.WidthMm).GreaterThan(0m);
            item.RuleFor(i => i.Quantity).GreaterThanOrEqualTo(1);
            item.RuleFor(i => i.Priority).GreaterThanOrEqualTo(1);
            item.RuleFor(i => i.RequiredLengthM).GreaterThan(0m).When(i => i.RequiredLengthM.HasValue);
            item.RuleFor(i => i.HeightMm).GreaterThan(0m).When(i => i.HeightMm.HasValue);
        });
    }
}

public sealed class RunOptimizationRequestValidator : AbstractValidator<RunOptimizationRequest>
{
    public RunOptimizationRequestValidator(ISolverBudgetPolicy budgetPolicy)
    {
        RuleFor(x => x.MachineProfileId).NotEmpty();
        RuleFor(x => x.StockItemIds).NotEmpty().WithMessage("At least one stock item must be selected.");
        RuleFor(x => x.OrderIds).NotEmpty().WithMessage("At least one order must be selected.");
        RuleFor(x => x.OptimizationMode).IsInEnum();
        RuleFor(x => x.MaxSolveSeconds)
            .GreaterThan(0m)
            .LessThanOrEqualTo(budgetPolicy.MaxAllowedSolveSeconds)
            .WithMessage($"MaxSolveSeconds must be between {budgetPolicy.MinSolveSeconds} and {budgetPolicy.MaxAllowedSolveSeconds} seconds.");
    }
}
