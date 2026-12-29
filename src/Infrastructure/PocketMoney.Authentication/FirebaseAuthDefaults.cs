namespace PocketMoney.Authentication;

/// <summary>
/// Firebase ID-token authentication for parents (SDS §7.1.2, API Spec §1.2).
/// Verification uses Google's PUBLIC JWKS — no service account or private
/// key is required; the only configuration is the Firebase projectId.
/// </summary>
public static class FirebaseAuthDefaults
{
    public const string Scheme = "Firebase";

    /// <summary>
    /// Internal scheme name for real Google JWKS validation when non-Production
    /// Test Auth wraps <see cref="Scheme"/> in a forwarding PolicyScheme.
    /// </summary>
    internal const string RealScheme = "FirebaseReal";

    /// <summary>Firebase ID tokens carry the user UID in `user_id`.</summary>
    public const string UserIdClaim = "user_id";

    /// <summary>
    /// Firebase ID tokens carry the account email in `email`. It is NOT
    /// necessarily verified — see <see cref="EmailVerifiedClaim"/>.
    /// </summary>
    public const string EmailClaim = "email";

    /// <summary>
    /// JSON boolean claim: true only once Firebase has verified ownership of
    /// `email` (always true for Google sign-in; false for a fresh
    /// email/password account until the verification link is followed).
    /// </summary>
    public const string EmailVerifiedClaim = "email_verified";

    public static string Issuer(string projectId) =>
        $"https://securetoken.google.com/{projectId}";

    /// <summary>
    /// OIDC metadata document publishing the JWKS URI. Consumed by
    /// Microsoft.IdentityModel's ConfigurationManager (auto-refreshing cache).
    /// </summary>
    public static string MetadataAddress(string projectId) =>
        $"https://securetoken.google.com/{projectId}/.well-known/openid-configuration";
}

/// <summary>Claim helpers for the Firebase (parent) principal.</summary>
public static class FirebaseClaims
{
    /// <summary>
    /// True only when the `email_verified` claim is present and parses as
    /// boolean true ("true"/"True"). Missing or malformed → false (fail closed).
    /// </summary>
    public static bool IsEmailVerified(System.Security.Claims.ClaimsPrincipal principal) =>
        bool.TryParse(principal.FindFirst(FirebaseAuthDefaults.EmailVerifiedClaim)?.Value, out var verified)
        && verified;
}

/// <summary>Custom 365-day child JWT scheme (SDS §3.2).</summary>
public static class ChildAuthDefaults
{
    public const string Scheme = "Child";
}
