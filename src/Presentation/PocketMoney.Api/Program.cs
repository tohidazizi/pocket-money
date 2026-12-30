using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using PocketMoney.Api;
using PocketMoney.Api.Endpoints;
using PocketMoney.Api.Hubs;
using PocketMoney.Application;
using PocketMoney.Application.Contract;
using PocketMoney.Authentication;
using PocketMoney.Persistence;
using PocketMoney.Persistence.Data;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Sinks.OpenTelemetry;

var builder = WebApplication.CreateBuilder(args);

// --- Aspire ServiceDefaults (OpenTelemetry, health checks, resilience, discovery) ---
// L11: Serilog owns the log pipeline and exports OTLP logs directly below, so skip
// registering a redundant OpenTelemetryLoggerProvider on Microsoft.Extensions.Logging.
builder.AddServiceDefaults(includeOpenTelemetryLoggerProvider: false);

// --- Logging (SDS §1.5: Serilog + conditional Aspire OTLP export) ---
builder.Host.UseSerilog((ctx, cfg) =>
{
    cfg.ReadFrom.Configuration(ctx.Configuration)
        .Enrich.FromLogContext()
        .WriteTo.Console();

    var otlpEndpoint = ctx.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
    if (!string.IsNullOrWhiteSpace(otlpEndpoint))
    {
        cfg.WriteTo.OpenTelemetry(options =>
        {
            options.Endpoint = otlpEndpoint;
            options.Protocol = string.Equals(
                ctx.Configuration["OTEL_EXPORTER_OTLP_PROTOCOL"],
                "http/protobuf",
                StringComparison.OrdinalIgnoreCase)
                ? OtlpProtocol.HttpProtobuf
                : OtlpProtocol.Grpc;

            var headers = ctx.Configuration["OTEL_EXPORTER_OTLP_HEADERS"];
            if (!string.IsNullOrWhiteSpace(headers))
            {
                foreach (var pair in headers.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = pair.Split('=', 2);
                    if (parts.Length == 2)
                    {
                        // L11: OTLP environment variable header values may be percent-encoded.
                        options.Headers[parts[0].Trim()] = Uri.UnescapeDataString(parts[1].Trim());
                    }
                }
            }

            var serviceName = ctx.Configuration["OTEL_SERVICE_NAME"];
            if (!string.IsNullOrWhiteSpace(serviceName))
            {
                options.ResourceAttributes["service.name"] = serviceName;
            }
        });
    }
});

// --- Persistence (SDS §1.3 Infrastructure) ---
builder.Services.AddPocketMoneyPersistence(builder.Configuration);
builder.EnrichNpgsqlDbContext<PocketMoneyDbContext>(settings =>
{
    // Preserve explicit BeginTransactionAsync calls in Application & TestAuth endpoints.
    settings.DisableRetry = true;
});

// --- Application services ---
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<IChildTokenIssuer, ChildJwtTokenIssuer>();
builder.Services.AddSingleton<IParentPinAttemptLimiter, ParentPinAttemptLimiter>();
builder.Services.AddScoped<IChildAuthService, ChildAuthService>();
builder.Services.AddScoped<IAuditService, AuditService>();
builder.Services.AddScoped<IHouseholdService, HouseholdService>();
builder.Services.AddScoped<IInvitationService, InvitationService>();
builder.Services.AddScoped<IInvitationEmailDispatcher, LoggingInvitationEmailDispatcher>();
builder.Services.AddScoped<IChildService, ChildService>();
builder.Services.AddScoped<ITransactionService, TransactionService>();

// --- Real-time ledger push (SDS §7.2) ---
builder.Services.AddSignalR();
builder.Services.AddSingleton<ILedgerPushService, SignalRLedgerPushService>();

// --- Non-Production Test Auth (fail-closed & fail-fast in Production) ---
var testAuth = TestAuthOptions.Resolve(builder.Configuration, builder.Environment);

// --- Authentication: two bearer schemes (API Spec §1.2) ---
// Firebase scheme = parent JWTs (public JWKS verification, projectId only).
// Child scheme  = custom 365-day symmetric JWTs (SDS §3.2).
// Firebase is the DEFAULT scheme: parent routes authorize without naming it.
var jwtKey = builder.Configuration["Jwt:Key"]
    ?? throw new InvalidOperationException("Missing configuration 'Jwt:Key' (SDS §1.4).");
