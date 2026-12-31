using Microsoft.EntityFrameworkCore;
using PocketMoney.Persistence.Data;
using Testcontainers.PostgreSql;
using Xunit;

namespace PocketMoney.Api.Test;

/// <summary>
/// Shared fixture: spins up an ephemeral <c>postgres:18</c> container via
/// <c>Testcontainers.PostgreSQL</c> (matching local Aspire and Railway production)
/// and applies EF Core migrations once per test run.
///
/// Works identically locally (Windows, WSL, macOS) and in GitHub Actions CI
/// without relying on a pre-existing database on port 5432 or touching Aspire's
/// local dev volume. Set <c>POCKETMONEY_TEST_CONNECTION</c> to point at an
/// explicit external PostgreSQL instance if desired.
/// </summary>
public sealed class DatabaseFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        var externalConnection = Environment.GetEnvironmentVariable("POCKETMONEY_TEST_CONNECTION");
        if (!string.IsNullOrWhiteSpace(externalConnection))
        {
            ConnectionString = externalConnection;
        }
        else
        {
            _container = new PostgreSqlBuilder("postgres:18")
                .WithDatabase("pocketmoney_test")
                .WithUsername("postgres")
                .WithPassword("postgres")
                .Build();

            await _container.StartAsync();
            ConnectionString = _container.GetConnectionString();
        }

        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    public PocketMoneyDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<PocketMoneyDbContext>()
            .UseNpgsql(ConnectionString).UseSnakeCaseNamingConvention().Options);
}
