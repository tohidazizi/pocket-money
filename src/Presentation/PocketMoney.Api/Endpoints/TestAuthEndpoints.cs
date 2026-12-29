using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PocketMoney.Application;
using PocketMoney.Authentication;
using PocketMoney.Domain.Entities;
using PocketMoney.Global;
using PocketMoney.Persistence.Data;

namespace PocketMoney.Api.Endpoints;

/// <summary>
/// Strictly non-Production automation endpoints (<c>/api/v1/test/*</c>) gated by
/// <see cref="TestAuthOptions.IsActive"/> AND a constant-time-verified
/// <c>X-Test-Auth-Secret</c> header. Never mapped in Production.
/// </summary>
public static class TestAuthEndpoints
{
    public sealed record TestParentLoginRequest(
        string Email,
        string Password,
        string? Uid = null,
        string? DisplayName = null,
        bool? EmailVerified = null);

    public sealed record TestParentLoginResponse(
        string Uid,
        string Email,
        string DisplayName,
        string IdToken,
        DateTimeOffset ExpiresAt);

    public sealed record ResetIpBanRequest(string? IpAddress = null);

    public sealed record TestCleanupRequest(string? Email = null, string? Uid = null);

    public sealed record CreateTestInvitationRequest(string OwnerEmail, string InvitedEmail);

    public sealed record CreateTestInvitationResponse(Guid InvitationId, string Token, DateTimeOffset ExpiresAt);

