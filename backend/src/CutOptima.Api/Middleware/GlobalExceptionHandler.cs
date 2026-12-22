using CutOptima.Application.Common.Exceptions;
using CutOptima.Domain.Enums;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace CutOptima.Api.Middleware;

public sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is ValidationException valEx)
        {
            var errors = valEx.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());

            var vpd = new ValidationProblemDetails(errors)
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Validation Failed",
                Detail = "One or more validation errors occurred.",
                Instance = httpContext.Request.Path
            };
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            await httpContext.Response.WriteAsJsonAsync(vpd, cancellationToken);
            return true;
        }

        if (exception is SolverTransportException solverEx)
        {
            var statusCode = solverEx.TransportStatus switch
            {
                SolverOutcomeStatus.TransportTimeout => StatusCodes.Status504GatewayTimeout,
                SolverOutcomeStatus.TransportUnavailable => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status502BadGateway
            };

            logger.LogWarning(solverEx, "Solver transport error for Job {JobId}: {Status}", solverEx.JobId, solverEx.TransportStatus);

            var pd = new ProblemDetails
            {
                Status = statusCode,
                Title = solverEx.TransportStatus.ToString(),
                Detail = solverEx.Message,
                Instance = httpContext.Request.Path
            };
            pd.Extensions["jobId"] = solverEx.JobId;
            pd.Extensions["solverStatus"] = solverEx.TransportStatus.ToString();

            httpContext.Response.StatusCode = statusCode;
            await httpContext.Response.WriteAsJsonAsync(pd, cancellationToken);
            return true;
        }

        var (code, title) = exception switch
        {
            NotFoundException => (StatusCodes.Status404NotFound, "Resource Not Found"),
            ConflictException => (StatusCodes.Status409Conflict, "Conflict"),
            UnauthorizedException => (StatusCodes.Status401Unauthorized, "Unauthorized"),
            BadRequestException => (StatusCodes.Status400BadRequest, "Bad Request"),
            _ => (StatusCodes.Status500InternalServerError, "Internal Server Error")
        };

        if (code >= 500)
            logger.LogError(exception, "Unhandled exception on {Path}", httpContext.Request.Path);
        else
            logger.LogInformation("Request error ({StatusCode}) on {Path}: {Message}", code, httpContext.Request.Path, exception.Message);

        var problem = new ProblemDetails
        {
            Status = code,
            Title = title,
            Detail = code >= 500 ? "An unexpected error occurred." : exception.Message,
            Instance = httpContext.Request.Path
        };
        httpContext.Response.StatusCode = code;
        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);
        return true;
    }
}
