using CutOptima.Application.Common.Exceptions;
using CutOptima.Application.Common.Interfaces;
using CutOptima.Application.DTOs;
using CutOptima.Domain.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CutOptima.Application.Services;

public sealed class AuthService(
    IApplicationDbContext db,
    IJwtTokenService jwt,
    IPasswordHasher<User> passwordHasher)
{
    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var user = await db.Users
            .FirstOrDefaultAsync(u => u.Username == request.Username && u.IsActive, ct);

        if (user is null)
            throw new UnauthorizedException("Invalid username or password.");

        var verification = passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verification == PasswordVerificationResult.Failed)
            throw new UnauthorizedException("Invalid username or password.");

        return await IssueTokensAsync(user, ct);
    }

    public async Task<AuthResponse> RefreshAsync(RefreshTokenRequest request, CancellationToken ct = default)
    {
        var hash = jwt.HashToken(request.RefreshToken);
        var (newPlainRefresh, newRefreshHash, newRefreshExp) = jwt.GenerateRefreshToken();
        var now = DateTime.UtcNow;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Atomic conditional consume: SQL Server row lock guarantees at most ONE concurrent
        // caller can transition RevokedAtUtc from NULL -> now for a given TokenHash.
        var rowsAffected = await db.TryConsumeRefreshTokenAsync(hash, newRefreshHash, now, ct);

        if (rowsAffected != 1)
        {
            await tx.RollbackAsync(ct);
            throw new UnauthorizedException("Refresh token has been revoked, expired, or is invalid.");
        }

        var user = await db.RefreshTokens
            .AsNoTracking()
            .Where(rt => rt.TokenHash == hash)
            .Select(rt => rt.User)
            .FirstOrDefaultAsync(ct);

        if (user is null || !user.IsActive)
        {
            await tx.RollbackAsync(ct);
            throw new UnauthorizedException("User account is inactive or not found.");
        }

        var (accessToken, accessExp) = jwt.GenerateAccessToken(user);

        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = newRefreshHash,
            ExpiresAtUtc = newRefreshExp,
            CreatedAtUtc = now
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new AuthResponse(
            accessToken,
            accessExp,
            newPlainRefresh,
            newRefreshExp,
            MapUser(user));
    }

    public async Task LogoutAsync(Guid userId, LogoutRequest request, CancellationToken ct = default)
    {
        var hash = jwt.HashToken(request.RefreshToken);
        var stored = await db.RefreshTokens
            .FirstOrDefaultAsync(rt => rt.TokenHash == hash && rt.UserId == userId, ct);

        if (stored is not null && stored.RevokedAtUtc is null)
        {
            stored.RevokedAtUtc = DateTime.UtcNow;
            stored.UpdatedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<UserProfileDto> GetProfileAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct)
            ?? throw new NotFoundException("User not found.");
        return MapUser(user);
    }

    private async Task<AuthResponse> IssueTokensAsync(User user, CancellationToken ct)
    {
        var (accessToken, accessExp) = jwt.GenerateAccessToken(user);
        var (plainRefresh, refreshHash, refreshExp) = jwt.GenerateRefreshToken();

        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = refreshHash,
            ExpiresAtUtc = refreshExp,
            CreatedAtUtc = DateTime.UtcNow
        });

        await db.SaveChangesAsync(ct);

        return new AuthResponse(
            accessToken,
            accessExp,
            plainRefresh,
            refreshExp,
            MapUser(user));
    }

    private static UserProfileDto MapUser(User u) =>
        new(u.Id, u.Username, u.Email, u.FullName, u.Role.ToString());
}
