# Software Design Specification (SDS)

> * **Project Name:** Pocket-Money, Virtual Family Allowance & Ledger Web Application
> * **Version:** 1.1
> * **Target Release:** V1.1
> * **Date:** 30 December 2026
> * **Document Status:** Approved / Updated Baseline

## 1. System Architecture & Project Structure

The Pocket-Money platform is designed as a decoupled, multi-tenant web application using an **EF Core Code-First** architecture with .NET 11.

### 1.1 Technology Stack Summary

* **Frontend:** Blazor WebAssembly (.NET 11) + MudBlazor v9
* **Backend:** ASP.NET 11 Minimal APIs & SignalR Hubs
* **Orchestration & Observability (Local):** `.NET Aspire 17` (`PocketMoney.AppHost`, `PocketMoney.ServiceDefaults`), OpenTelemetry, and conditional Serilog OTLP export
* **Database:** PostgreSQL 18+ via Entity Framework Core 11 (Npgsql)
* **Authentication:** Firebase Authentication (Parents) + Custom 365-day JWT Issuer (Children) + strictly non-Production Test Auth for E2E testing
* **Email Service:** SendGrid (for second parent invitation delivery; `LoggingInvitationEmailDispatcher` logs raw token in `Development` only)

### 1.2 Solution/Project Stack

* **`.slnx` instead of `.sln`** for solution files
* **SDK-style projects** (`<Project Sdk="Microsoft.NET.Sdk">`)
* **Central Package Management** via `Directory.Packages.props`
* **Implicit usings** enabled
* **File-scoped namespaces**
* **Nullable reference types** enabled
* **Analyzer packages** and warning-as-errors for code quality
* **`<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`** for CI-quality builds
* **`<EnableNETAnalyzers>true</EnableNETAnalyzers>`** and a pinned analysis level
* **`global using static` / aliases** when they genuinely improve readability
* **`dotnet format` / code style enforcement** in CI
* **EditorConfig** (`.editorconfig`) as the source of truth for style
* **`global.json`** to pin the .NET SDK version
* **Centralized test package versions** and test helpers in the repo root
* **Source generators** where they replace reflection/boilerplate cleanly
* **Modern config files** like `appsettings.json` plus environment-specific overrides

### 1.3 Solution Structure (`PocketMoney.slnx`)

```text
├── src/
│   ├── Orchestration/
│   │    ├── PocketMoney.AppHost/              # .NET Aspire 17 local orchestrator (postgres:18 -> api -> client)
│   │    └── PocketMoney.ServiceDefaults/      # OpenTelemetry, health checks, resilience, service discovery
│   │
│   ├── Cross Layer/
│   │    └── PocketMoney.Global/               # Globally shared Enums, Constants, CurrencyType, Helpers
│   │
│   ├── Domain/
│   │    └── PocketMoney.Domain/               # Domain Entities (Code-First), Value Objects
│   │
│   ├── Application/
│   │    ├── PocketMoney.Application/          # Core application services
│   │    ├── PocketMoney.Application.Model/    # Shared request/response DTOs
│   │    └── PocketMoney.Application.Contract/ # Application interfaces
│   │
│   ├── Infrastructure/
│   │    ├── PocketMoney.Persistence/          # DbContext, EF Configurations, Migrations (M001, M002)
│   │    └── PocketMoney.Authentication/       # Firebase JWT adapter + non-Production Test Auth
│   │
│   └── Presentation/
│        ├── PocketMoney.Shared/               # Shared only between API and Client
│        ├── PocketMoney.Api/                  # Minimal API Endpoints, SignalR Hubs, Middlewares
│        └── PocketMoney.Client/               # Blazor WASM UI Components, State, Services
│
└── tests/
    ├── PocketMoney.Global.Test/
    ├── PocketMoney.Application.Test/
    ├── PocketMoney.Api.Test/
    └── PocketMoney.Client.Test/               # bUnit + Playwright E2E (Category=E2E)
```

### 1.4 Configuration & Secrets

The API reads all environment-specific values from configuration providers (environment variables / secret store). **Nothing environment-specific is hardcoded or committed.**

| Setting | Used by | Notes |
| --- | --- | --- |
| PostgreSQL connection string | `PocketMoney.Persistence` | Per environment; pooled Npgsql |
| Firebase service account key | API middleware | Verifies parent ID tokens (server-to-server credential) |
| Child JWT signing key | Custom 365-day token issuer | Never exposed to the client |
| SendGrid API key | Invitation emails | Server-side only |
| Allowed CORS origins | API | Per-environment SPA origins |

Rules:

* Secrets live in the host's secret store / environment variables; `.env` files and connection strings are git-ignored.
* Each environment (dev / staging / prod) gets its own database and its own secret set. Hosting provider is undecided (SAD §10), so the concrete mechanism is deferred — the contract above is what the code depends on.

### 1.5 Third party free packages to use

* Npgsql.EntityFrameworkCore.PostgreSQL
* Scalar.AspNetCore
* Serilog.AspNetCore + Serilog.Sinks.OpenTelemetry
* Aspire.Hosting.AppHost / Aspire.Hosting.Dotnet / Aspire.Hosting.PostgreSQL / Aspire.Npgsql.EntityFrameworkCore.PostgreSQL (`.NET Aspire 17`)
* OpenTelemetry.Extensions.Hosting / Instrumentation / Exporter.OpenTelemetryProtocol
* Refit
* Microsoft.Extensions.Http.Resilience + Microsoft.Extensions.ServiceDiscovery
* MudBlazor

Testing (see §13 — versions pinned centrally via `Directory.Packages.props`):

* xUnit + xunit.runner.visualstudio
* Microsoft.NET.Test.Sdk
* NSubstitute
* FluentAssertions
* bUnit (Blazor component tests)
* Testcontainers.PostgreSQL (real PostgreSQL for `PocketMoney.Api.Test`)
* Microsoft.Playwright (browser E2E tests in `PocketMoney.Client.Test`)


## 2. Domain Models & EF Core Code-First Schema

### 2.1 Shared Constants & Currency Types (`PocketMoney.Global`)

