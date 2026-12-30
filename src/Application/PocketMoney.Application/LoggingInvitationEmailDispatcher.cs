using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PocketMoney.Application.Contract;

namespace PocketMoney.Application;

/// <summary>
/// V1 invitation dispatch: logs the accept URL instead of sending email.
/// SDS §5 mandates SendGrid; that implementation plugs into
/// <see cref="IInvitationEmailDispatcher"/> when a SendGrid key is
/// provisioned (SDS §1.4).
///
/// C5 (code review v01.1.0):
/// - Generates <c>{ClientBaseUrl}/login/parent?invite={token}</c>, matching
///   the client's invitation sign-in flow (and paired with the client's
///   <c>/invitations/accept</c> forwarding route).
/// - Logs the raw one-time token ONLY when the host environment is
///   <c>Development</c>; all other environments (Production, Staging, Test,
///   or unspecified) fail closed and redact the token as <c>***</c>.
/// - Falls back to the first non-localhost <c>Client:AllowedOrigins</c> entry
///   outside Development when <c>ClientBaseUrl</c> is unset or still points to
///   a localhost default (e.g. Railway Production).
/// </summary>
public sealed class LoggingInvitationEmailDispatcher(
    IConfiguration configuration,
    ILogger<LoggingInvitationEmailDispatcher> logger) : IInvitationEmailDispatcher
{
    public Task DispatchAsync(string invitedEmail, string token, CancellationToken ct = default)
    {
        var isDevelopment = IsDevelopmentEnvironment(configuration);
        var baseUrl = ResolveClientBaseUrl(configuration, isDevelopment);
        var displayedToken = isDevelopment ? Uri.EscapeDataString(token) : "***";
        var acceptUrl = $"{baseUrl}/login/parent?invite={displayedToken}";

        logger.LogInformation(
            "Invitation for {Email} created — SendGrid not wired in V1-dev; accept link: {AcceptUrl}",
            invitedEmail, acceptUrl);

        return Task.CompletedTask;
    }

    internal static bool IsDevelopmentEnvironment(IConfiguration configuration)
    {
        var env = configuration["ASPNETCORE_ENVIRONMENT"] ?? configuration["DOTNET_ENVIRONMENT"];
        return string.Equals(env?.Trim(), "Development", StringComparison.OrdinalIgnoreCase);
    }

    internal static string ResolveClientBaseUrl(IConfiguration configuration, bool isDevelopment)
    {
        var configured = configuration["ClientBaseUrl"]?.Trim();

        if (!isDevelopment && (string.IsNullOrWhiteSpace(configured) || IsLocalhostOrigin(configured)))
        {
            var nonLocalOrigin = configuration
                .GetSection("Client:AllowedOrigins")
                .GetChildren()
                .Select(c => c.Value?.Trim())
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v) && !IsLocalhostOrigin(v));

            if (!string.IsNullOrWhiteSpace(nonLocalOrigin))
                return nonLocalOrigin.TrimEnd('/');
        }

        var resolved = !string.IsNullOrWhiteSpace(configured)
            ? configured
            : "https://pocketmoney.app";

        return resolved.TrimEnd('/');
    }

    internal static bool IsLocalhostOrigin(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        return string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(uri.Host, "::1", StringComparison.Ordinal);
    }
}
