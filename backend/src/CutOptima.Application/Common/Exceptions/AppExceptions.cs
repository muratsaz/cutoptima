using CutOptima.Domain.Enums;

namespace CutOptima.Application.Common.Exceptions;

public class NotFoundException(string message) : Exception(message);

public class ConflictException(string message) : Exception(message);

public class UnauthorizedException(string message) : Exception(message);

public class BadRequestException(string message) : Exception(message);

public class SolverTransportException(
    Guid jobId,
    SolverOutcomeStatus transportStatus,
    string message) : Exception(message)
{
    public Guid JobId { get; } = jobId;
    public SolverOutcomeStatus TransportStatus { get; } = transportStatus;
}
