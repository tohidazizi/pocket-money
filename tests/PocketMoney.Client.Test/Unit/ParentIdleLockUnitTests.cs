using System.Net;
using System.Text;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;
using PocketMoney.Application.Model.Children;
using PocketMoney.Client.Components;
using PocketMoney.Client.Services;
using PocketMoney.Global;
using Xunit;

namespace PocketMoney.Client.Test.Unit;

/// <summary>
/// bUnit unit and component tests for the C3 parent idle-lock fix:
/// <see cref="ApiEndpoints"/> timeout override, <see cref="InactivityTimerService"/>,
/// <see cref="AppState"/> lock/persistence lifecycle, and <see cref="ParentIdleUnlock"/>.
/// </summary>
public class ParentIdleLockUnitTests
{
    [Fact]
    public async Task ApiEndpoints_loads_parentIdleTimeoutSeconds_override_and_defaults_to_5_minutes()
    {
        using var overrideHttp = new HttpClient(new StubHttpHandler(_ =>
            JsonResponse(HttpStatusCode.OK, """{"apiBase":"https://api.example.test/","parentIdleTimeoutSeconds":3}""")))
        {
            BaseAddress = new Uri("https://client.example.test/"),
        };

        var configured = await ApiEndpoints.LoadAsync(overrideHttp);
        configured.BaseUrl.Should().Be("https://api.example.test");
        configured.ParentIdleTimeoutMs.Should().Be(3_000);

        using var defaultHttp = new HttpClient(new StubHttpHandler(_ =>
            JsonResponse(HttpStatusCode.OK, """{"apiBase":"https://api.example.test"}""")))
        {
            BaseAddress = new Uri("https://client.example.test/"),
        };

        var defaulted = await ApiEndpoints.LoadAsync(defaultHttp);
        defaulted.ParentIdleTimeoutMs.Should().Be(Constants.ParentInactivityLockMs);
    }