```csharp
namespace PocketMoney.Global;

public static class Constants
{
    // Account IDs (FR-P3): Base-31 alphabet, O I S U Q excluded
    public const string Base31Alphabet = "0123456789ABCDEFGHJKLMNPRTVWXYZ";

    // Shared device guard (FR-P6): parent inactivity lock, milliseconds (5 minutes)
    public const int ParentInactivityLockMs = 5 * 60 * 1000;

    // Household limits (FR-P2)
    public const byte MaxParentsPerHousehold = 2;

    public static class Child
    {
        public const byte AccountIdLength = 5;
        public const byte ChildrenMax = 9;
        public const int DisplayNameMaxLength = 100;

        // Persistent child session lifetime in days (FR-C2)
        public const ushort TokenLifetimeDays = 365;
    }

    public static class Transaction
    {
        public const int ReasonMaxLength = 255;

        // Family-friendly emoji whitelist for Transaction.Reason (SRS §9).
        // Emoji characters outside this list are stripped at the API boundary.
        // An entry implicitly includes its U+FE0F variation-selector form.
        public const string ReasonEmojiWhitelist = "😀😄😁😆🙂😉😊😍🥰😘😜😎🤩🥳😅😂🤣☺️👍👏🙌👋🤝💪🙏❤️🧡💛💚💙💜🤍🎉🎊🎁🎈⭐✨🏆🥇🏅💰💵💶💷💸🪙🌈☀️🌸🌻🌳🌙🐶🐱🐰🐼🦄🐢🦋🐝🍎🍌🍪🧁🎂🍕🍦🍿⚽🚲🎨🎮📚✏️🧩⏰";
    }

    // Timeline pagination (FR-C4): keyset paging; see §12
    public static class Timeline
    {
        public const byte DefaultPageSize = 25;
        public const byte MaxPageSize = 100; // server-enforced ceiling
    }

    // Child account lockout ladder (NFR-4). Tiers of MaxFailedAttemptsPerLockout
    // cumulative failures; the counter resets to 0 on a successful login.
    public static class Lockout
    {
        public const byte MaxFailedAttemptsPerLockout = 3;
        public const byte FirstLockoutMinutes = 5;    // at 3 cumulative failures
        public const byte SecondLockoutMinutes = 15;  // at 6 cumulative failures
        public const byte PermanentLockThreshold = MaxFailedAttemptsPerLockout * 3; // 9 → permanent
    }

    // IP ban ladder for child login brute-force protection (NFR-4).
    // Enforced on child login; static assets/CDN and parent Firebase endpoints are exempt.
    public static class IpBan
    {
        public const byte FailureThreshold = 10;   // valid-format failures from one IP within the window
        public const byte FailureWindowHours = 24;
        public const byte FirstBanDays = 1;        // 24 hours
        public const byte SecondBanDays = 7;       // 1 week
        public const byte ThirdBanDays = 30;       // 1 month
        public const int BanDecayDays = 30;        // quiet period after expiry before BanCount resets to 0
    }

    public static class Parent
    {
        public const int EmailMaxLength = 320;
        public const int MaxPinVerifyAttempts = 5;
        public const int PinVerifyCooldownMinutes = 5;
    }
}
```

### 2.1.1 CurrencyType (`PocketMoney.Global`)

Currency is a **closed, hardcoded set** — not free text. Each entry carries its symbol, country, display titles, and its own decimal precision.

```csharp
namespace PocketMoney.Global;

public abstract record CurrencyType
{
    public const string PointKey = nameof(Point);
    public const int KeyMaxLength = 16;

    public string Symbol { get; }
    public string Country { get; }
    public string Title { get; }
    public string NativeTitle { get; }
    public byte DecimalDigits { get; }

    // Persisted discriminator: the concrete record's type name (e.g. "IRR", "Point")
    public string Key => GetType().Name;

    // Prevents derivation outside this scope
    private CurrencyType(string symbol, string country, string title, string nativeTitle = null, byte decimalDigits = 0)
    {
        // TODO: throw exception if symbol, country, or title are null or empty
        // TODO: throw exception if Key length > KeyMaxLength
        // TODO: throw exception if decimalDigits < 0 or > 3

        Symbol = symbol;
        Country = country;
        Title = title;
        NativeTitle = string.IsNullOrWhiteSpace(nativeTitle) ? title : nativeTitle;
        DecimalDigits = decimalDigits;
    }

    public record Point() : CurrencyType("🪙", "World", PointKey);
    public record IRR() : CurrencyType("ريال", "IR", "Iranian Rial", "ریال");
    public record IRRT() : CurrencyType("ت", "IR", "Iranian Toman", "تومان");
    public record IRRHT() : CurrencyType("ه‍.ت", "IR", "Iranian Thousand of Tomans", "هزار تومان", 3);
    public record USD() : CurrencyType("$", "US", "US Dollar", decimalDigits: 2);
    public record CAD() : CurrencyType("$", "CA", "Canadian Dollar", decimalDigits: 2);
    public record EuroFr() : CurrencyType("€", "FR", "Euro", decimalDigits: 2);
    public record EuroDe() : CurrencyType("€", "DE", "Euro", decimalDigits: 2);
    public record Pound() : CurrencyType("£", "GB", "GBP", decimalDigits: 2);
    public record OMR() : CurrencyType("ر.ع.", "OM", "Omani Rial", "ريال عماني", 3);
    // TODO: will add all currencies/countries during the implementation

    private static readonly IReadOnlyDictionary<string, CurrencyType> _all =
        new Dictionary<string, CurrencyType>
        {
            [nameof(Point)] = new Point(),
            [nameof(IRR)] = new IRR(),
            [nameof(IRRT)] = new IRRT(),
            [nameof(IRRHT)] = new IRRHT(),
            [nameof(USD)] = new USD(),
            [nameof(CAD)] = new CAD(),
            [nameof(EuroFr)] = new EuroFr(),
            [nameof(EuroDe)] = new EuroDe(),
            [nameof(Pound)] = new Pound(),
            [nameof(OMR)] = new OMR(),
        };

    public static IReadOnlyCollection<CurrencyType> Supported => _all.Values;

    // null when the key is unknown — callers reject with 400
    public static CurrencyType? Parse(string key) => _all.TryGetValue(key, out var c) ? c : null;

    public static bool TryParse(string key, out CurrencyType? currencyType)
    {
        currencyType = Parse(key);
        return currencyType is not null;
    }
}
```

Rules:

* **Persistence:** entities store the currency as its string `Key` (the record type name, e.g. `"IRR"`); the record type itself never touches EF. Resolution is `CurrencyType.Parse(key)`; unknown keys are rejected with `400` (§9.2).
* **Household default + per-child scope:** the household holds a `DefaultCurrencyKey` that new child profiles inherit at creation. Each child then owns its own currency — e.g. a younger child earns Points while an older child gets real money.
* **Changeable by parents:** a child's `CurrencyKey` can be changed at any time via `PUT /api/v1/household/children/{id}/currency` (§7.1). The current balance **carries over numerically** into the new denomination (50 Points → 50 USD); however, if `CurrentBalance` has more fractional digits than the target currency's `DecimalDigits` (e.g., `10.50 USD` → `Point`), the change is **rejected with `409 currency_precision_conflict`** (never rounded — §9.4). The append-only ledger is unaffected: every row keeps its original currency via the `Transaction.CurrencyKey` snapshot (§2.3), so history renders in its original denomination. Changes are audit-logged (`AuditEventType.ChildCurrencyChanged`, §8).
* **Decimal precision** is inherent to the currency (`DecimalDigits`): Point/IRR/IRRT = 0, USD/CAD/EuroFr/EuroDe/Pound = 2, IRRHT/OMR = 3.

### 2.2 Shared Enums (`PocketMoney.Global`)

```csharp
namespace PocketMoney.Global;

public enum TransactionType
{
    Credit = 1,
    Debit = 2
}

public enum ActorType
{
    Parent = 1,
    Child = 2,
    System = 3
}

public enum AuditEventType
{
    ChildCreated,
    ChildPinReset,
    ChildAccountLocked,
    ChildAccountUnlocked,
    ChildCurrencyChanged,
    ParentPinChanged,
    HouseholdSettingsUpdated,
    HouseholdDeleted,
    ParentInvited,
    ParentJoined,
    ParentInvitationCancelled
}

```

### 2.3 Domain Entities (`PocketMoney.Domain/Entities`)

