using System.Text;
using System.Text.Json.Serialization;
using CutOptima.Api.Middleware;
using CutOptima.Domain.Enums;
using CutOptima.Infrastructure;
using CutOptima.Infrastructure.Persistence;
using CutOptima.Infrastructure.Persistence.Seed;
using CutOptima.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((ctx, services, cfg) =>
    cfg.ReadFrom.Configuration(ctx.Configuration)
       .ReadFrom.Services(services)
       .Enrich.FromLogContext()
       .WriteTo.Console());

builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services.AddControllers()
    .AddJsonOptions(opts =>
    {
        opts.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<JwtSettings>>((opts, jwtOpts) =>
    {
        var s = jwtOpts.Value;
        JwtSettings.ValidateSecretKeyOrThrow(s.SecretKey);

        opts.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = s.Issuer,
            ValidAudience = s.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(s.SecretKey)),
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "CutOptima Core API",
        Version = "v1",
        Description = "Industrial 1D Roll Slitting & 2D Guillotine Sheet Cutting Optimization Platform API."
    });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter JWT Bearer token."
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

// Fail-fast startup check for external Jwt:SecretKey (rejects missing, short, or known example keys)
JwtSettings.ValidateSecretKeyOrThrow(app.Services.GetRequiredService<IOptions<JwtSettings>>().Value.SecretKey);

app.UseSerilogRequestLogging();
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", async (CutOptimaDbContext db, CancellationToken ct) =>
{
    var dbOk = false;
    var schemaReady = false;
    var adminInitialized = false;
    var pendingCount = -1;

    try
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
        dbOk = await db.Database.CanConnectAsync(timeoutCts.Token);
        if (dbOk)
        {
            var applied = (await db.Database.GetAppliedMigrationsAsync(timeoutCts.Token)).ToList();
            var pending = (await db.Database.GetPendingMigrationsAsync(timeoutCts.Token)).ToList();
            pendingCount = pending.Count;
            schemaReady = applied.Count > 0 && pending.Count == 0;
            if (schemaReady)
            {
                adminInitialized = await db.Users.AsNoTracking()
                    .AnyAsync(u => u.Role == UserRole.Admin && u.IsActive, timeoutCts.Token);
            }
        }
    }
    catch
    {
        dbOk = false;
        schemaReady = false;
        adminInitialized = false;
    }

    var healthy = dbOk && schemaReady && adminInitialized;
    var payload = new
    {
        status = healthy ? "healthy" : "unhealthy",
        service = "CutOptima.Api",
        database = dbOk ? "connected" : "unreachable",
        schemaReady,
        adminInitialized,
        pendingMigrations = pendingCount >= 0 ? (int?)pendingCount : null
    };

    return healthy
        ? Results.Ok(payload)
        : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

app.MapControllers();

// Production one-shot bootstrap CLI mode: `dotnet CutOptima.Api.dll --bootstrap [--seed-demo]`
if (args.Any(a => a.Equals("--bootstrap", StringComparison.OrdinalIgnoreCase)))
{
    var includeDemo = args.Any(a => a.Equals("--seed-demo", StringComparison.OrdinalIgnoreCase));
    try
    {
        using var scope = app.Services.CreateScope();
        var seeder = scope.ServiceProvider.GetRequiredService<DbSeeder>();
        await seeder.BootstrapProductionAsync(includeDemo);
        Console.WriteLine($"CutOptima bootstrap completed successfully (includeDemoData={includeDemo}).");
        Environment.ExitCode = 0;
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine($"[CutOptima Bootstrap Error] {ex.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

// Auto-apply migrations & idempotent seed in Development (skipped in Production & Testing)
if (app.Environment.IsDevelopment())
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<CutOptimaDbContext>();
    await db.Database.MigrateAsync();
    var seeder = scope.ServiceProvider.GetRequiredService<DbSeeder>();
    await seeder.SeedAsync();
}

app.Run();

public partial class Program;
