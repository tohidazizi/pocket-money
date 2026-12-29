using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace PocketMoney.Authentication;

/// <summary>
/// Mints HS256 JWTs carrying the exact Firebase parent claims (<c>sub</c>,
/// <c>user_id</c>, <c>email</c>, <c>email_verified</c>, <c>name</c>) for
/// non-Production automated tests. Production never registers the validator
/// for <see cref="TestAuthDefaults.Issuer"/>.
/// </summary>
public static class TestParentTokenIssuer
{
    public sealed record IssuedTestParentToken(
        string Uid,
        string Email,
        string DisplayName,
        string IdToken,
        DateTimeOffset ExpiresAt);

    public static string DeriveUid(string email)
    {
        var normalized = email.Trim().ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return $"test-{Convert.ToHexString(hash)[..16].ToLowerInvariant()}";
    }

    public static IssuedTestParentToken Issue(
        string email,
        string firebaseProjectId,
        string signingKey,
        string? uid = null,
        string? displayName = null,
        bool emailVerified = true,
        TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(firebaseProjectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(signingKey);

        var normalizedEmail = email.Trim().ToLowerInvariant();
        var resolvedUid = string.IsNullOrWhiteSpace(uid) ? DeriveUid(normalizedEmail) : uid.Trim();
        var resolvedName = string.IsNullOrWhiteSpace(displayName)
            ? normalizedEmail.Split('@')[0]
            : displayName.Trim();

        var now = (time ?? TimeProvider.System).GetUtcNow();
        var expires = now.AddHours(1);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, resolvedUid),
            new Claim(FirebaseAuthDefaults.UserIdClaim, resolvedUid),
            new Claim(FirebaseAuthDefaults.EmailClaim, normalizedEmail),
            new Claim(
                FirebaseAuthDefaults.EmailVerifiedClaim,
                emailVerified ? "true" : "false",
                ClaimValueTypes.Boolean),
            new Claim("name", resolvedName),
            new Claim(
                JwtRegisteredClaimNames.Iat,
                now.ToUnixTimeSeconds().ToString(),
                ClaimValueTypes.Integer64),
        };

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: TestAuthDefaults.Issuer,
            audience: firebaseProjectId,
            claims: claims,
            notBefore: now.UtcDateTime,
            expires: expires.UtcDateTime,
            signingCredentials: credentials);

        var jwt = new JwtSecurityTokenHandler().WriteToken(token);
        return new IssuedTestParentToken(resolvedUid, normalizedEmail, resolvedName, jwt, expires);
    }
}