builder.Services
    .AddAuthentication(FirebaseAuthDefaults.Scheme)
    .AddFirebaseAuthentication(builder.Configuration, testAuth)
    .AddJwtBearer(ChildAuthDefaults.Scheme, options =>
    {
        options.MapInboundClaims = false;
        options.Events = JwtBearerChallenge.ProblemDetailsEvents();
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"] ?? "pocketmoney-api",
            ValidateAudience = true,
            ValidAudience = "pocketmoney-child",
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero, // 365-day tokens: no slack needed
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
            ValidateIssuerSigningKey = true,
        };

        // SDS §3.2 layer 3: 365-day tokens are revocable ONLY because the
        // stamp is checked against the DB on every request. Mismatch (PIN
        // reset / manual lock-unlock / missing child) → 401 with code
        // security_stamp_mismatch (rendered by the shared challenge handler),
        // forcing the child device to re-login.
        options.Events.OnTokenValidated = async ctx =>
        {
            var db = ctx.HttpContext.RequestServices
                .GetRequiredService<PocketMoneyDbContext>();
            if (!await ChildJwtTokenIssuer.ValidateSecurityStampAsync(ctx.Principal!, db))
            {
                // Pin the code for the shared challenge handler (SDS §3.2).
                ctx.HttpContext.Items[PocketMoney.Authentication.AuthContextKeys.ErrorCode] =
                    PocketMoney.Authentication.AuthErrorCodes.SecurityStampMismatch;
                ctx.Fail("security_stamp_mismatch");
            }
        };
    });
builder.Services.AddAuthorization();

// --- ProblemDetails (SDS §7.0, RFC 9457) ---
builder.Services.AddProblemDetails();

// --- OpenAPI / Scalar (SDS §1.5, §7.0) ---
builder.Services.AddOpenApi();

// --- Forwarded headers: Railway sits behind a proxy; the IP-ban ladder
// must see real client IPs (CI/CD doc §4.4, SDS §10.2) ---
// VERIFIED IN PROD (Phase 6 acceptance): the request chain is
// client -> Railway edge proxy -> app, so X-Forwarded-For carries TWO
// entries ("realIp, edgeProxyIp"). The default ForwardLimit=1 stops one
// hop short and the ban ladder keyed on the Railway edge IP — every user
// would share one ban bucket. ForwardLimit=2 walks the full chain to the
// real client IP. Railway controls the header, so spoofed prefixes are
// not a concern (railway.com station: "our proxy controls this header").
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 2;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// --- CORS for the Blazor WASM client (separate origin in dev & prod) ---
// Allowed origins from config; dev defaults cover the client dev server.
var clientOrigins = builder.Configuration.GetSection("Client:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5117", "https://localhost:7230"];
builder.Services.AddCors(options => options.AddPolicy("client", policy =>
    policy.WithOrigins(clientOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()));

var app = builder.Build();

// L4: Warn loudly in Production if CORS origins still resolve only to localhost defaults
// without crashing an active deployment.
if (app.Environment.IsProduction()
    && clientOrigins.All(o => Uri.TryCreate(o, UriKind.Absolute, out var u)
        && (string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || u.Host is "127.0.0.1" or "::1")))
{
    app.Logger.LogWarning(
        "Production CORS origins (Client:AllowedOrigins) point only to localhost ({Origins}). Configure Client__AllowedOrigins__0 for the deployed client URL.",
        string.Join(", ", clientOrigins));
}

// --- D-2 (approved): migrations on startup, forward-only ---
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<PocketMoneyDbContext>();
    db.Database.Migrate();
}

app.UseForwardedHeaders();
app.UseSerilogRequestLogging();

// CORS must run before authentication so the SignalR negotiate preflight
// and API calls from the Blazor client origin are allowed.
app.UseCors("client");

if (!app.Environment.IsProduction())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapDefaultEndpoints();

app.MapGet("/healthz", async (PocketMoneyDbContext db, CancellationToken ct) =>
{
    var canConnect = await db.Database.CanConnectAsync(ct);
    return canConnect
        ? Results.Ok(new { status = "healthy" })
        : Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Database unreachable");
});

var api = app.MapGroup("/api/v1");
api.MapChildLogin();
api.MapHousehold();
api.MapChildMe();
api.MapTransactions();
if (testAuth.IsActive)
{
    api.MapTestAuth(testAuth, app.Environment);
}

// --- Real-time ledger hub (SDS §7.2) ---
// Accepts BOTH bearer schemes: parents (Firebase) and children (own JWTs).
app.MapHub<LedgerHub>("/hubs/ledger")
    .RequireAuthorization(new AuthorizeAttribute
    {
        AuthenticationSchemes = $"{FirebaseAuthDefaults.Scheme},{ChildAuthDefaults.Scheme}",
    });

app.Run();

/// <summary>Test hook for WebApplicationFactory (SDS §13.2).</summary>
public partial class Program;
