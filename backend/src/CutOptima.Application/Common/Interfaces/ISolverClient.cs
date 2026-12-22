using CutOptima.Application.SolverContracts;
using CutOptima.Domain.Enums;

namespace CutOptima.Application.Common.Interfaces;

public sealed record SolverCallResult<TResponse>(
    bool TransportSucceeded,
    SolverOutcomeStatus? TransportFailureStatus,
    string? TransportErrorMessage,
    TResponse? Response,
    string? RawResponseJson
);

public interface ISolverClient
{
    Task<SolverCallResult<Solver1DResponse>> Solve1DAsync(
        Solver1DRequest request,
        CancellationToken cancellationToken = default);

    Task<SolverCallResult<Solver2DResponse>> Solve2DAsync(
        Solver2DRequest request,
        CancellationToken cancellationToken = default);
}