    [Fact]
    public async Task Client_DI_registrations_validate_on_build_without_errors()
    {
        await using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var services = new ServiceCollection();
        var http = new HttpClient { BaseAddress = new Uri("http://localhost:5117/") };
        var endpoints = new ApiEndpoints();

        // Mirror PocketMoney.Client/Program.cs registrations with ValidateOnBuild enabled.
        services.AddLogging();
        services.AddSingleton(ctx.JSInterop.JSRuntime);
        services.AddSingleton(ctx.Services.GetRequiredService<NavigationManager>());
        services.AddScoped(_ => http);
        services.AddSingleton(endpoints);
        services.AddScoped(_ => new PocketMoneyApiClient(http, endpoints));
        services.AddScoped<SessionStore>();
        services.AddScoped<ChildrenHistoryStore>();
        services.AddScoped<FirebaseAuthService>();
        services.AddScoped<AppState>();
        services.AddScoped<InactivityTimerService>();
        services.AddScoped<LedgerHubService>();
        services.AddMudServices();

        Func<Task> build = async () =>
        {
            await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true,
            });
            await using var scope = provider.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<AppState>().Should().NotBeNull();
            scope.ServiceProvider.GetRequiredService<InactivityTimerService>().Should().NotBeNull();
        };

        await build.Should().NotThrowAsync("every client service must have an unambiguous DI constructor");
    }

    [Fact]
    public async Task Timer_fires_timeout_and_StopAsync_cancels_activity_tracking()
    {
        await using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        await using var timer = new InactivityTimerService(
            ctx.JSInterop.JSRuntime, new ApiEndpoints(ApiEndpoints.DefaultBase, parentIdleTimeoutMs: 50));
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        timer.OnInactivityTimeout += () => fired.TrySetResult();

        await timer.StartAsync();
        timer.IsRunning.Should().BeTrue();
        ctx.JSInterop.Invocations.Should().Contain(i => i.Identifier == "pmInterop.startActivityTracking");

        var completed = await Task.WhenAny(fired.Task, Task.Delay(TimeSpan.FromSeconds(2)));
        completed.Should().BeSameAs(fired.Task, "the inactivity timer must fire once the timeout elapses");

        await timer.StopAsync();
        timer.IsRunning.Should().BeFalse();
        ctx.JSInterop.Invocations.Should().Contain(i => i.Identifier == "pmInterop.stopActivityTracking");

        // Stray activity callback after StopAsync must not resurrect the timer.
        var secondFired = false;
        timer.OnInactivityTimeout += () => secondFired = true;
        timer.OnUserActivity();
        await Task.Delay(120);
        secondFired.Should().BeFalse("user activity after StopAsync must not re-arm a stopped timer");
    }

    [Fact]
    public async Task User_activity_resets_countdown()
    {
        await using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;

        await using var timer = new InactivityTimerService(
            ctx.JSInterop.JSRuntime, new ApiEndpoints(ApiEndpoints.DefaultBase, parentIdleTimeoutMs: 120));
        var fired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        timer.OnInactivityTimeout += () => fired.TrySetResult();

        await timer.StartAsync();

        // Keep nudging activity past the original 120 ms deadline.
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(45);
            timer.OnUserActivity();
        }
        fired.Task.IsCompleted.Should().BeFalse("activity events must reset the inactivity deadline");

        // Now go idle and let it fire.
        var completed = await Task.WhenAny(fired.Task, Task.Delay(TimeSpan.FromSeconds(2)));
        completed.Should().BeSameAs(fired.Task);
    }

    [Fact]
    public async Task AppState_locks_parent_on_timeout_and_persists_flag()
    {
        using var harness = new ClientHarness(timeoutMs: 60) { FirebaseToken = "firebase-jwt" };

        var lockedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.State.StateChanged += () =>
        {
            if (harness.State.IsParentLocked)
                lockedTcs.TrySetResult();
        };

        await harness.State.ParentLoginSucceededAsync();
        harness.State.Current.Should().Be(AppState.SessionKind.Parent);
        harness.State.IsParentLocked.Should().BeFalse();
        harness.Timer.IsRunning.Should().BeTrue();
        // L7: pm_session stores only the parent role marker, never the raw Firebase JWT.
        harness.Storage["pm_session"].Should().NotContain("firebase-jwt");

        var completed = await Task.WhenAny(lockedTcs.Task, Task.Delay(TimeSpan.FromSeconds(2)));
        completed.Should().BeSameAs(lockedTcs.Task, "inactivity timeout must lock an active parent session");

        harness.State.IsParentLocked.Should().BeTrue();
        harness.Storage.Should().Contain(SessionStore.ParentLockedKey, "true");
    }

    [Fact]
    public async Task RestoreSessionAsync_preserves_parent_lock_and_scrubs_stale_flag_without_parent_session()
    {
        // 1. Active parent session + persisted lock -> restored locked (navigating to / cannot bypass).
        using (var parentHarness = new ClientHarness { FirebaseToken = "firebase-jwt" })
        {
            parentHarness.Storage["pm_session"] = JsonSerializer.Serialize(
                new SessionStore.Session(SessionStore.Session.RoleParent, "firebase-jwt"));
            parentHarness.Storage[SessionStore.ParentLockedKey] = "true";

            await parentHarness.State.RestoreSessionAsync();

            parentHarness.State.Current.Should().Be(AppState.SessionKind.Parent);
            parentHarness.State.IsParentLocked.Should().BeTrue("a persisted lock must survive navigation to /");
            parentHarness.Timer.IsRunning.Should().BeTrue();

            // Fresh credential sign-in clears the persisted lock.
            await parentHarness.State.ParentLoginSucceededAsync();
            parentHarness.State.IsParentLocked.Should().BeFalse();
            parentHarness.Storage.Should().NotContainKey(SessionStore.ParentLockedKey);
        }

        // 2. Stale lock flag with NO session -> scrubbed, unlocked, timer stopped.
        using (var anonHarness = new ClientHarness { FirebaseToken = null })
        {
            anonHarness.Storage[SessionStore.ParentLockedKey] = "true";

            await anonHarness.State.RestoreSessionAsync();

            anonHarness.State.Current.Should().Be(AppState.SessionKind.None);
            anonHarness.State.IsParentLocked.Should().BeFalse();
            anonHarness.Storage.Should().NotContainKey(SessionStore.ParentLockedKey);
            anonHarness.Timer.IsRunning.Should().BeFalse();
        }
    }

    [Fact]
    public async Task EnsureRestoredAsync_restores_parent_and_child_sessions_once_for_reloaded_routes()
    {
        using (var parentHarness = new ClientHarness { FirebaseToken = "firebase-jwt" })
        {
            parentHarness.Storage["pm_session"] = JsonSerializer.Serialize(
                new SessionStore.Session(SessionStore.Session.RoleParent, "firebase-jwt"));

            await parentHarness.State.EnsureRestoredAsync();
            parentHarness.State.Current.Should().Be(AppState.SessionKind.Parent);

            // Second call is a no-op even if localStorage changes underneath.
            parentHarness.Storage.Remove("pm_session");
            await parentHarness.State.EnsureRestoredAsync();
            parentHarness.State.Current.Should().Be(AppState.SessionKind.Parent);
        }

        using (var childHarness = new ClientHarness())
        {
            childHarness.Storage["pm_session"] = JsonSerializer.Serialize(
                new SessionStore.Session(SessionStore.Session.RoleChild, "child-jwt"));

            await childHarness.State.EnsureRestoredAsync();
            childHarness.State.Current.Should().Be(AppState.SessionKind.Child);
            childHarness.State.ChildToken.Should().Be("child-jwt");
        }
    }

    [Fact]
    public async Task Logout_and_child_login_stop_timer_and_clear_lock()
    {
        using var harness = new ClientHarness { FirebaseToken = "firebase-jwt" };
        await harness.State.ParentLoginSucceededAsync();
        await harness.State.LockParentAsync();

        harness.State.IsParentLocked.Should().BeTrue();
        harness.Timer.IsRunning.Should().BeTrue();

        await harness.State.LogoutAsync();

        harness.State.Current.Should().Be(AppState.SessionKind.None);
        harness.State.IsParentLocked.Should().BeFalse();
        harness.Timer.IsRunning.Should().BeFalse();
        harness.Storage.Should().NotContainKey(SessionStore.ParentLockedKey);
        harness.Storage.Should().NotContainKey("pm_session");

        // Start a parent session again, then switch to child login.
        await harness.State.ParentLoginSucceededAsync();
        await harness.State.LockParentAsync();

        var childLogin = new ChildLoginResponse(
            "child-jwt",
            DateTimeOffset.UtcNow.AddDays(365),
            new ChildSummaryDto(Guid.NewGuid(), "MJ74K", "Mia"));
        await harness.State.ChildLoginSucceededAsync(childLogin);

        harness.State.Current.Should().Be(AppState.SessionKind.Child);
        harness.State.IsParentLocked.Should().BeFalse();
        harness.Timer.IsRunning.Should().BeFalse("child sessions must never run the parent idle timer");
        harness.Storage.Should().NotContainKey(SessionStore.ParentLockedKey);
    }

    [Fact]
    public async Task ParentIdleUnlock_component_verifies_pin_and_supports_sign_out_escape_hatch()
    {
        var expectedPin = "2580";
        using var harness = new ClientHarness
        {
            FirebaseToken = "firebase-jwt",
            ApiHandler = async req =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/parents/me/pin/verify"))
                {
                    var body = await req.Content!.ReadAsStringAsync();
                    using var doc = JsonDocument.Parse(body);
                    var candidate = doc.RootElement.GetProperty("pin").GetString();
                    return candidate == expectedPin
                        ? JsonResponse(HttpStatusCode.OK, "{}")
                        : JsonResponse(HttpStatusCode.Unauthorized,
                            """{"status":401,"title":"Invalid credentials","detail":"Wrong Parent PIN.","code":"invalid_credentials"}""");
                }
                return JsonResponse(HttpStatusCode.NotFound, "{}");
            },
        };

        await harness.State.ParentLoginSucceededAsync();
        await harness.State.LockParentAsync();

        var cut = harness.Context.Render<ParentIdleUnlock>();
        cut.Markup.Should().Contain("Parent Locked");

        // 1. Wrong PIN -> shows error, stays locked.
        EnterPin(cut, "0000");
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Wrong PIN. Try again."));
        harness.State.IsParentLocked.Should().BeTrue();

        // 2. Correct PIN -> unlocks and clears persisted flag.
        EnterPin(cut, expectedPin);
        cut.WaitForAssertion(() => harness.State.IsParentLocked.Should().BeFalse());
        harness.Storage.Should().NotContainKey(SessionStore.ParentLockedKey);

        // 3. Re-lock and click "Sign out" escape hatch (for forgotten/unset PIN).
        await harness.State.LockParentAsync();
        var nav = harness.Context.Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/parent");

        var signOutBtn = cut.FindAll("button").Single(b => b.TextContent.Contains("Sign out"));
        signOutBtn.Click();

        cut.WaitForAssertion(() =>
        {
            harness.State.Current.Should().Be(AppState.SessionKind.None);
            harness.State.IsParentLocked.Should().BeFalse();
            nav.ToBaseRelativePath(nav.Uri).Should().BeEmpty();
        });
        harness.Storage.Should().NotContainKey(SessionStore.ParentLockedKey);
    }

    [Fact]
    public async Task ParentIdleUnlock_surfaces_PinNotSet_and_Locked_errors_from_verify_endpoint()
    {
        var responseCode = "parent_pin_not_set";
        using var harness = new ClientHarness
        {
            FirebaseToken = "firebase-jwt",
            ApiHandler = _ => Task.FromResult(responseCode == "parent_pin_not_set"
                ? JsonResponse(HttpStatusCode.Conflict,
                    """{"status":409,"title":"Conflict","detail":"No Parent PIN is configured yet. Sign out and sign back in to set one.","code":"parent_pin_not_set"}""")
                : JsonResponse((HttpStatusCode)423,
                    """{"status":423,"title":"Too many attempts","detail":"Too many wrong Parent PIN attempts. Wait a few minutes or sign out.","code":"parent_pin_locked"}""")),
        };

        await harness.State.ParentLoginSucceededAsync();
        await harness.State.LockParentAsync();

        var cut = harness.Context.Render<ParentIdleUnlock>();

        EnterPin(cut, "1234");
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("No Parent PIN is configured yet"));
        harness.State.IsParentLocked.Should().BeTrue();

        responseCode = "parent_pin_locked";
        EnterPin(cut, "1234");
        cut.WaitForAssertion(() => cut.Markup.Should().Contain("Too many wrong Parent PIN attempts"));
        harness.State.IsParentLocked.Should().BeTrue();
    }

    [Fact]
    public void AcceptInvitation_page_forwards_token_query_to_parent_login_when_signed_out()
    {
        using var harness = new ClientHarness();
        var nav = harness.Context.Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("/invitations/accept?token=tok_abc123");

        harness.Context.Render<PocketMoney.Client.Pages.AcceptInvitation>();

        harness.State.PendingInviteToken.Should().Be("tok_abc123");
        nav.ToBaseRelativePath(nav.Uri).Should().Be("login/parent?invite=tok_abc123");
    }

    private static void EnterPin(IRenderedComponent<ParentIdleUnlock> cut, string pin)
    {
        foreach (var ch in pin)
        {
            var digitBtn = cut.FindAll(".pm-pinpad button").Single(b => b.TextContent.Trim() == ch.ToString());
            digitBtn.Click();
        }
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> syncHandler)
            : this(req => Task.FromResult(syncHandler(req)))
        {
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request);
    }

    /// <summary>
    /// Self-contained bUnit test harness backing <c>pmInterop</c> localStorage
    /// and <c>pmFirebase</c> calls with an in-memory dictionary.
    /// </summary>
    private sealed class ClientHarness : IDisposable
    {
        public BunitContext Context { get; } = new();
        public Dictionary<string, string> Storage { get; } = new();
        public string? FirebaseToken { get; set; }
        public Func<HttpRequestMessage, Task<HttpResponseMessage>> ApiHandler { get; set; } =
            _ => Task.FromResult(JsonResponse(HttpStatusCode.OK, "{}"));

        public SessionStore Sessions { get; }
        public FirebaseAuthService Firebase { get; }
        public InactivityTimerService Timer { get; }
        public AppState State { get; }

        public ClientHarness(int timeoutMs = 300_000)
        {
            Context.JSInterop.Mode = JSRuntimeMode.Loose;

            // Simulated localStorage + Firebase bridge via bUnit JSInterop handlers.
            Context.JSInterop.Setup<string?>("pmInterop.getItem", _ => true)
                .SetResult((string?)null);

            var js = new SimulatedJsRuntime(Storage, () => FirebaseToken, Context.JSInterop.JSRuntime);
            var endpoints = new ApiEndpoints("https://api.example.test", timeoutMs);
            var http = new HttpClient(new StubHttpHandler(req => ApiHandler(req)))
            {
                BaseAddress = new Uri("https://api.example.test"),
            };

            Sessions = new SessionStore(js, NullLogger<SessionStore>.Instance);
            Firebase = new FirebaseAuthService(js);
            Timer = new InactivityTimerService(js, endpoints);
            State = new AppState(Sessions, Firebase, Timer);

            Context.Services.AddMudServices();
            Context.Services.AddSingleton(endpoints);
            Context.Services.AddSingleton(Sessions);
            Context.Services.AddSingleton(Firebase);
            Context.Services.AddSingleton(Timer);
            Context.Services.AddSingleton(State);
            Context.Services.AddSingleton(new PocketMoneyApiClient(http, endpoints));
        }

        public void Dispose()
        {
            State.Dispose();
            Timer.DisposeAsync().AsTask().GetAwaiter().GetResult();
            Context.Dispose();
        }
    }

#pragma warning disable BL0016 // Test double delegates unmocked calls directly to bUnit's JSInterop
    private sealed class SimulatedJsRuntime(
        Dictionary<string, string> storage,
        Func<string?> tokenProvider,
        Microsoft.JSInterop.IJSRuntime fallback) : Microsoft.JSInterop.IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            switch (identifier)
            {
                case "pmInterop.getItem" when args is [string getKey]:
                    storage.TryGetValue(getKey, out var val);
                    return ValueTask.FromResult((TValue)(object?)val!);

                case "pmInterop.setItem" when args is [string setKey, string setVal]:
                    storage[setKey] = setVal;
                    return ValueTask.FromResult(default(TValue)!);

                case "pmInterop.removeItem" when args is [string remKey]:
                    storage.Remove(remKey);
                    return ValueTask.FromResult(default(TValue)!);

                case "pmFirebase.getIdToken":
                    return ValueTask.FromResult((TValue)(object?)tokenProvider()!);

                case "pmFirebase.signOut":
                    return ValueTask.FromResult(default(TValue)!);

                default:
                    return fallback.InvokeAsync<TValue>(identifier, cancellationToken, args);
            }
        }
    }
#pragma warning restore BL0016
}