    public static void MapTestAuth(
        this IEndpointRouteBuilder app,
        TestAuthOptions testAuth,
        IHostEnvironment environment)
    {
        // Defense-in-depth: refuse to map even if called erroneously in Production.
        if (environment.IsProduction() || !testAuth.IsActive)
            return;

        var group = app.MapGroup("/test")
            .AddEndpointFilter(async (ctx, next) =>
            {
                var supplied = ctx.HttpContext.Request.Headers[TestAuthDefaults.SecretHeaderName].ToString();
                if (!testAuth.VerifySecret(supplied))
                {
                    return Results.Problem(
                        statusCode: StatusCodes.Status401Unauthorized,
                        title: "Unauthorized",
                        detail: "Missing or invalid test auth secret.",
                        extensions: new Dictionary<string, object?> { ["code"] = "test_auth_unauthorized" });
                }

                return await next(ctx);
            });

        // POST /api/v1/test/auth/parent-login
        group.MapPost("/auth/parent-login", (
            [FromBody] TestParentLoginRequest request,
            IConfiguration configuration,
            TimeProvider time) =>
        {
            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid input",
                    detail: "Email and password are required.",
                    extensions: new Dictionary<string, object?> { ["code"] = "auth/invalid-email" });
            }

            if (!testAuth.VerifyPassword(request.Password))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Invalid credentials",
                    detail: "Wrong email or password.",
                    extensions: new Dictionary<string, object?> { ["code"] = "auth/invalid-credential" });
            }

            var projectId = configuration[FirebaseAuthenticationExtensions.ProjectIdConfigurationKey]
                ?? throw new InvalidOperationException(
                    $"Missing configuration '{FirebaseAuthenticationExtensions.ProjectIdConfigurationKey}'.");

            var normalizedEmail = request.Email.Trim().ToLowerInvariant();
            var emailVerified = request.EmailVerified
                ?? !normalizedEmail.StartsWith("unverified+", StringComparison.OrdinalIgnoreCase);

            var issued = TestParentTokenIssuer.Issue(
                email: normalizedEmail,
                firebaseProjectId: projectId,
                signingKey: testAuth.SigningKey,
                uid: request.Uid,
                displayName: request.DisplayName,
                emailVerified: emailVerified,
                time: time);

            return Results.Ok(new TestParentLoginResponse(
                issued.Uid,
                issued.Email,
                issued.DisplayName,
                issued.IdToken,
                issued.ExpiresAt));
        });

        // POST /api/v1/test/auth/reset-ip-ban
        group.MapPost("/auth/reset-ip-ban", async (
            [FromBody] ResetIpBanRequest? request,
            HttpContext http,
            PocketMoneyDbContext db,
            CancellationToken ct) =>
        {
            var ip = string.IsNullOrWhiteSpace(request?.IpAddress)
                ? http.Connection.RemoteIpAddress?.ToString() ?? "unknown"
                : request.IpAddress.Trim();

            var bansRemoved = await db.IpBans
                .Where(b => b.IpAddress == ip)
                .ExecuteDeleteAsync(ct);

            var attemptsRemoved = await db.LoginAttempts
                .Where(a => a.IpAddress == ip && !a.IsSuccessful)
                .ExecuteDeleteAsync(ct);

            return Results.Ok(new { ip, bansRemoved, attemptsRemoved });
        });

        // POST /api/v1/test/invitations/create
        // Creates a real pending invitation and returns the raw token (normally sent only via email)
        // so E2E tests can exercise the /login/parent?invite=<token> flow end-to-end.
        group.MapPost("/invitations/create", async (
            [FromBody] CreateTestInvitationRequest request,
            PocketMoneyDbContext db,
            TimeProvider time,
            CancellationToken ct) =>
        {
            var ownerUid = TestParentTokenIssuer.DeriveUid(request.OwnerEmail);
            var owner = await db.Parents.FirstOrDefaultAsync(p => p.Id == ownerUid, ct);
            if (owner is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Not found",
                    detail: "Owner parent does not exist yet.");
            }

            var invitedEmail = request.InvitedEmail.Trim().ToLowerInvariant();
            var now = time.GetUtcNow();
            var token = InvitationTokens.Generate();

            var invitation = new HouseholdInvitation
            {
                HouseholdId = owner.HouseholdId,
                InvitedEmail = invitedEmail,
                TokenHash = InvitationTokens.Hash(token),
                InvitedByParentId = owner.Id,
                ExpiresAt = now.AddDays(Constants.Invitation.ExpiryDays),
                CreatedAt = now,
            };
            db.HouseholdInvitations.Add(invitation);
            await db.SaveChangesAsync(ct);

            return Results.Ok(new CreateTestInvitationResponse(invitation.Id, token, invitation.ExpiresAt));
        });

        // POST /api/v1/test/cleanup
        // Removes a test parent's entire household subtree in safe FK order.
        group.MapPost("/cleanup", async (
            [FromBody] TestCleanupRequest request,
            PocketMoneyDbContext db,
            CancellationToken ct) =>
        {
            var uid = !string.IsNullOrWhiteSpace(request.Uid)
                ? request.Uid.Trim()
                : !string.IsNullOrWhiteSpace(request.Email)
                    ? TestParentTokenIssuer.DeriveUid(request.Email)
                    : null;

            if (uid is null)
                return Results.BadRequest(new { detail = "Provide email or uid." });

            var parent = await db.Parents.AsNoTracking().FirstOrDefaultAsync(p => p.Id == uid, ct);
            if (parent is null)
                return Results.Ok(new { deleted = false });

            var householdId = parent.HouseholdId;

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var childIds = await db.Children
                .Where(c => c.HouseholdId == householdId)
                .Select(c => c.Id)
                .ToListAsync(ct);

            if (childIds.Count > 0)
                await db.Transactions.Where(t => childIds.Contains(t.ChildId)).ExecuteDeleteAsync(ct);

            await db.Children.Where(c => c.HouseholdId == householdId).ExecuteDeleteAsync(ct);
            await db.HouseholdInvitations.Where(i => i.HouseholdId == householdId).ExecuteDeleteAsync(ct);
            await db.Parents.Where(p => p.HouseholdId == householdId).ExecuteDeleteAsync(ct);
            await db.Households.Where(h => h.Id == householdId).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);

            return Results.Ok(new { deleted = true, householdId });
        });
    }
}
