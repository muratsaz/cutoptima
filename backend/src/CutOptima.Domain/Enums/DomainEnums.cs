namespace CutOptima.Domain.Enums;

public enum CuttingMode
{
    Roll1D = 1,
    Sheet2D = 2
}

public enum StockStatus
{
    Available = 1,
    Reserved = 2,
    Consumed = 3
}

public enum OptimizationMode
{
    MinWaste = 1,
    MinSetups = 2,
    Balanced = 3
}

public enum CuttingJobStatus
{
    Pending = 1,
    Running = 2,
    Completed = 3,
    Failed = 4
}

public enum ProductionStatus
{
    Draft = 0,
    Approved = 1,
    Executed = 2
}

public enum StockReservationStatus
{
    Reserved = 1,
    Consumed = 2,
    Released = 3
}

public enum StockMovementType
{
    Reserved = 1,
    Consumed = 2,
    RemnantCreated = 3,
    Released = 4
}

public enum SolverOutcomeStatus
{
    Pending = 0,
    Optimal = 1,
    Feasible = 2,
    Partial = 3,
    Infeasible = 4,
    NoSolutionWithinTimeLimit = 5,
    NoSolutionFound = 6,
    Invalid = 7,
    TransportTimeout = 8,
    TransportUnavailable = 9,
    TransportError = 10,
    Cancelled = 11
}

public enum UserRole
{
    Admin = 1,
    Planner = 2,
    Operator = 3
}
