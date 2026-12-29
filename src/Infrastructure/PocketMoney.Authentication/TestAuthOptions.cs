using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace PocketMoney.Authentication;

/// <summary>
/// Constants for the strictly non-Production parent Test Auth mechanism.
/// </summary>
public static class TestAuthDefaults
{
    public const string SectionName = "TestAuth";
    public const string Scheme = "TestFirebase";
    public const string Issuer = "pocketmoney-test-auth";
    public const string SecretHeaderName = "X-Test-Auth-Secret";
    public const string DefaultParentPassword = "TestPass123!";
    public const int MinSigningKeyBytes = 32;

    /// <summary>
    /// Explicit environment allowlist. Anything outside this set — including
    /// Production and any unknown environment name — fails closed.
    /// </summary>
    public static readonly IReadOnlySet<string> AllowedEnvironments =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Environments.Development,
            "Test",
            "Testing",
            Environments.Staging,
        };
}

/// <summary>
/// Resolved Test Auth configuration with defense-in-depth Production guards.
/// </summary>
public sealed class TestAuthOptions
{
    public static TestAuthOptions Inactive { get; } = new(false, string.Empty, string.Empty, string.Empty);

    public bool IsActive { get; }
    public string Secret { get; }
    public string SigningKey { get; }
    public string ParentPassword { get; }

    private TestAuthOptions(bool isActive, string secret, string signingKey, string parentPassword)
    {
        IsActive = isActive;
        Secret = secret;
        SigningKey = signingKey;
        ParentPassword = parentPassword;
    }

    public static bool IsAllowedEnvironment(string? environmentName) =>
        !string.IsNullOrWhiteSpace(environmentName)
        && TestAuthDefaults.AllowedEnvironments.Contains(environmentName);

    /// <summary>
    /// Resolves and validates Test Auth settings against the current host environment.
    /// Throws immediately if <c>TestAuth:Enabled=true</c> is ever configured in Production.
    /// </summary>
    public static TestAuthOptions Resolve(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var section = configuration.GetSection(TestAuthDefaults.SectionName);
        var enabled = section.GetValue<bool>("Enabled");

        if (environment.IsProduction() && enabled)
        {
            throw new InvalidOperationException(
                "TestAuth cannot be enabled in the Production environment. " +
                "Remove TestAuth__Enabled / TestAuth:Enabled from Production configuration.");
        }

        if (!enabled || !IsAllowedEnvironment(environment.EnvironmentName))
            return Inactive;

        var secret = section["Secret"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException(
                $"'{TestAuthDefaults.SectionName}:Secret' must be configured when TestAuth is enabled.");
        }

        var signingKey = section["SigningKey"];
        if (string.IsNullOrWhiteSpace(signingKey)
            || Encoding.UTF8.GetByteCount(signingKey) < TestAuthDefaults.MinSigningKeyBytes)
        {
            throw new InvalidOperationException(
                $"'{TestAuthDefaults.SectionName}:SigningKey' must be at least {TestAuthDefaults.MinSigningKeyBytes} bytes when TestAuth is enabled.");
        }

        var parentPassword = section["ParentPassword"];
        if (string.IsNullOrWhiteSpace(parentPassword))
            parentPassword = TestAuthDefaults.DefaultParentPassword;

        return new TestAuthOptions(true, secret, signingKey, parentPassword);
    }

    /// <summary>Constant-time check for the <c>X-Test-Auth-Secret</c> header.</summary>
    public bool VerifySecret(string? candidate) =>
        IsActive && FixedTimeEqualsUtf8(Secret, candidate);

    /// <summary>Constant-time check for the test parent login password.</summary>
    public bool VerifyPassword(string? candidate) =>
        IsActive && FixedTimeEqualsUtf8(ParentPassword, candidate);

    private static bool FixedTimeEqualsUtf8(string expected, string? candidate)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(candidate))
            return false;

        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        return CryptographicOperations.FixedTimeEquals(expectedHash, candidateHash);
    }
}