```csharp
namespace PocketMoney.Domain.Entities;

// 1. Household
public sealed class Household
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string? DisplayName { get; set; }

    // Currency new child profiles inherit at creation (§2.1.1).
    public string DefaultCurrencyKey { get; set; } = CurrencyType.PointKey;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    // Navigation Properties
    public ICollection<Parent> Parents { get; set; } = new List<Parent>();
    public ICollection<Child> Children { get; set; } = new List<Child>();
    public ICollection<Transaction> Transactions { get; set; } = new List<Transaction>();
    public ICollection<HouseholdInvitation> Invitations { get; set; } = new List<HouseholdInvitation>();
}

// 2. Parent
public sealed class Parent
{
    public string Id { get; set; } = string.Empty; // Firebase User UID
    public Guid HouseholdId { get; set; }
    public string? DisplayName { get; set; }
    public string Email { get; set; } = string.Empty;

    // Empty string = no PIN set yet (first-time parent, §7.1.2).
    // hasPin := ParentPinHash is non-empty.
    public string ParentPinHash { get; set; } = string.Empty;

    // Earliest Parent.CreatedAt in the household identifies the household
    // owner — the only parent who may delete it (FR-P1, §7.1 DELETE).
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Household Household { get; set; } = null!;
}

// 3. Child
public sealed class Child
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string AccountId { get; set; } = string.Empty; // 5-char Base31 string
    public Guid HouseholdId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string PinHash { get; set; } = string.Empty;

    // Currency of this child's balance — key into CurrencyType (§2.1.1).
    // Inherited from Household.DefaultCurrencyKey at creation; parents may
    // change it at any time (PUT /api/v1/household/children/{id}/currency).
    public string CurrencyKey { get; set; } = CurrencyType.PointKey;

    public decimal CurrentBalance { get; set; } = 0.000m;
    public string CreatorId { get; set; } = string.Empty;
    public byte UnsuccessfulLoginAttempts { get; set; } = 0;
    public DateTimeOffset? LockedUntil { get; set; }
    public bool IsPermanentlyLocked => LockedUntil == DateTimeOffset.MaxValue;
    
    // Security Stamp changes on PIN reset and on manual lock/unlock (FR-P8) to invalidate active 365-day tokens
    public Guid SecurityStamp { get; set; } = Guid.NewGuid(); 
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Household Household { get; set; } = null!;
    public Parent Creator { get; set; } = null!;
    public ICollection<Transaction> Transactions { get; set; } = new List<Transaction>();
}

// 4. Transaction (Append-Only)
public sealed class Transaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public Guid ChildId { get; set; }
    public TransactionType Type { get; set; }

    // Snapshot of the child's CurrencyKey at creation time (§2.1.1) —
    // keeps the append-only ledger self-describing per row.
    public string CurrencyKey { get; set; } = string.Empty;

    public decimal Amount { get; set; }
    public string Reason { get; set; } = string.Empty;
    public decimal RemainingAfter { get; set; }
    public string CreatorId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Household Household { get; set; } = null!;
    public Child Child { get; set; } = null!;
    public Parent Creator { get; set; } = null!;
}

// 5. Global Login Attempt (Append-Only)
public sealed class LoginAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string AccountId { get; set; } = string.Empty;
    public string IpAddress { get; set; } = string.Empty;
    public string HttpRequestInfo { get; set; } = string.Empty;
    public bool IsSuccessful { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// 6. Global IP Ban
public sealed class IpBan
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string IpAddress { get; set; } = string.Empty;
    public int BanCount { get; set; } = 1;
    public DateTimeOffset BannedUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? UpdatedAt { get; set; }
}

// 7. Household Invitation (Parent 2 Flow)
public sealed class HouseholdInvitation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid HouseholdId { get; set; }
    public string InvitedEmail { get; set; } = string.Empty;
    public string TokenHash { get; set; } = string.Empty;
    public string InvitedByParentId { get; set; } = string.Empty;
    public bool IsAccepted { get; set; } = false;
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddDays(7);
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Household Household { get; set; } = null!;
    public Parent InvitedByParent { get; set; } = null!;
}

// 8. Audit Log (Append-Only)
public sealed class AuditLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? HouseholdId { get; set; }
    public string ActorId { get; set; } = string.Empty;
    public ActorType ActorType { get; set; }
    public AuditEventType EventType { get; set; }
    public string? DetailsJson { get; set; }
    public string? IpAddress { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

```

### 2.4 EF Core Configuration Mappings (`PocketMoney.Persistence`)

```csharp
namespace PocketMoney.Persistence.EntityConfigurations;

public sealed class HouseholdConfiguration : IEntityTypeConfiguration<Household>
{
    public void Configure(EntityTypeBuilder<Household> builder)
    {
        builder.ToTable("households");
        builder.HasKey(h => h.Id);

        // Default currency for new children (§2.1.1) — same key constraint
        // as Child.CurrencyKey
        builder.Property(h => h.DefaultCurrencyKey)
            .HasMaxLength(CurrencyType.KeyMaxLength)
            .IsRequired();
    }
}

public sealed class ParentConfiguration : IEntityTypeConfiguration<Parent>
{
    public void Configure(EntityTypeBuilder<Parent> builder)
    {
        builder.ToTable("parents");
        builder.HasKey(p => p.Id); // Firebase User UID

        // One Firebase user belongs to at most one household, ever.
        // The PK already makes Id globally unique; this composite unique
        // index is explicit defense-in-depth documenting that contract.
        builder.HasIndex(p => new { p.Id, p.HouseholdId }).IsUnique();

        builder.Property(p => p.Email).IsRequired();

        // IsRequired but may be the empty-string sentinel ("no PIN yet", §2.3)
        builder.Property(p => p.ParentPinHash).IsRequired();
    }
}

public sealed class ChildConfiguration : IEntityTypeConfiguration<Child>
{
    public void Configure(EntityTypeBuilder<Child> builder)
    {
        builder.ToTable("children");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.AccountId)
            .HasMaxLength(Constants.Child.AccountIdLength)
            .IsFixedLength()
            .IsRequired();

        builder.HasIndex(c => c.AccountId).IsUnique();

        // Balance is a running sum of Decimal(13,3) amounts and can legitimately
        // exceed narrower ranges; (19,3) is a strict superset and keeps
        // remaining_after and current_balance at equal width (SRS §4.2).
        builder.Property(c => c.CurrentBalance)
            .HasPrecision(19, 3)
            .HasDefaultValue(0.000m);

        builder.Property(c => c.DisplayName)
            .HasMaxLength(Constants.Child.DisplayNameMaxLength)
            .IsRequired();

        // Currency key into CurrencyType (§2.1.1)
        builder.Property(c => c.CurrencyKey)
            .HasMaxLength(CurrencyType.KeyMaxLength)
            .IsRequired();

        builder.HasOne(c => c.Creator)
            .WithMany()
            .HasForeignKey(c => c.CreatorId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class TransactionConfiguration : IEntityTypeConfiguration<Transaction>
{
    public void Configure(EntityTypeBuilder<Transaction> builder)
    {
        builder.ToTable("transactions");
        builder.HasKey(t => t.Id);

        builder.Property(t => t.Amount)
            .HasPrecision(13, 3)
            .IsRequired();

        builder.Property(t => t.RemainingAfter)
            .HasPrecision(19, 3)
            .IsRequired();

        builder.Property(t => t.Reason)
            .HasMaxLength(Constants.Transaction.ReasonMaxLength)
            .IsRequired();

        // Optimized query performance for child timeline (FR-C4, §12 keyset paging).
        // created_at DESC for newest-first order; Id DESC as tiebreaker so rows
        // sharing a timestamp page without gaps or duplicates.
        builder.HasIndex(t => new { t.ChildId, t.CreatedAt, t.Id })
            .IsDescending(false, true, true);

        // M002_RestrictTransactionCreatorDelete: protect append-only ledger rows
        // from silent cascade deletion when referencing parents.
        builder.HasOne(t => t.Creator)
            .WithMany()
            .HasForeignKey(t => t.CreatorId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

```

