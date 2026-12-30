using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using PocketMoney.Authentication;
using Xunit;

namespace PocketMoney.Api.Test;

/// <summary>
/// Security and environment-gating integration tests for non-Production Test Auth.
/// Proves that Test Auth fails fast in Production when enabled, is completely absent
/// in Production and unknown environments, and requires secret + password + valid
/// signing key in allowed non-Production environments.
/// </summary>
[Collection("database")]
public class TestAuthSecurityTests
{
    private const string TestSecret = "integration-test-secret-value";
    private const string TestSigningKey = "integration-test-signing-key-must-be-at-least-32-bytes-long";
    private const string TestPassword = "TestPass123!";
    private const string FirebaseProjectId = "pocket-money-aa8ae";

    private readonly DatabaseFixture _fixture;

    public TestAuthSecurityTests(DatabaseFixture fixture) => _fixture = fixture;

    private WebApplicationFactory<Program> CreateFactory(
        string environmentName,
        bool testAuthEnabled,
        string? secret = TestSecret,
        string? signingKey = TestSigningKey)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environmentName);
            // UseSetting injects host configuration BEFORE Program.cs reads builder.Configuration.
            builder.UseSetting("ConnectionStrings:PocketMoney", DatabaseFixture.GetConnectionString());
            builder.UseSetting("Jwt:Key", "test-child-jwt-key-at-least-32-bytes-0123456789");
            builder.UseSetting("Jwt:Issuer", "pocketmoney-api");
            builder.UseSetting("Firebase:ProjectId", FirebaseProjectId);
            builder.UseSetting("TestAuth:Enabled", testAuthEnabled ? "true" : "false");
            builder.UseSetting("TestAuth:Secret", secret ?? string.Empty);
            builder.UseSetting("TestAuth:SigningKey", signingKey ?? string.Empty);
            builder.UseSetting("TestAuth:ParentPassword", TestPassword);
        });
    }

    [Fact]
    public void Production_with_TestAuth_enabled_throws_on_startup()
    {
        Action bootInProdWithTestAuth = () =>
        {
            using var factory = CreateFactory("Production", testAuthEnabled: true);
            _ = factory.CreateClient();
        };

        bootInProdWithTestAuth.Should()
            .Throw<InvalidOperationException>("TestAuth must fail fast if ever enabled in Production")
            .WithMessage("*Production*");
    }

    [Fact]
    public async Task Production_returns_404_for_all_test_endpoints_and_401_for_test_jwt()
    {
        await using var factory = CreateFactory("Production", testAuthEnabled: false);
        using var client = factory.CreateClient();

        // 1. All /api/v1/test/* endpoints must be absent (404).
        foreach (var path in new[]
                 {
                     "/api/v1/test/auth/parent-login",
                     "/api/v1/test/auth/reset-ip-ban",
                     "/api/v1/test/invitations/create",
                     "/api/v1/test/cleanup",
                 })
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(new { email = "a@test.local", password = TestPassword }),
            };
            req.Headers.Add(TestAuthDefaults.SecretHeaderName, TestSecret);

            using var resp = await client.SendAsync(req);
            resp.StatusCode.Should().Be(HttpStatusCode.NotFound,
                $"test endpoint '{path}' must not be mapped in Production");
        }

        // 2. A TestAuth JWT signed with TestSigningKey must be rejected on protected routes.
        var forged = TestParentTokenIssuer.Issue(
            email: "attacker@test.local",
            firebaseProjectId: FirebaseProjectId,
            signingKey: TestSigningKey);

        using var apiReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/household");
        apiReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", forged.IdToken);

        using var apiResp = await client.SendAsync(apiReq);
        apiResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "Production must validate parent tokens strictly against Google JWKS");
    }

    [Fact]
    public async Task Unknown_environment_fails_closed_even_when_TestAuth_is_enabled()
    {
        await using var factory = CreateFactory("CustomProd", testAuthEnabled: true);
        using var client = factory.CreateClient();

        using var loginReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/test/auth/parent-login")
        {
            Content = JsonContent.Create(new { email = "user@test.local", password = TestPassword }),
        };
        loginReq.Headers.Add(TestAuthDefaults.SecretHeaderName, TestSecret);

        using var loginResp = await client.SendAsync(loginReq);
        loginResp.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "unlisted environments must fail closed and never map test auth endpoints");

        var token = TestParentTokenIssuer.Issue("user@test.local", FirebaseProjectId, TestSigningKey);
        using var hhReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/household");
        hhReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.IdToken);

        using var hhResp = await client.SendAsync(hhReq);
        hhResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "unlisted environments must not register the TestFirebase JWT handler");
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Test")]
    [InlineData("Testing")]
    [InlineData("Staging")]
    public async Task Allowed_non_prod_environment_enforces_secret_password_and_issues_valid_jwt(string envName)
    {
        await using var factory = CreateFactory(envName, testAuthEnabled: true);
        using var client = factory.CreateClient();
        var email = $"sec-{envName.ToLowerInvariant()}-{Guid.NewGuid():N}@test.local";

        // 1. Missing secret → 401
        using (var noSecretResp = await client.PostAsJsonAsync(
                   "/api/v1/test/auth/parent-login",
                   new { email, password = TestPassword }))
        {
            noSecretResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // 2. Wrong secret → 401
        using (var badSecretReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/test/auth/parent-login")
               {
                   Content = JsonContent.Create(new { email, password = TestPassword }),
               })
        {
            badSecretReq.Headers.Add(TestAuthDefaults.SecretHeaderName, "wrong-secret");
            using var badSecretResp = await client.SendAsync(badSecretReq);
            badSecretResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // 3. Valid secret + wrong password → 401 with auth/invalid-credential
        using (var badPwdReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/test/auth/parent-login")
               {
                   Content = JsonContent.Create(new { email, password = "WrongPassword!" }),
               })
        {
            badPwdReq.Headers.Add(TestAuthDefaults.SecretHeaderName, TestSecret);
            using var badPwdResp = await client.SendAsync(badPwdReq);
            badPwdResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            var body = await badPwdResp.Content.ReadAsStringAsync();
            body.Should().Contain("auth/invalid-credential");
        }

        // 4. Valid secret + valid password → 200 with JWT accepted by GET /api/v1/household
        string idToken;
        using (var okReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/test/auth/parent-login")
               {
                   Content = JsonContent.Create(new { email, password = TestPassword }),
               })
        {
            okReq.Headers.Add(TestAuthDefaults.SecretHeaderName, TestSecret);
            using var okResp = await client.SendAsync(okReq);
            okResp.StatusCode.Should().Be(HttpStatusCode.OK);

            using var doc = JsonDocument.Parse(await okResp.Content.ReadAsStringAsync());
            idToken = doc.RootElement.GetProperty("idToken").GetString()!;
            idToken.Should().NotBeNullOrWhiteSpace();
        }

        using (var hhReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/household"))
        {
            hhReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);
            using var hhResp = await client.SendAsync(hhReq);
            hhResp.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // 5. JWT signed with a different key → 401
        var wrongKeyToken = TestParentTokenIssuer.Issue(
            email, FirebaseProjectId, "different-signing-key-that-must-be-rejected-0123456789");
        using (var forgedReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/household"))
        {
            forgedReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", wrongKeyToken.IdToken);
            using var forgedResp = await client.SendAsync(forgedReq);
            forgedResp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // 6. Cleanup removes the test household cleanly
        using var cleanupReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/test/cleanup")
        {
            Content = JsonContent.Create(new { email }),
        };
        cleanupReq.Headers.Add(TestAuthDefaults.SecretHeaderName, TestSecret);
        using var cleanupResp = await client.SendAsync(cleanupReq);
        cleanupResp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Unverified_test_parent_matching_pending_invitation_is_rejected_with_403()
    {
        await using var factory = CreateFactory("Testing", testAuthEnabled: true);
        using var client = factory.CreateClient();

        var ownerEmail = $"owner-{Guid.NewGuid():N}@test.local";
        var unverifiedEmail = $"unverified+{Guid.NewGuid():N}@test.local";

        // Owner logs in and auto-registers household.
        var ownerToken = await LoginTestParentAsync(client, ownerEmail);
        using (var ownerHh = new HttpRequestMessage(HttpMethod.Get, "/api/v1/household"))
        {
            ownerHh.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            (await client.SendAsync(ownerHh)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Owner invites unverifiedEmail.
        using (var invReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/household/invitations")
               {
                   Content = JsonContent.Create(new { email = unverifiedEmail }),
               })
        {
            invReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            (await client.SendAsync(invReq)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Unverified invitee logs in via TestAuth (unverified+ prefix sets email_verified=false).
        var inviteeToken = await LoginTestParentAsync(client, unverifiedEmail);
        using (var joinReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/household"))
        {
            joinReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", inviteeToken);
            using var joinResp = await client.SendAsync(joinReq);
            joinResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await joinResp.Content.ReadAsStringAsync()).Should().Contain("email_not_verified");
        }
    }

    [Fact]
    public async Task SignalR_ledger_hub_accepts_access_token_query_parameter_without_Authorization_header()
    {
        await using var factory = CreateFactory("Testing", testAuthEnabled: true);
        using var client = factory.CreateClient();

        var parentToken = await LoginTestParentAsync(client, $"hub-{Guid.NewGuid():N}@test.local");

        // M1: Browser WebSocket handshakes pass ?access_token=... with no Authorization header.
        using var unauthNegotiate = await client.PostAsync("/hubs/ledger/negotiate?negotiateVersion=1", content: null);
        unauthNegotiate.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var authNegotiate = await client.PostAsync(
            $"/hubs/ledger/negotiate?negotiateVersion=1&access_token={Uri.EscapeDataString(parentToken)}",
            content: null);
        authNegotiate.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<string> LoginTestParentAsync(HttpClient client, string email)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/test/auth/parent-login")
        {
            Content = JsonContent.Create(new { email, password = TestPassword }),
        };
        req.Headers.Add(TestAuthDefaults.SecretHeaderName, TestSecret);

        using var resp = await client.SendAsync(req);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("idToken").GetString()!;
    }
}
