using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using PocketMoney.Application;
using Xunit;

namespace PocketMoney.Application.Test;

/// <summary>
/// Unit tests for <see cref="LoggingInvitationEmailDispatcher"/> (code review v01.1.0 C5):
/// verifies <c>/login/parent?invite=…</c> URL format, Development-only token output,
/// fail-closed token redaction outside Development, and Railway <c>Client:AllowedOrigins</c>
/// fallback when <c>ClientBaseUrl</c> is still a localhost default.
/// </summary>
public class InvitationEmailDispatcherTests
{
    [Fact]
    public async Task DispatchAsync_in_Development_logs_parent_login_invite_url_with_raw_token()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Development",
            ["ClientBaseUrl"] = "http://localhost:5117/",
        });
        var logger = new CapturingLogger<LoggingInvitationEmailDispatcher>();
        var sut = new LoggingInvitationEmailDispatcher(config, logger);

        await sut.DispatchAsync("partner@example.com", "abc123def456");

        logger.Messages.Should().ContainSingle()
            .Which.Should().Contain("http://localhost:5117/login/parent?invite=abc123def456");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Testing")]
    [InlineData(null)]
    public async Task DispatchAsync_outside_Development_redacts_invitation_token(string? environment)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ClientBaseUrl"] = "https://client-production-ba8c.up.railway.app",
        };
        if (environment is not null)
            settings["ASPNETCORE_ENVIRONMENT"] = environment;

        var config = BuildConfig(settings);
        var logger = new CapturingLogger<LoggingInvitationEmailDispatcher>();
        var sut = new LoggingInvitationEmailDispatcher(config, logger);

        await sut.DispatchAsync("partner@example.com", "secret-raw-token-999");

        var msg = logger.Messages.Should().ContainSingle().Subject;
        msg.Should().Contain("https://client-production-ba8c.up.railway.app/login/parent?invite=***")
            .And.NotContain("secret-raw-token-999", "raw invitation tokens must never be logged outside Development");
    }

    [Fact]
    public async Task DispatchAsync_in_Production_falls_back_to_non_localhost_AllowedOrigins_when_ClientBaseUrl_is_localhost()
    {
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["ClientBaseUrl"] = "https://localhost:7230",
            ["Client:AllowedOrigins:0"] = "https://client-production-ba8c.up.railway.app/",
        });
        var logger = new CapturingLogger<LoggingInvitationEmailDispatcher>();
        var sut = new LoggingInvitationEmailDispatcher(config, logger);

        await sut.DispatchAsync("partner@example.com", "secret-token");

        logger.Messages.Should().ContainSingle()
            .Which.Should().Contain("https://client-production-ba8c.up.railway.app/login/parent?invite=***");
    }

    private static IConfiguration BuildConfig(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