**One parent — one household:** a Firebase UID can belong to at most one household, ever (enforced by `ParentConfiguration` above and re-checked at invitation acceptance, §5). Consequently, the accept endpoint must reject any Firebase user who already belongs to a household — including one auto-created at first sign-in (§7.1).

**Household owner (FR-P1):** `DELETE /api/v1/household` is owner-only. The owner is the parent with the earliest `Parent.CreatedAt` in the household — the first parent, who auto-created the household at first sign-in (§7.1.2). The second parent always joins later via invitation (§5), so the ordering is unambiguous. Non-owner deletion attempts are rejected with `403` (§7.1.1).

## 3. Core Algorithms & Security Engine

### 3.1 Base-31 Account ID Generator

Excludes `O`, `I`, `S`, `U`, and `Q` to prevent visual confusion. Generation is server-side only, during child profile creation (FR-P3), using unbiased `RandomNumberGenerator.GetInt32(Alphabet.Length)`; the client merely displays the ID. Uniqueness collisions (`23505`) are retried by the caller — the unique index on `children.account_id` (§2.4) is the final guarantee.

```csharp
namespace PocketMoney.Application;

public static class Base31Generator
{
    private static readonly byte AccountIdLength = Constants.Child.AccountIdLength;
    private static readonly string Alphabet = Constants.Base31Alphabet;

    public static string GenerateAccountId()
    {
        Span<byte> randomBytes = stackalloc byte[AccountIdLength];
        RandomNumberGenerator.Fill(randomBytes);
        
        Span<char> accountId = stackalloc char[AccountIdLength];
        for (int i = 0; i < AccountIdLength; i++)
        {
            accountId[i] = Alphabet[randomBytes[i] % Alphabet.Length];
        }

        return new string(accountId);
    }
}

```

### 3.2 Child Auth Token Invalidation Mechanism

`Child.SecurityStamp` rotates on every security-relevant change — PIN update (FR-P4), manual lock, and manual unlock (FR-P8):

1. The backend applies the change (updates `Child.PinHash`, or sets/clears `Child.LockedUntil`) and generates a new `Child.SecurityStamp = Guid.NewGuid()`.
2. Active 365-day child JWTs embed the claim `security_stamp`.
3. The API JWT Validation middleware checks the token's `security_stamp` against the database/cache record for that `ChildId`. If mismatched, it throws HTTP 401 Unauthorized, forcing the child device to re-authenticate.

### 3.3 Account Lockout & Global IP Ban Logic

```csharp
public async Task HandleFailedLoginAsync(string accountId, ClientInfo clientInfo, Child? child)
{
    // 1. Log attempt (accountId stored verbatim, even if invalid — audit requirement)
    _dbContext.LoginAttempts.Add(new LoginAttempt
    {
        AccountId = accountId,
        IpAddress = clientInfo.IpAddress,
        HttpRequestInfo = clientInfo.HttpRequestInfo,
        IsSuccessful = false
    });

    // 2. Check Global IP Ban threshold (NFR-4): IpBan.FailureThreshold failures
    //    from one IP within IpBan.FailureWindowHours, across any child account
    var windowStart = DateTimeOffset.UtcNow.AddHours(-Constants.IpBan.FailureWindowHours);
    var ipFailures = await _dbContext.LoginAttempts
        .CountAsync(l => l.IpAddress == clientInfo.IpAddress && !l.IsSuccessful && l.CreatedAt >= windowStart);

    if (ipFailures >= Constants.IpBan.FailureThreshold)
    {
        var existingBan = await _dbContext.IpBans.FirstOrDefaultAsync(b => b.IpAddress == clientInfo.IpAddress);
        int banCount = (existingBan?.BanCount ?? 0) + 1;

        DateTimeOffset bannedUntil = banCount switch
        {
            1 => DateTimeOffset.UtcNow.AddDays(Constants.IpBan.FirstBanDays),   // 24 hours
            2 => DateTimeOffset.UtcNow.AddDays(Constants.IpBan.SecondBanDays),  // 1 week
            _ => DateTimeOffset.UtcNow.AddDays(Constants.IpBan.ThirdBanDays)    // 1 month
        };

        if (existingBan != null)
        {
            existingBan.BanCount = banCount;
            existingBan.BannedUntil = bannedUntil;
            existingBan.UpdatedAt = DateTimeOffset.UtcNow;
        }
        else
        {
            _dbContext.IpBans.Add(new IpBan { IpAddress = clientInfo.IpAddress, BanCount = banCount, BannedUntil = bannedUntil });
        }
    }

    // 3. Child-specific lockout ladder (NFR-4): 3 failures → 5 min, 6 → 15 min, 9 → permanent
    if (child != null)
    {
        child.UnsuccessfulLoginAttempts++;

        if (child.UnsuccessfulLoginAttempts >= Constants.Lockout.PermanentLockThreshold)
        {
            child.LockedUntil = DateTimeOffset.MaxValue; // IsPermanentlyLocked derives from this
        }
        else if (child.UnsuccessfulLoginAttempts == Constants.Lockout.MaxFailedAttemptsPerLockout * 2)
        {
            child.LockedUntil = DateTimeOffset.UtcNow.AddMinutes(Constants.Lockout.SecondLockoutMinutes);
        }
        else if (child.UnsuccessfulLoginAttempts == Constants.Lockout.MaxFailedAttemptsPerLockout)
        {
            child.LockedUntil = DateTimeOffset.UtcNow.AddMinutes(Constants.Lockout.FirstLockoutMinutes);
        }
    }

    await _dbContext.SaveChangesAsync();
}

```

* **Active-lock freeze & timing hardening (v01.1.0):** While a lock is active (`IsPermanentlyLocked` or `LockedUntil > now`), failed attempts return `423` without advancing `UnsuccessfulLoginAttempts`, shortening an existing lock, or escalating tiers (`UnsuccessfulLoginAttempts` saturates at `byte.MaxValue`). Unknown valid-format Account IDs execute a dummy `PinHasher.Verify` to equalize `401` response latency. Format-invalid requests are audited in `LoginAttempts` without burning the IP-ban counter, and `IpBan.BanCount` decays to `0` after `Constants.IpBan.BanDecayDays` (30 days) of quiet post-expiry time.

### 3.4 Manual Lock / Unlock (FR-P8)

Parents lock and unlock a child account explicitly via `PUT /api/v1/household/children/{id}/lock` (§7.1). Semantics:

* **Lock** (`{ "locked": true }`): sets `LockedUntil = DateTimeOffset.MaxValue` (same representation as a permanent ladder lock) and rotates `SecurityStamp` — active child sessions die with `401 security_stamp_mismatch`. The child cannot log in and its PIN cannot be changed (`423 account_locked` on `PUT …/pin`). Audit: `ChildAccountLocked`.
* **Unlock** (`{ "locked": false }`): clears `LockedUntil` (`null`) and resets `UnsuccessfulLoginAttempts = 0`, so the ladder restarts fresh; rotates `SecurityStamp`. Unlocking does **not** change the PIN. Audit: `ChildAccountUnlocked`.
* The lockout ladder (§3.3) and manual lock share `LockedUntil`; a timed ladder lock (5/15 min) simply expires on its own, while `MaxValue` (permanent ladder lock or manual lock) requires a parent unlock.

## 4. Concurrency Control & Atomic Transactions

To prevent balance race conditions (e.g., both parents submitting a withdrawal for the same child simultaneously), the backend uses **PostgreSQL Row-Level Locking (`FOR UPDATE`)** inside an EF Core transaction.

```csharp
public async Task<TransactionResultDto> CreateTransactionAsync(CreateTransactionCommand cmd)
{
    using var tx = await _dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
    try
    {
        // Execute explicit pessimistic row lock on child entity
        var child = await _dbContext.Children
            .FromSqlRaw("SELECT * FROM children WHERE id = {0} FOR UPDATE", cmd.ChildId)
            .SingleOrDefaultAsync();

        if (child == null) return TransactionResultDto.Failed("Child account not found.");

        decimal newBalance = cmd.Type == TransactionType.Credit 
            ? child.CurrentBalance + cmd.Amount 
            : child.CurrentBalance - cmd.Amount;

        // Balance validation check (FR-P5)
        if (newBalance < 0)
        {
            await tx.RollbackAsync();
            return TransactionResultDto.Failed("Negative balance is not acceptable.");
        }

        child.CurrentBalance = newBalance;

        var transaction = new Transaction
        {
            HouseholdId = child.HouseholdId,
            ChildId = child.Id,
            Type = cmd.Type,
            CurrencyKey = child.CurrencyKey, // snapshot — history keeps its denomination (§2.1.1)
            Amount = cmd.Amount,
            Reason = cmd.Reason,
            RemainingAfter = newBalance,
            CreatorId = cmd.ParentId
        };

        _dbContext.Transactions.Add(transaction);
        await _dbContext.SaveChangesAsync();
        await tx.CommitAsync();
    }
    catch
    {
        await tx.RollbackAsync();
        throw;
    }

    // Best-effort real-time broadcast OUTSIDE the DB transaction so push
    // failures never trigger rollback or return 500 after commit.
    try
    {
        await _hubContext.Clients.Group($"child_{child.Id}")
            .SendAsync("OnBalanceUpdated", newBalance, transaction, CancellationToken.None);
    }
    catch (Exception ex)
    {
        _logger.LogWarning(ex, "SignalR push failed after committing transaction {TransactionId}", transaction.Id);
    }

    return TransactionResultDto.Success(transaction);
}

```

*(Note: Under `.NET Aspire`, `EnrichNpgsqlDbContext<PocketMoneyDbContext>` is configured with `settings.DisableRetry = true` so explicit `BeginTransactionAsync` blocks remain valid without `NpgsqlRetryingExecutionStrategy` conflicts.)*

## 5. Parent Invitation Flow (SendGrid + Firebase)

1. **Invite Request:** Parent 1 submits Parent 2’s email via `POST /api/v1/household/invitations`.
2. **Token Generation:** Backend verifies Household parent count < `Constants.MaxParentsPerHousehold` **and no pending invitation exists** (unaccepted and unexpired); otherwise rejects with `409 Conflict`. Then creates a `HouseholdInvitation` record with an encrypted token, and dispatches an invitation email using SendGrid.
3. **Acceptance:** Parent 2 clicks link (`{ClientBaseUrl}/login/parent?invite={token}`; the client also supports `/invitations/accept?token=…` forwarding into `/login/parent?invite=…`). `LoggingInvitationEmailDispatcher` logs the raw token only in `Development` (`***` elsewhere). Auto-registration on `GET /household` honors pending invitations only when `email_verified = true` using exact case-insensitive email matching (`403 email_not_verified` otherwise).
4. **Auth Link:** Parent 2 logs in or registers via Firebase Auth on Blazor WASM.
5. **Linking:** Backend validates the invitation token **and re-checks the cap inside the same database transaction**: current parent count is still < `MaxParentsPerHousehold`, and the accepting Firebase UID does not already belong to any household (§2.4). Re-checking at acceptance closes the race where two outstanding invitations could otherwise produce 3 parents. On success: links Parent 2's Firebase UID to the existing `HouseholdId` and logs the event in `AuditLog`; on failure: `409 Conflict`.
6. **UI rule:** the "Invite another parent" action is hidden/disabled whenever the household already has 2 parents **or a pending invitation exists**. The button state is a convenience — the server-side `409` checks in steps 2 and 5 are the authority.
7. **Cancellation:** only the parent who sent an invitation may cancel it — `DELETE /api/v1/household/invitations/{id}`. The row is physically deleted (the append-only `AuditLog` entry `ParentInvitationCancelled` keeps the record), which frees the household to send a new invitation.

## 6. Frontend State & Shared Device Guard (Blazor WASM)

### 6.1 Inactivity Lock Timer (`PocketMoney.Client/Services/InactivityTimerService.cs`)

Parent PIN lock (FR-P6) is strictly a client-side route guard. The Parent Lock PIN exists **solely** to resume an idle-locked parent session (FR-S1) — it is not an admin gate between child and parent sessions; there is no "switch to parent" affordance on child screens.

```csharp
public class InactivityTimerService : IDisposable
{
    private Timer? _timer;
    private const int InactivityTimeoutMs = Constants.ParentInactivityLockMs; // 5 Minutes
    public event Action? OnInactivityTimeout;

    public void Start() => ResetTimer();

    public void ResetTimer()
    {
        _timer?.Dispose();
        _timer = new Timer(_ => OnInactivityTimeout?.Invoke(), null, InactivityTimeoutMs, Timeout.Infinite);
    }

    public void Dispose() => _timer?.Dispose();
}

```

* User interactions (clicks, keypresses, tab switching, window visibility changes) invoke `ResetTimer()`.
* When `OnInactivityTimeout` fires, the app updates local state to `IsParentLocked = true` and displays the **Parent PIN Unlock Modal**.

## 7. API Endpoints & SignalR Specifications

### 7.0 API Implementation Conventions

* **Minimal APIs:** `PocketMoney.Api` is built with ASP.NET Core Minimal APIs (no controllers); routes are grouped per domain and mapped under `Endpoints/` (§1.3).
* **Error handling — ProblemDetails (RFC 9457):** every non-2xx response is an ASP.NET Core `ProblemDetails` body (`type`, `title`, `status`, `detail`). The domain error code rides in a `code` extension; locked responses extend it with `lockedUntil` (e.g. `LockedErrorDetails : ProblemDetails`).
* **OpenAPI:** the generated document is served by Scalar.AspNetCore (§1.5).
* Common request/response conventions (base path, auth schemes, timestamps, money, household scoping) are specified in API Specification §1.

### 7.1 REST Endpoints

