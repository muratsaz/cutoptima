using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CutOptima.Application.Common.Interfaces;
using CutOptima.Application.SolverContracts;
using CutOptima.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CutOptima.Infrastructure.Solver;

public sealed class SolverClientOptions
{
    public const string SectionName = "SolverService";
    public string BaseUrl { get; set; } = "http://localhost:8001";
    public string ApiKey { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 30;
    public decimal MaxAllowedSolveSeconds { get; set; } = 120m;
    public int HttpTimeoutBufferSeconds { get; set; } = 2;
    public int MaxRetries { get; set; } = 2;
    public int RetryBaseDelayMs { get; set; } = 200;
    public int MaxConcurrentRequests { get; set; } = 4;
}

public sealed class ConfiguredSolverBudgetPolicy(IOptions<SolverClientOptions> options) : ISolverBudgetPolicy
{
    public decimal MinSolveSeconds => 0.001m;

    public decimal MaxAllowedSolveSeconds =>
        Math.Clamp(options.Value.MaxAllowedSolveSeconds <= 0m ? 120m : options.Value.MaxAllowedSolveSeconds, 0.01m, 120m);

    public int HttpTimeoutBufferSeconds => Math.Max(1, options.Value.HttpTimeoutBufferSeconds);
}

public sealed class PythonSolverClient : ISolverClient
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static readonly HashSet<string> ValidSolverStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "OPTIMAL",
        "FEASIBLE",
        "PARTIAL",
        "INFEASIBLE",
        "NO_SOLUTION_WITHIN_TIME_LIMIT",
        "NO_SOLUTION_FOUND",
        "INVALID"
    };

    private readonly HttpClient _httpClient;
    private readonly SolverClientOptions _options;
    private readonly ILogger<PythonSolverClient> _logger;
    private readonly SemaphoreSlim _concurrencyGate;

    public PythonSolverClient(
        HttpClient httpClient,
        IOptions<SolverClientOptions> options,
        ILogger<PythonSolverClient> logger,
        SemaphoreSlim concurrencyGate)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
        _concurrencyGate = concurrencyGate;
    }

    public Task<SolverCallResult<Solver1DResponse>> Solve1DAsync(
        Solver1DRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<Solver1DRequest, Solver1DResponse>("/api/v1/solve/1d", request, request.MaxSolveSeconds, cancellationToken);

    public Task<SolverCallResult<Solver2DResponse>> Solve2DAsync(
        Solver2DRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<Solver2DRequest, Solver2DResponse>("/api/v1/solve/2d", request, request.MaxSolveSeconds, cancellationToken);

    private TimeSpan ComputeEffectiveHttpTimeout(decimal requestedSolveSeconds)
    {
        var bufferSec = Math.Max(1, _options.HttpTimeoutBufferSeconds);
        var requiredSec = (double)Math.Max(0.01m, requestedSolveSeconds) + bufferSec;
        var configuredSec = Math.Max(1.0, _options.TimeoutSeconds);
        return TimeSpan.FromSeconds(Math.Max(configuredSec, requiredSec));
    }

    private async Task<SolverCallResult<TResponse>> SendAsync<TRequest, TResponse>(
        string path,
        TRequest payload,
        decimal requestedSolveSeconds,
        CancellationToken cancellationToken)
    {
        await _concurrencyGate.WaitAsync(cancellationToken);
        try
        {
            var effectiveTimeout = ComputeEffectiveHttpTimeout(requestedSolveSeconds);
            var maxAttempts = Math.Max(1, _options.MaxRetries + 1);
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

                try
                {
                    using var reqMsg = new HttpRequestMessage(HttpMethod.Post, path)
                    {
                        Content = JsonContent.Create(payload, options: JsonOpts)
                    };
                    if (!string.IsNullOrWhiteSpace(_options.ApiKey))
                        reqMsg.Headers.TryAddWithoutValidation("X-Api-Key", _options.ApiKey);

                    using var resp = await _httpClient.SendAsync(reqMsg, linkedCts.Token);
                    var raw = await resp.Content.ReadAsStringAsync(linkedCts.Token);

                    if (resp.IsSuccessStatusCode)
                    {
                        return ParseAndValidateResponse<TResponse>(raw, path);
                    }

                    if (IsTransientStatus(resp.StatusCode) && attempt < maxAttempts)
                    {
                        _logger.LogWarning(
                            "Solver transient HTTP {StatusCode} on {Path} (attempt {Attempt}/{Max}). Retrying...",
                            (int)resp.StatusCode, path, attempt, maxAttempts);
                        await Task.Delay(_options.RetryBaseDelayMs * attempt, cancellationToken);
                        continue;
                    }

                    var failureStatus = IsTransientStatus(resp.StatusCode)
                        ? SolverOutcomeStatus.TransportUnavailable
                        : SolverOutcomeStatus.TransportError;

                    // Log raw body internally, never expose raw upstream response to API clients
                    _logger.LogWarning(
                        "Solver returned non-success HTTP {StatusCode} on {Path}. Raw length={Length}",
                        (int)resp.StatusCode, path, raw.Length);

                    return new SolverCallResult<TResponse>(
                        false,
                        failureStatus,
                        $"Solver service returned HTTP {(int)resp.StatusCode}.",
                        default,
                        null);
                }
                catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning("Solver HTTP timeout after {Timeout:0.##}s on {Path}.", effectiveTimeout.TotalSeconds, path);
                    return new SolverCallResult<TResponse>(
                        false,
                        SolverOutcomeStatus.TransportTimeout,
                        $"Solver HTTP request timed out after {effectiveTimeout.TotalSeconds:0.##}s.",
                        default,
                        null);
                }
                catch (HttpRequestException ex)
                {
                    if (attempt < maxAttempts)
                    {
                        _logger.LogWarning(ex,
                            "Solver network error on {Path} (attempt {Attempt}/{Max}). Retrying...",
                            path, attempt, maxAttempts);
                        await Task.Delay(_options.RetryBaseDelayMs * attempt, cancellationToken);
                        continue;
                    }

                    return new SolverCallResult<TResponse>(
                        false,
                        SolverOutcomeStatus.TransportUnavailable,
                        "Solver service is unreachable.",
                        default,
                        null);
                }
            }

            return new SolverCallResult<TResponse>(
                false, SolverOutcomeStatus.TransportUnavailable, "Solver retries exhausted.", default, null);
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    private SolverCallResult<TResponse> ParseAndValidateResponse<TResponse>(string raw, string path)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            _logger.LogWarning("Solver returned empty response body on {Path}.", path);
            return new SolverCallResult<TResponse>(
                false,
                SolverOutcomeStatus.TransportError,
                "Solver returned an empty response body.",
                default,
                null);
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                _logger.LogWarning("Solver returned non-object JSON payload on {Path}.", path);
                return new SolverCallResult<TResponse>(
                    false,
                    SolverOutcomeStatus.TransportError,
                    "Solver returned an invalid JSON structure.",
                    default,
                    null);
            }

            if (!HasRequiredFields<TResponse>(root, out var missingField))
            {
                _logger.LogWarning("Solver response on {Path} missing or invalid required field '{Field}'.", path, missingField);
                return new SolverCallResult<TResponse>(
                    false,
                    SolverOutcomeStatus.TransportError,
                    "Solver response is missing required contract fields.",
                    default,
                    null);
            }

            var parsed = JsonSerializer.Deserialize<TResponse>(raw, JsonOpts);
            if (parsed is null)
            {
                return new SolverCallResult<TResponse>(
                    false,
                    SolverOutcomeStatus.TransportError,
                    "Solver response could not be deserialized.",
                    default,
                    null);
            }

            return new SolverCallResult<TResponse>(true, null, null, parsed, raw);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Solver returned malformed JSON on {Path}.", path);
            return new SolverCallResult<TResponse>(
                false,
                SolverOutcomeStatus.TransportError,
                "Solver returned a malformed JSON response.",
                default,
                null);
        }
    }

    private static bool HasRequiredFields<TResponse>(JsonElement root, out string? missingField)
    {
        if (!root.TryGetProperty("status", out var statusEl) ||
            statusEl.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(statusEl.GetString()) ||
            !ValidSolverStatuses.Contains(statusEl.GetString()!))
        {
            missingField = "status";
            return false;
        }

        if (!root.TryGetProperty("patterns", out var patternsEl) || patternsEl.ValueKind != JsonValueKind.Array)
        {
            missingField = "patterns";
            return false;
        }

        if (!root.TryGetProperty("unfulfilled_orders", out var unfulEl) || unfulEl.ValueKind != JsonValueKind.Array)
        {
            missingField = "unfulfilled_orders";
            return false;
        }

        if (!root.TryGetProperty("remnants_generated", out var remEl) || remEl.ValueKind != JsonValueKind.Array)
        {
            missingField = "remnants_generated";
            return false;
        }

        if (!root.TryGetProperty("baseline_comparison", out var baseEl) || baseEl.ValueKind != JsonValueKind.Object)
        {
            missingField = "baseline_comparison";
            return false;
        }

        if (!root.TryGetProperty("sanity_check", out var sanityEl) ||
            sanityEl.ValueKind != JsonValueKind.Object ||
            !sanityEl.TryGetProperty("passed", out var passedEl) ||
            (passedEl.ValueKind != JsonValueKind.True && passedEl.ValueKind != JsonValueKind.False))
        {
            missingField = "sanity_check.passed";
            return false;
        }

        var is1D = typeof(TResponse) == typeof(Solver1DResponse);
        var is2D = typeof(TResponse) == typeof(Solver2DResponse);

        var idx = 0;
        foreach (var pat in patternsEl.EnumerateArray())
        {
            if (pat.ValueKind != JsonValueKind.Object)
            {
                missingField = $"patterns[{idx}]";
                return false;
            }

            if (is1D && !ValidatePattern1D(pat, idx, out missingField))
                return false;
            if (is2D && !ValidatePattern2D(pat, idx, out missingField))
                return false;
            idx++;
        }

        missingField = null;
        return true;
    }

    private static bool ValidatePattern1D(JsonElement pat, int idx, out string? missingField)
    {
        if (!HasPositiveNumber(pat, "pattern_index") ||
            !HasNonEmptyString(pat, "stock_id") ||
            !HasPositiveNumber(pat, "stock_width_mm") ||
            !HasPositiveNumber(pat, "stock_length_m") ||
            !HasPositiveNumber(pat, "repeat_count") ||
            !HasNumber(pat, "knives_used") ||
            !HasNumber(pat, "waste_percent") ||
            !HasNumber(pat, "efficiency_percent") ||
            !pat.TryGetProperty("strips", out var strips) || strips.ValueKind != JsonValueKind.Array ||
            !pat.TryGetProperty("knife_positions_mm", out var knives) || knives.ValueKind != JsonValueKind.Array)
        {
            missingField = $"patterns[{idx}] (1D contract fields)";
            return false;
        }

        foreach (var s in strips.EnumerateArray())
        {
            if (s.ValueKind != JsonValueKind.Object ||
                !HasNonEmptyString(s, "order_item_id") ||
                !HasPositiveNumber(s, "width_mm") ||
                !HasNumber(s, "x_start_mm") ||
                !HasNumber(s, "x_end_mm"))
            {
                missingField = $"patterns[{idx}].strips";
                return false;
            }
        }

        foreach (var k in knives.EnumerateArray())
        {
            if (k.ValueKind != JsonValueKind.Number)
            {
                missingField = $"patterns[{idx}].knife_positions_mm";
                return false;
            }
        }

        missingField = null;
        return true;
    }

    private static bool ValidatePattern2D(JsonElement pat, int idx, out string? missingField)
    {
        if (!HasPositiveNumber(pat, "pattern_index") ||
            !HasNonEmptyString(pat, "stock_id") ||
            !HasPositiveNumber(pat, "stock_width_mm") ||
            !HasPositiveNumber(pat, "stock_height_mm") ||
            !HasNumber(pat, "waste_percent") ||
            !HasNumber(pat, "efficiency_percent") ||
            !pat.TryGetProperty("pieces", out var pieces) || pieces.ValueKind != JsonValueKind.Array ||
            !pat.TryGetProperty("cut_steps", out var cutSteps) || cutSteps.ValueKind != JsonValueKind.Array ||
            !pat.TryGetProperty("remnants", out var remnants) || remnants.ValueKind != JsonValueKind.Array)
        {
            missingField = $"patterns[{idx}] (2D contract fields)";
            return false;
        }

        foreach (var p in pieces.EnumerateArray())
        {
            if (p.ValueKind != JsonValueKind.Object ||
                !HasNonEmptyString(p, "order_item_id") ||
                !HasNumber(p, "x_mm") ||
                !HasNumber(p, "y_mm") ||
                !HasPositiveNumber(p, "width_mm") ||
                !HasPositiveNumber(p, "height_mm") ||
                !HasBool(p, "rotated"))
            {
                missingField = $"patterns[{idx}].pieces";
                return false;
            }
        }

        foreach (var step in cutSteps.EnumerateArray())
        {
            if (step.ValueKind != JsonValueKind.Object ||
                !HasPositiveNumber(step, "step_index") ||
                !HasNonEmptyString(step, "parent_node_id") ||
                !HasNonEmptyString(step, "axis") ||
                !HasPositiveNumber(step, "offset_mm") ||
                !HasPositiveNumber(step, "position_mm") ||
                !HasNumber(step, "kerf_mm") ||
                !HasNonEmptyString(step, "child_a_id"))
            {
                missingField = $"patterns[{idx}].cut_steps";
                return false;
            }
        }

        foreach (var rem in remnants.EnumerateArray())
        {
            if (rem.ValueKind != JsonValueKind.Object ||
                !HasNumber(rem, "x_mm") ||
                !HasNumber(rem, "y_mm") ||
                !HasPositiveNumber(rem, "width_mm") ||
                !HasPositiveNumber(rem, "height_mm") ||
                !HasNumber(rem, "area_mm2"))
            {
                missingField = $"patterns[{idx}].remnants";
                return false;
            }
        }

        missingField = null;
        return true;
    }

    private static bool HasNonEmptyString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) &&
        el.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(el.GetString());

    private static bool HasNumber(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number;

    private static bool HasPositiveNumber(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) &&
        el.ValueKind == JsonValueKind.Number &&
        el.TryGetDecimal(out var val) &&
        val > 0m;

    private static bool HasBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) &&
        (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False);

    private static bool IsTransientStatus(HttpStatusCode code) =>
        code is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
}
