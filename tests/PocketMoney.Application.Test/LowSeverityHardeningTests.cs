using System.IdentityModel.Tokens.Jwt;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PocketMoney.Application;
using PocketMoney.Authentication;
using PocketMoney.Domain.Entities;
using PocketMoney.Global;
using PocketMoney.Persistence.Data;
using Xunit;

namespace PocketMoney.Application.Test;

/// <summary>
/// Unit tests covering low-severity hardening items (L1, L5, L6, L10) and
/// SignalR query-token extraction (M1).
/// </summary>
public class LowSeverityHardeningTests
{
    [Fact]
    public void L1_TimelineCursor_Decode_normalizes_non_utc_offset_to_utc()
    {
        var id = Guid.NewGuid();
        var nonUtc = new DateTimeOffset(2026, 12, 30, 15, 30, 0, TimeSpan.FromHours(3));
        var encoded = TimelineCursor.Encode(nonUtc, id);

        var decoded = TimelineCursor.Decode(encoded);

        decoded.Should().NotBeNull();
        decoded!.Value.Id.Should().Be(id);
        decoded.Value.CreatedAt.Offset.Should().Be(TimeSpan.Zero, "Npgsql requires UTC DateTimeOffset parameters");
        decoded.Value.CreatedAt.Should().Be(new DateTimeOffset(2026, 12, 30, 12, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public void L5_Transaction_Creator_FK_uses_Restrict_and_model_has_no_pending_migration_changes()
    {
        var options = new DbContextOptionsBuilder<PocketMoneyDbContext>()
            .UseNpgsql("Host=localhost;Database=pocketmoney_model_check;Username=postgres;Password=postgres")
            .UseSnakeCaseNamingConvention()
            .Options;

        using var db = new PocketMoneyDbContext(options);

        db.Database.HasPendingModelChanges().Should().BeFalse(
            "M002 migration and PocketMoneyDbContextModelSnapshot must stay in exact sync with entity configurations");

        var txEntity = db.Model.FindEntityType(typeof(Transaction))!;
        var creatorFk = txEntity.GetForeignKeys()
            .Should().ContainSingle(fk => fk.GetConstraintName() == "fk_transactions_parents_creator_id")
            .Subject;

        creatorFk.DeleteBehavior.Should().Be(DeleteBehavior.Restrict,
            "removing a parent individually must never cascade-delete append-only ledger rows");
    }

    [Fact]
    public void L6_ChildJwtTokenIssuer_and_AuditService_use_injected_TimeProvider()
    {
        var frozenNow = new DateTimeOffset(2026, 5, 1, 9, 15, 0, TimeSpan.Zero);
        var fakeTime = new FixedTimeProvider(frozenNow);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Key"] = "0123456789abcdef0123456789abcdef",
                ["Jwt:Issuer"] = "pocketmoney-test",
            })
            .Build();

        var issuer = new ChildJwtTokenIssuer(config, fakeTime);
        var issued = issuer.Issue(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        issued.ExpiresAt.Should().Be(frozenNow.AddDays(Constants.Child.TokenLifetimeDays));

        var parsed = new JwtSecurityTokenHandler().ReadJwtToken(issued.Token);
        parsed.ValidFrom.Should().Be(frozenNow.UtcDateTime);

        var options = new DbContextOptionsBuilder<PocketMoneyDbContext>()
            .UseNpgsql("Host=localhost;Database=pocketmoney_audit_check;Username=postgres;Password=postgres")
            .UseSnakeCaseNamingConvention()
            .Options;

        using var db = new PocketMoneyDbContext(options);
        var audit = new AuditService(db, fakeTime);
        audit.Log(Guid.NewGuid(), "parent-1", ActorType.Parent, AuditEventType.HouseholdSettingsUpdated);

        var staged = db.ChangeTracker.Entries<AuditLog>().Should().ContainSingle().Which.Entity;
        staged.CreatedAt.Should().Be(frozenNow);
    }

    [Fact]
    public void L10_SanitizeReason_preserves_plain_symbols_and_whitelisted_emoji_while_stripping_bidi_C1_and_bad_emoji()
    {
        var input = "Task ✓ ⬅ ⌘\u0085\u202E\u2066 done 😀❤️⭐⏰ \u2705\U0001F47F";

        var sanitized = InputValidation.SanitizeReason(input);

        // Plain symbols ✓ (U+2713), ⬅ (U+2B05), ⌘ (U+2318) and whitelisted emoji survive;
        // C1 control U+0085, bidi RLO U+202E, bidi LRI U+2066, ✅ (U+2705), and 👿 (U+1F47F) are stripped.
        sanitized.Should().Be("Task ✓ ⬅ ⌘ done 😀❤⭐⏰");
    }

    [Fact]
    public async Task M1_JwtBearerChallenge_OnMessageReceived_extracts_access_token_only_for_hub_paths()
    {
        var events = JwtBearerChallenge.ProblemDetailsEvents();
        var scheme = new AuthenticationScheme("Child", "Child", typeof(JwtBearerHandler));
        var options = new JwtBearerOptions();

        var hubHttp = new DefaultHttpContext();
        hubHttp.Request.Path = "/hubs/ledger";
        hubHttp.Request.QueryString = new QueryString("?access_token=jwt-from-query");

        var hubCtx = new MessageReceivedContext(hubHttp, scheme, options);
        await events.OnMessageReceived(hubCtx);
        hubCtx.Token.Should().Be("jwt-from-query");

        var apiHttp = new DefaultHttpContext();
        apiHttp.Request.Path = "/api/v1/household";
        apiHttp.Request.QueryString = new QueryString("?access_token=must-ignore");

        var apiCtx = new MessageReceivedContext(apiHttp, scheme, options);
        await events.OnMessageReceived(apiCtx);
        apiCtx.Token.Should().BeNull("REST endpoints must not authenticate from query strings");
    }

    private sealed class FixedTimeProvider(DateTimeOffset fixedUtcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => fixedUtcNow;
    }
}