| Method | Endpoint | Authorization | Description |
| --- | --- | --- | --- |
| `POST` | `/api/v1/auth/child/login` | Public | Authenticates child via Base31 Account ID + PIN |
| `GET` | `/api/v1/household` | Parent JWT | Parent landing-page payload: household info, `parents` array (`id`, `displayName`, `isOwner`, `hasPin` per parent — drives owner detection and onboarding), children list with current balances |
| `PUT` | `/api/v1/household/settings` | Parent JWT | Sets household settings: display name & default currency (§2.1.1) |
| `DELETE` | `/api/v1/household` | Parent JWT | Physical deletion of the household — **owner parent only** (§2.3) |
| `POST` | `/api/v1/household/invitations` | Parent JWT | Generates SendGrid email invitation for 2nd parent |
| `POST` | `/api/v1/household/invitations/accept` | Firebase JWT | Links 2nd parent to household |
| `DELETE` | `/api/v1/household/invitations/{id}` | Parent JWT | Cancels a pending invitation — **sender only** (§5 step 7); row deleted, `ParentInvitationCancelled` audit-logged |
| `POST` | `/api/v1/household/children` | Parent JWT | Creates child profile & generates Base31 Account ID; child inherits `Household.DefaultCurrencyKey`. The generated initial PIN is returned **only once** — in this creation response — and is never retrievable afterwards |
| `PUT` | `/api/v1/household/children/{id}/pin` | Parent JWT | Updates child PIN and invalidates child tokens (§3.2). Rejected with `423 account_locked` while the account is locked — a locked account must be unlocked first (§3.4); unlocking never requires a PIN change |
| `PUT` | `/api/v1/household/children/{id}/lock` | Parent JWT | Manually locks or unlocks a child account (`{ "locked": bool }`, §3.4): lock sets `LockedUntil = MaxValue`; unlock clears it and resets the failure counter. Rotates `SecurityStamp`; audit-logged as `ChildAccountLocked` / `ChildAccountUnlocked` |
| `PUT` | `/api/v1/household/children/{id}/currency` | Parent JWT | Changes a child's currency (§2.1.1): balance carries over numerically, ledger rows keep their original currency snapshot; audit-logged as `ChildCurrencyChanged` |
| `PUT` | `/api/v1/household/parents/me/pin` | Parent JWT | Sets or updates the caller's Parent Lock PIN; `currentPin` required only when a PIN already exists (`hasPin = true`, §2.3) |
| `POST` | `/api/v1/household/parents/me/pin/verify` | Parent JWT | Read-only verification of the caller's Parent Lock PIN for idle-unlock (no audit spam; 5-attempt cooldown → `423 parent_pin_locked`; `409 parent_pin_not_set` when `hasPin = false`) |
| `GET` | `/api/v1/household/transactions` | Parent / Child | Gets all transactions; filterable by `childId`, transaction type (`CREDIT`/`DEBIT`), transaction date range, amount range; searchable by transaction reason (case-insensitive substring); Keyset-paginated timeline, `created_at DESC` (§12), Params: `cursor` (opaque, omit for first page), `pageSize` (default `Timeline.DefaultPageSize`, capped at `Timeline.MaxPageSize`). Response: `{ items, nextCursor }` — `nextCursor: null` signals end of history \*\* |
| `GET` | `/api/v1/household/children/me` | Child JWT | Returns the calling child's own profile: `displayName`, `currentBalance`, and resolved currency info (§2.1.1) — the child dashboard source (FR-C3) |
| `POST` | `/api/v1/household/transactions` | Parent JWT | Executes atomic transaction (`CREDIT`/`DEBIT`) |

\* First parent very first time log-in triggers creating a household, so there is no explicit API to create household.
\*\* A child can only gets his/her transactions; Parent can see any transaction in the household.

#### 7.1.1 HTTP Status Mapping

The endpoint table defines operations; this section fixes the HTTP status each outcome returns. Error bodies are RFC 9457 ProblemDetails (§7.0): the domain error code rides in the `code` extension, `detail` carries the human-readable message.

| Status | Codes used | Defined in |
| --- | --- | --- |
| `400` | `validation_error` | §9 violations: length, characters, format, decimal scale, unknown currency key |
| `401` | `invalid_credentials`, `token_invalid`, `token_expired`, `security_stamp_mismatch` | Child auth failure (§3.2 stale stamp → `401`); parent PIN mismatch on `PUT /household/parents/me/pin` |
| `403` | `ip_banned`, `owner_only`, `invitation_sender_only`, `email_not_verified` | IP ban on child login (§3.3); non-owner household deletion (§2.3); non-sender invitation cancellation (§5); unverified email on pending invite auto-join |
| `404` | `not_found` | Missing resource, or resource outside caller's household (never `403`, to avoid leaking existence) |
| `409` | `parent_cap_reached`, `invitation_pending`, `already_in_household`, `invitation_invalid`, `invitation_expired`, `children_max_reached`, `currency_precision_conflict`, `parent_pin_not_set` | Invitation flow (§5); child cap (§2.1); currency precision loss (§9.4); parent PIN verify without PIN |
| `422` | `negative_balance_not_acceptable` | Business-rule rejection after validation — DEBIT below zero (§4) |
| `423` | `account_locked`, `account_permanently_locked`, `parent_pin_locked` | Child lockout ladder (§2.1 Lockout, §3.3) or manual lock (§3.4); parent PIN verify cooldown |

* `422` marks a well-formed request that domain logic rejects (§4 negative balance) — distinct from `400`, which marks malformed input (§9).
* `423` (Locked, WebDAV origin) is chosen over `429 Too Many Requests`: the account is locked, not merely rate-limited — a correct PIN would still fail until the tier expires (or, for permanent lock — ladder or manual — until a parent unlocks the account, §3.4).
* The PIN is not brute-forceable anyway: each attempt is metered (§3.3) and the lockout ladder caps effective attempts per window.

#### 7.1.2 Parent Onboarding Flow

Households have no creation endpoint (footnote \* above); they are auto-created server-side on a parent's **first** Firebase sign-in. The two paths:

**First parent (household creator):**

1. Firebase sign-in → the backend creates the `Household` and the `Parent` record (owner per §2.3).
2. Onboarding step 1 — `PUT /api/v1/household/settings`: household display name + default currency (FR-P1).
3. Onboarding step 2 — `PUT /api/v1/household/parents/me/pin`: establish the 4-digit Parent Lock PIN (FR-P1).

First-time PIN set omits `currentPin` (no hash to verify yet, §2.3); afterwards the endpoint requires it.

**Second parent (invited, §5):**

1. Accepts the invitation → Firebase UID linked to the existing household (`ParentJoined` audit event).
2. Onboarding — `PUT /api/v1/household/parents/me/pin` only (first-time set, no `currentPin`); household settings already exist.

The API exposes no onboarding state; the client infers its onboarding step from API responses (absent settings, missing PIN).

### 7.2 SignalR Hub (`/hubs/ledger`)

```csharp
[Authorize]
public class LedgerHub : Hub
{
    public async Task JoinChildGroup(string childId)
    {
        // Enforce data isolation: ensure user owns/belongs to child profile
        await Groups.AddToGroupAsync(Context.ConnectionId, $"child_{childId}");
    }
}

```

`OnBalanceUpdated` is pushed best-effort after commit to group `child_{id}` after **every** server-side change to a child's balance or currency:

* after a committed `CREDIT`/`DEBIT` (§4), and
* after a currency change (§2.1.1) — no balance value changes, but the child dashboard must re-render the carried-over balance in the new denomination.

