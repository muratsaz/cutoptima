using CutOptima.Application.Common.Interfaces;
using CutOptima.Application.Services;
using CutOptima.Application.Validators;
using CutOptima.Domain.Entities;
using CutOptima.Infrastructure.Pdf;
using CutOptima.Infrastructure.Persistence;
using CutOptima.Infrastructure.Persistence.Seed;
using CutOptima.Infrastructure.Security;
using CutOptima.Infrastructure.Solver;
using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CutOptima.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<JwtSettings>(configuration.GetSection(JwtSettings.SectionName));
        services.Configure<SolverClientOptions>(configuration.GetSection(SolverClientOptions.SectionName));
        services.Configure<SeedUsersOptions>(configuration.GetSection(SeedUsersOptions.SectionName));

        services.AddDbContext<CutOptimaDbContext>((sp, opts) =>
        {
            var cfg = sp.GetRequiredService<IConfiguration>();
            var connectionString = cfg.GetConnectionString("DefaultConnection")
                ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is required.");
            opts.UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(CutOptimaDbContext).Assembly.FullName));
        });

        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<CutOptimaDbContext>());
        services.AddScoped<DbSeeder>();

        services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.AddSingleton<ICutSheetPdfGenerator, QuestPdfCutSheetGenerator>();

        // Concurrency limiter shared across all PythonSolverClient instances
        services.AddSingleton(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<SolverClientOptions>>().Value;
            var maxConc = Math.Max(1, opts.MaxConcurrentRequests);
            return new SemaphoreSlim(maxConc, maxConc);
        });

        services.AddHttpClient<ISolverClient, PythonSolverClient>((sp, client) =>
        {
            var opts = sp.GetRequiredService<IOptions<SolverClientOptions>>().Value;
            client.BaseAddress = new Uri(opts.BaseUrl);
            // Outer HttpClient timeout slightly larger so per-attempt linked CTS controls exact timeout
            client.Timeout = TimeSpan.FromSeconds(Math.Max(opts.TimeoutSeconds + 5, 10));
        });

        // Application Services & Validators
        services.AddValidatorsFromAssemblyContaining<LoginRequestValidator>();
        services.AddScoped<AuthService>();
        services.AddScoped<MaterialService>();
        services.AddScoped<MachineProfileService>();
        services.AddScoped<StockService>();
        services.AddScoped<OrderService>();
        services.AddScoped<CuttingJobService>();

        return services;
    }
}
