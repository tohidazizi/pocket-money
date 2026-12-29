using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace PocketMoney.Authentication;

/// <summary>
/// Registers the Firebase ID-token bearer scheme (API Spec §1.2 "Parent").
/// Issuer/audience are derived from the Firebase projectId; signing keys are
/// resolved from Google's public JWKS with an auto-refreshing configuration
/// manager — no secrets involved.
///
/// In allowed non-Production environments with <see cref="TestAuthOptions.IsActive"/>
/// enabled, <see cref="FirebaseAuthDefaults.Scheme"/> becomes a PolicyScheme that
/// routes <see cref="TestAuthDefaults.Issuer"/> tokens to <see cref="TestAuthDefaults.Scheme"/>
/// and all other tokens to Google's real JWKS validator. In Production, only the
/// real Google JWKS validator is registered.
/// </summary>
public static class FirebaseAuthenticationExtensions
{
    public const string ProjectIdConfigurationKey = "Firebase:ProjectId";

    private static readonly JsonWebTokenHandler TokenPeekHandler = new();

    public static AuthenticationBuilder AddFirebaseAuthentication(
        this AuthenticationBuilder builder, IConfiguration configuration) =>
        builder.AddFirebaseAuthentication(configuration, TestAuthOptions.Inactive);

    public static AuthenticationBuilder AddFirebaseAuthentication(
        this AuthenticationBuilder builder, IConfiguration configuration, TestAuthOptions testAuth)
    {
        ArgumentNullException.ThrowIfNull(testAuth);

        var projectId = configuration[ProjectIdConfigurationKey]
            ?? throw new InvalidOperationException(
                $"Missing configuration '{ProjectIdConfigurationKey}' (SDS §1.4).");

        // Auto-refreshing OIDC metadata → JWKS cache. The JwtBearer handler
        // re-fetches on unknown signing keys (token replay after key rotation).
        var configurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
            FirebaseAuthDefaults.MetadataAddress(projectId),
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever { RequireHttps = true });

        void ConfigureRealFirebaseJwt(JwtBearerOptions options)
        {
            // Keep raw claim names (`user_id`, `email`) — no inbound mapping.
            options.MapInboundClaims = false;
            options.ConfigurationManager = configurationManager;
            options.Events = JwtBearerChallenge.ProblemDetailsEvents();

            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = FirebaseAuthDefaults.Issuer(projectId),
                ValidateAudience = true,
                ValidAudience = projectId,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
            };
        }

        if (!testAuth.IsActive)
        {
            // Production (and any environment where TestAuth is inactive):
            // ONLY register the real Google JWKS bearer scheme.
            builder.AddJwtBearer(FirebaseAuthDefaults.Scheme, ConfigureRealFirebaseJwt);
            return builder;
        }

        // Non-Production with TestAuth active: route tokens by issuer so both
        // real Firebase sign-in and automated Test Auth work side by side.
        builder
            .AddPolicyScheme(FirebaseAuthDefaults.Scheme, "FirebaseOrTest", options =>
            {
                options.ForwardDefaultSelector = SelectFirebaseOrTestScheme;
            })
            .AddJwtBearer(FirebaseAuthDefaults.RealScheme, ConfigureRealFirebaseJwt)
            .AddJwtBearer(TestAuthDefaults.Scheme, options =>
            {
                options.MapInboundClaims = false;
                options.Events = JwtBearerChallenge.ProblemDetailsEvents();
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = TestAuthDefaults.Issuer,
                    ValidateAudience = true,
                    ValidAudience = projectId,
                    ValidateLifetime = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(testAuth.SigningKey)),
                    ValidateIssuerSigningKey = true,
                };
            });

        return builder;
    }

    private static string SelectFirebaseOrTestScheme(HttpContext context)
    {
        var token = ExtractBearerOrHubToken(context);
        if (string.IsNullOrEmpty(token))
            return FirebaseAuthDefaults.RealScheme;

        try
        {
            if (TokenPeekHandler.CanReadToken(token))
            {
                var jwt = TokenPeekHandler.ReadJsonWebToken(token);
                if (string.Equals(jwt.Issuer, TestAuthDefaults.Issuer, StringComparison.Ordinal))
                    return TestAuthDefaults.Scheme;
            }
        }
        catch
        {
            // Malformed token — fall through to real scheme for standard 401 challenge.
        }

        return FirebaseAuthDefaults.RealScheme;
    }

    private static string? ExtractBearerOrHubToken(HttpContext context)
    {
        var authHeader = context.Request.Headers.Authorization.ToString();
        if (authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return authHeader["Bearer ".Length..].Trim();

        if (context.Request.Path.StartsWithSegments("/hubs")
            && context.Request.Query.TryGetValue("access_token", out var accessToken))
        {
            return accessToken.ToString().Trim();
        }

        return null;
    }
}