WebSocket authentication extracts `?access_token=` on `/hubs/*` via `JwtBearerEvents.OnMessageReceived` across `Firebase`/`FirebaseReal`, `TestFirebase`, and `Child` schemes. `LedgerHub.JoinChildGroup` verifies household/child ownership and the child's current `SecurityStamp`, and the client `LedgerHubService` automatically rejoins `child_{id}` groups on `Reconnected`.

## 8. Audit Logging Schema & Event Tracking

All administrative and security actions are saved to the append-only `AuditLog` table.

```csharp
public class AuditService : IAuditService
{
    private readonly PocketMoneyDbContext _db;

    public async Task LogAsync(Guid? householdId, string actorId, ActorType actorType, AuditEventType eventType, object? details, string ipAddress)
    {
        var log = new AuditLog
        {
            HouseholdId = householdId,
            ActorId = actorId,
            ActorType = actorType,
            EventType = eventType,
            DetailsJson = details != null ? JsonSerializer.Serialize(details) : null,
            IpAddress = ipAddress,
            CreatedAt = DateTimeOffset.UtcNow
        };

        _db.AuditLogs.Add(log);
        await _db.SaveChangesAsync();
    }
}

```

## 9. Input Validation & Sanitization Rules (SRS §9)

Validation runs in three layers: **UI**, **API boundary** (DTO validation before any domain logic) and **database** (EF constraints as a final net). The rules below are normative for V1.

### 9.1 Trimming & Whitespace

* Bad characters and code injection attempt must be rejected at both UI and API tiers.
* All user-supplied strings are `Trim()`-ed at model binding, before any other rule.
* Values that are empty or whitespace-only after trimming are rejected (`400`) for required fields.

### 9.2 Max Lengths & Allowed Characters

| Field | Max length | Allowed characters / format | Input/Display |
| --- | --- | --- | --- |
| Child `AccountId` | 5 (fixed) | `^[0-9A-HJKLMNPRTVWXYZ]{5}$` — uppercase only; lowercase input is normalized to uppercase before lookup | Display |
| Child / Parent `DisplayName` | 100 | Unicode letters, digits, space, `-`, `'`, `.` | Input/Display |
| Household `DisplayName` | 60 | Unicode letters, digits, space, `-`, `'`, `.` | Input/Display |
| `CurrencyKey` (§2.1.1) | ≤ `CurrencyType.KeyMaxLength` | Must resolve via `CurrencyType.Parse(key)`; unknown keys rejected with `400` | Input/Display |
| Transaction `Reason` | 255 | Free-form Unicode; control characters (C0, C1 `U+0080–U+009F`, DEL) and Unicode bidi override/isolate controls stripped; ordinary symbols (`✓`, `⬅`, `⌘`) preserved; emoji restricted to `Constants.Transaction.ReasonEmojiWhitelist` — non-whitelisted emoji stripped at the API boundary (authoritative); the client also strips them pre-submit for immediate feedback | Input/Display |
| PINs (child & parent) | 4 | Exactly 4 digits, `^\d{4}$` | Input |
| Invitation email | 320 | RFC-5322 shape; verified again by Firebase at acceptance | Input/Display |

### 9.3 Sanitization Posture

* No HTML, markup, or SQL interpretation is applied to stored values — they persist exactly as received (post-trim).
* All database access goes through EF Core parameterized queries; no string-concatenated SQL, so no SQL-injection escaping is needed.
* The Blazor client renders all user text as text (auto-escaped); no raw HTML injection point exists.

### 9.4 Decimal Precision Rules

* Transaction `amount` must be **strictly greater than 0** and ≤ 9,999,999,999.999 (fits `Decimal(13,3)`).
* The fractional scale of `amount` must not exceed the **child's currency** `DecimalDigits` (§2.1.1). Values violating this are **rejected with `400` — never silently rounded**.
* `remaining_after` is computed server-side from `current_balance ± amount`; the client's preview is display-only.

### 9.5 Trailing-Zero Display (Frontend)

* Balances and amounts are rendered with **exactly** the currency's `DecimalDigits` decimal places (e.g. `$5.00` for USD, `🪙5` for Point) and prefixed with the currency `Symbol`.
* Timeline rows are rendered in **their own** snapshotted currency (§2.1.1) — after a currency change, history shows old rows in the old denomination and the current balance in the new one.
* The API returns raw decimal values plus the resolved currency info; formatting is a client responsibility per SRS §9.

## 10. Multi-Tenant Enforcement Model (SRS §3.1)

`Household` is the sole tenant boundary. Enforcement is layered — no single layer is trusted alone:

1. **Token resolution:** the auth middleware resolves the caller's identity into `HouseholdId` (parents) or `ChildId + HouseholdId` (children) claims. Requests without a resolved household are rejected before reaching the endpoints.
2. **Query scoping:** every tenant-scoped entity (`parents`, `children`, `transactions`, `household_invitations`, `audit_logs`) is filtered by `household_id` via EF Core global query filters seeded from the resolved claims. A query that omits the filter must be an explicit, reviewed exception.
3. **Child session restriction:** child tokens additionally scope reads to their own `child_id`, and only read-only timeline/balance endpoints are exposed to child roles (FR-S2).
4. **Real-time:** `LedgerHub.JoinChildGroup` verifies household ownership of the requested `child_id` before adding the connection to the group.
5. **Global by design:** `login_attempts` and `ip_bans` are intentionally **not** tenant-scoped (SRS §4.4 note).

**Household deletion:** physical deletion of the tenant subtree (household, parents, children, transactions, invitations). `audit_logs` and global `login_attempts` survive deletion for auditing, per FR-P1.

### Out of Scope for V1

V1 will NOT implement the followings:

* PostgreSQL Row-Level Security (RLS)

## 11. Database Migration Strategy

Schema evolves via **EF Core Code-First migrations** (`PocketMoney.Persistence`). The database is never hand-edited; the migration history is the source of truth for schema state.

### 11.1 Conventions

* **One logical change = one migration.** Descriptive imperative names: `AddChildrenSecurityStamp`, `AddIpBanBanCount`.
* Applied migrations are **immutable**: a shipped migration is never edited or deleted. Wrong step → ship a corrective migration on top.
* **No `EnsureCreated()`** — only `Migrate()`.
* Every schema change — including index additions (e.g. the `(child_id, created_at DESC, id DESC)` timeline index) — goes through a migration.
* Migrations are applied in CI/CD at deploy time (or via an explicit release step), with a database backup taken immediately before.

### 11.2 Append-Only Table Protection

`transactions`, `login_attempts`, and `audit_logs` are append-only by design. Migrations touching them may:

* ✔ add columns (nullable or with a default backfill value)
* ✔ add indexes

…and may **never**:

* ✘ drop them, drop their columns, or truncate data
* ✘ rewrite historical values (e.g. recomputing `remaining_after`)

Any migration that must rename or retype a column on an append-only table is a review-required exception, done additively: add new column → backfill → switch reads → drop old column in a *later* migration.

### 11.3 Tenant Data & Deletion

* Household deletion (FR-P1) is **application logic**, not migration logic. Migrations never delete tenant data.
* FK cascade behavior for the household subtree is defined in EF entity configurations; migrations must not introduce cascades that could touch `audit_logs` or global tables.

### 11.4 Seed Data

* No production seed data. Fresh databases are structurally empty; households are created through the parent onboarding flow.
* Test environments may use a separate dev-only seeding tool — never part of the migration chain.

