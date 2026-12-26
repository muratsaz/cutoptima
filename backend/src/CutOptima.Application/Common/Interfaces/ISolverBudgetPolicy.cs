namespace CutOptima.Application.Common.Interfaces;

public interface ISolverBudgetPolicy
{
    decimal MinSolveSeconds { get; }
    decimal MaxAllowedSolveSeconds { get; }
    int HttpTimeoutBufferSeconds { get; }
}
