using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CutOptima.Application.Common.Interfaces;
using CutOptima.Application.DTOs;
using CutOptima.Infrastructure.Persistence;
using CutOptima.Infrastructure.Persistence.Seed;
using CutOptima.Infrastructure.Solver;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CutOptima.Tests.Infrastructure;

public sealed class CutOptimaWebApplicationFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminPassword = "Admin123!TestPassword";
    public const string PlannerPassword = "Planner123!TestPassword";
    public const string OperatorPassword = "Operator123!TestPassword";
    public const string SolverApiKey = "test-solver-api-key-12345";

    public string DatabaseName { get; } = $"CutOptima_Test_{Guid.NewGuid():N}";
    public string? CustomConnectionString { get; set; }

    public string ConnectionString
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(CustomConnectionString))
                return CustomConnectionString;

            var template = Environment.GetEnvironmentVariable("CUTOPTIMA_TEST_SQL_CONNECTION_TEMPLATE");
            if (!string.IsNullOrWhiteSpace(template))
                return template.Replace("{DB}", DatabaseName, StringComparison.OrdinalIgnoreCase);

            return $"Server=localhost;Database={DatabaseName};Trusted_Connection=True;TrustServerCertificate=True;";
        }
    }

    public static string ResolveTestPythonExecutable(string solverDir)
    {
        var envPy = Environment.GetEnvironmentVariable("CUTOPTIMA_TEST_PYTHON_EXE");
        if (!string.IsNullOrWhiteSpace(envPy))
            return envPy;

        var winVenv = Path.Combine(solverDir, ".venv", "Scripts", "python.exe");
        if (File.Exists(winVenv))
            return winVenv;

        var unixVenv = Path.Combine(solverDir, ".venv", "bin", "python");
        if (File.Exists(unixVenv))
            return unixVenv;

        return OperatingSystem.IsWindows() ? "python" : "python3";
    }

    public string SolverBaseUrl { get; set; } = "http://127.0.0.1:8001";
    public int SolverTimeoutSeconds { get; set; } = 15;
    public decimal SolverMaxAllowedSolveSeconds { get; set; } = 120m;
    public int SolverHttpTimeoutBufferSeconds { get; set; } = 2;
    public int SolverMaxRetries { get; set; } = 1;
    public string EnvironmentName { get; set; } = "Testing";
    public string? OverrideAdminPassword { get; set; }
    public HttpMessageHandler? CustomSolverHandler { get; set; }
    public SaveChangesInterceptor? DbInterceptor { get; set; }

    public static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName);

        builder.ConfigureAppConfiguration((_, cfg) =>
        {
            cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = ConnectionString,
                ["Jwt:SecretKey"] = "CutOptimaTestJwtSecretKeyAtLeast32CharsLong!",
                ["Jwt:Issuer"] = "CutOptima.Api",
                ["Jwt:Audience"] = "CutOptima.Client",
                ["Jwt:AccessTokenMinutes"] = "30",
                ["Jwt:RefreshTokenDays"] = "7",
                ["SolverService:BaseUrl"] = SolverBaseUrl,
                ["SolverService:ApiKey"] = SolverApiKey,
                ["SolverService:TimeoutSeconds"] = SolverTimeoutSeconds.ToString(),
                ["SolverService:MaxAllowedSolveSeconds"] = SolverMaxAllowedSolveSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["SolverService:HttpTimeoutBufferSeconds"] = SolverHttpTimeoutBufferSeconds.ToString(),
                ["SolverService:MaxRetries"] = SolverMaxRetries.ToString(),
                ["SolverService:RetryBaseDelayMs"] = "20",
                ["SolverService:MaxConcurrentRequests"] = "4",
                ["SeedUsers:AdminPassword"] = OverrideAdminPassword ?? AdminPassword,
                ["SeedUsers:PlannerPassword"] = PlannerPassword,
                ["SeedUsers:OperatorPassword"] = OperatorPassword
            });
        });

        if (DbInterceptor is not null)
        {
            builder.ConfigureServices(services =>
            {
                var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<CutOptimaDbContext>));
                if (descriptor is not null) services.Remove(descriptor);
                services.AddDbContext<CutOptimaDbContext>(opts =>
                    opts.UseSqlServer(ConnectionString, sql => sql.MigrationsAssembly(typeof(CutOptimaDbContext).Assembly.FullName))
                        .AddInterceptors(DbInterceptor));
            });
        }

        if (CustomSolverHandler is not null)
        {
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISolverClient>();
                services.AddTransient<ISolverClient>(sp =>
                {
                    var opts = sp.GetRequiredService<IOptions<SolverClientOptions>>();
                    var logger = sp.GetRequiredService<ILogger<PythonSolverClient>>();
                    var gate = sp.GetRequiredService<SemaphoreSlim>();
                    var http = new HttpClient(CustomSolverHandler, disposeHandler: false)
                    {
                        BaseAddress = new Uri(opts.Value.BaseUrl),
                        Timeout = Timeout.InfiniteTimeSpan
                    };
                    return new PythonSolverClient(http, opts, logger, gate);
                });
            });
        }
    }

    public async Task InitializeAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
        await db.Database.MigrateAsync();
        var seeder = scope.ServiceProvider.GetRequiredService<DbSeeder>();
        await seeder.SeedAsync();
    }

    public new async Task DisposeAsync()
    {
        try
        {
            using var scope = Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
            await db.Database.EnsureDeletedAsync();
        }
        catch
        {
            // Ignore cleanup errors
        }
        await base.DisposeAsync();
    }

    public async Task<AuthResponse> LoginAsync(HttpClient client, string username, string password)
    {
        var resp = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(username, password));
        resp.EnsureSuccessStatusCode();
        var auth = await resp.Content.ReadFromJsonAsync<AuthResponse>(JsonOpts);
        Assert.NotNull(auth);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);
        return auth;
    }
}