### 11.5 Verification

* Each new migration must run cleanly against both (a) a fresh database and (b) a copy of the current production schema — enforced in CI.
* Destructive-looking operations (`DropTable`, `DropColumn`) outside the append-only carve-outs in §11.2 require explicit reviewer sign-off in the PR.

## 12. Timeline Pagination (Keyset / Cursor)

Transaction volume grows unbounded (NFR-3 budgets 10,000 rows per child). Both the child timeline and parent views fetch **pages, never the full ledger**. Balances are unaffected — they come from the cached `current_balance`, not from scanning transactions.

### 12.1 Why Keyset, Not Offset

* **Concurrent inserts don't disturb paging.** A parent logging a transaction while a timeline is being scrolled cannot shift pages (offset paging would duplicate or skip rows).
* **Constant page cost.** Every page is an index range scan on `(child_id, created_at DESC, id DESC)` — the NFR-3 200ms budget holds at any depth.
* **Natural fit for infinite scroll** and for SignalR pushes, which prepend new rows at the top without invalidating the cursor below.

### 12.2 API Contract

```text
GET /api/v1/household/transactions?childId={id}&cursor={opaque}&pageSize=25

200 → {
  "items": [ ... up to pageSize rows ... ],
  "nextCursor": "..." | null
}
```

* **Filters first, then paging:** all §7.1 filters (`childId`, type, date range, amount range, reason search — case-insensitive substring) are applied **before** keyset paging; the cursor encodes the `(created_at, id)` of the last row *within the filtered set*, and must always be sent back with the same filter values.
* **Cursor:** opaque, URL-safe encoding of the `(created_at, id)` keyset of the **last row returned**. Clients treat it as a black box — never parsed, constructed, or cached across households.
* **First page:** omit `cursor`.
* **`pageSize`:** default `Constants.Timeline.DefaultPageSize` (25); values above `MaxPageSize` (100) are clamped server-side, invalid values rejected with `400`.
* **Ordering:** strictly `created_at DESC`, `id DESC` (tiebreaker for identical timestamps — required so pages never gap or duplicate).
* **No total count.** Keyset paging needs no `COUNT(*)`, and no UI element requires it.

### 12.3 End-of-History Signal (Client Stop Rule)

The server is the **sole authority** on whether more records exist. The client never probes, guesses, or counts.

* The server sets `"nextCursor": null` on the final page (including the case where the last page happens to be exactly full).
* **Client rule:** after rendering a page, if `nextCursor` is `null` the client:
  1. marks the timeline **exhausted** in local state,
  2. renders an explicit end affordance (e.g. "End of history"), and
  3. **permanently disables further fetches** for this timeline — scroll-to-bottom no longer triggers requests. This state persists until the timeline is reloaded from page 1.
* Conversely, a page with fewer than `pageSize` items is **not** itself the stop signal — only `nextCursor: null` is. (The server will also return `null` whenever the remainder was exhausted, so the two agree in practice.)
* Result: a child with 50 transactions loads exactly 2 pages and then never touches the server for that timeline again — no "just check if there's more" polling, ever.

### 12.4 SignalR Interaction

* Pushed `OnBalanceUpdated` transactions are **prepended** to the in-memory page 1 view; the active cursor (anchored deeper in history) is untouched.
* If the client is not on page 1 when a push arrives, it prepends a visible "new activity" marker rather than silently re-sorting the rendered list.

### 12.5 Client Behavior (Blazor WASM)

* Infinite scroll: fetch the next page when the user nears the bottom (intersection observer), one request in flight at a time.
* Both parent (per-child drill-down) and child timelines use the same endpoint and the same stop rule from §12.3.
* Page 1 and the exhausted-flag are kept in the per-child timeline state so tab switches and back-navigation don't refetch.

## 13. Testing Strategy

Four test projects (`tests/`) — each tier is tested with the strategy matching its risk profile. Non-E2E tests run in CI (`--filter "Category!=E2E"`) on every PR; Playwright E2E tests (`Category=E2E`) run against live non-Production environments via server-gated Test Auth (fail-fast and never registered in `Production`).

### 13.0 `PocketMoney.Global.Test` — Shared Primitive Tests

Covers `CurrencyType` auto-registration, parsing, and decimal digit constraints.

### 13.1 `PocketMoney.Application.Test` — Unit Tests (the core)

All business rules live in the Application tier and are tested **without a database** (in-memory fakes for repository interfaces):

* Base-31 Account ID generation: alphabet/length conformance, uniqueness-retry behavior
* Lockout ladder: 3 → 5 min, 6 → 15 min, 9 → permanent; counter resets on successful login
* IP-ban ladder: 10 failures in 24h → 1 day, then 7 days, then 30 days
* Transaction math: credit/debit balance updates, negative-balance rejection, `remaining_after` snapshot
* Parent cap: invite rejected at 2 parents or with a pending invitation; acceptance re-check race (§5)
* Currency: `CurrencyType.Parse` / `TryParse` resolution, per-child `DecimalDigits` enforcement, default-currency inheritance on child creation, currency-change carries balance numerically + snapshots ledger rows (§2.1.1)
* Input validation rules (§9): trim, max length, allowed-character whitelists, decimal-scale rejection

This project carries the highest coverage target — a bug here corrupts the ledger.

### 13.2 `PocketMoney.Api.Test` — Integration Tests

Run against a **real PostgreSQL** via Testcontainers (never mocked) so EF Core, migrations, and actual database constraints are exercised:

* Endpoint contract tests per §7.1, including error paths (`400`, `401`, `409`)
* Auth middleware: Firebase ID-token verification, child JWT + security-stamp rotation (§3.2)
* Household scoping: no session can read/write outside its own `household_id` (§10)
* Concurrency: two parallel debits against one child serialize to a correct result (§4)
* Timeline pagination contract: cursor stability, `nextCursor: null` end-of-history signal (§12)

### 13.3 `PocketMoney.Client.Test` — Blazor Component Tests (bUnit) & Playwright E2E

* **bUnit (`Unit/`):** PIN pad, Base-31 `AccountIdInput` normalization, `ChildrenHistory` retry & badge clearing, persistent inactivity timer (`pm_parent_locked`), `AppState.EnsureRestoredAsync()`, `ParentIdleUnlock` Sign out escape hatch, and timeline exhausted-flag stop rule (§12.3).
* **Playwright E2E (`E2E/`, `[Trait("Category", "E2E")]`):** Full end-to-end browser coverage of parent & child login (success and failure), onboarding, invitations, child CRUD, transactions, currency changes, lock/unlock, PIN resets, idle lock, reloads, and responsive layouts using non-Production server-gated Test Auth (activated per browser context via `pm-config.json` interception).

### 13.4 Frameworks & Packages

Test frameworks and libraries are listed in §1.5; versions are pinned centrally via `Directory.Packages.props` (§1.2).

## 14. Future Considerations

Recorded for post-V1 evaluation — out of scope for the MVP, no V1 work depends on them:

* **Owner claim in the parent token:** embed `isOwner` as a Firebase custom claim (Admin SDK `setCustomUserClaims`) so ownership can be enforced in auth middleware without a database lookup. V1 instead resolves ownership from the `parents` array of `GET /api/v1/household` (§7.1) — custom claims are baked at mint time, go stale between token refreshes, and would require a claim-sync path on every ownership-relevant change.
