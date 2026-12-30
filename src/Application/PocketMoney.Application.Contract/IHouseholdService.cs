using PocketMoney.Application.Model.Households;

namespace PocketMoney.Application.Contract;

/// <summary>
/// Household operations for authenticated parents (API Spec §3, §4.1).
/// The Firebase UID/email are resolved from the verified ID token by the API
/// layer; <see cref="GetOrCreateAsync"/> doubles as Auto-Registration
/// (SDS §7.1.2 — a household is created on the parent's first sign-in).
/// </summary>
public interface IHouseholdService
{
    /// <summary>
    /// GET /household payload with Auto-Registration (SDS §7.1.2):
    /// unknown UID + no matching invitation → new household (owner);
    /// unknown UID + pending invitation for the VERIFIED email → joined;
    /// unknown UID + pending invitation but email NOT verified →
    /// <see cref="GetHouseholdResult.EmailNotVerified"/>, nothing created (C1).
    /// </summary>
    Task<GetHouseholdResult> GetOrCreateAsync(string firebaseUid, string? email, bool emailVerified, string ipAddress, CancellationToken ct = default);

    Task<UpdateSettingsResult> UpdateSettingsAsync(string firebaseUid, string? displayName, string? defaultCurrencyKey, string ipAddress, CancellationToken ct = default);

    Task<DeleteHouseholdResult> DeleteAsync(string firebaseUid, string ipAddress, CancellationToken ct = default);

    Task<SetParentPinResult> SetMyPinAsync(string firebaseUid, string? currentPin, string? newPin, string ipAddress, CancellationToken ct = default);

    Task<VerifyParentPinResult> VerifyMyPinAsync(string firebaseUid, string? pin, string ipAddress, CancellationToken ct = default);
}

/// <summary>
/// Tracks consecutive failed Parent Lock PIN verifications per parent UID so
/// idle-unlock cannot be brute-forced across all 10,000 4-digit PINs (M9).
/// </summary>
public interface IParentPinAttemptLimiter
{
    DateTimeOffset? GetLockedUntil(string parentUid, DateTimeOffset now);
    DateTimeOffset? RecordFailure(string parentUid, DateTimeOffset now);
    void Reset(string parentUid);
}

/// <summary>GET /household outcomes (API Spec §3.2, code review v01.1.0 C1).</summary>
public abstract record GetHouseholdResult
{
    public sealed record Ok(HouseholdResponse Household) : GetHouseholdResult;

    /// <summary>
    /// 403 email_not_verified — the caller's email matches a pending
    /// invitation but Firebase has not verified it. No household is created.
    /// </summary>
    public sealed record EmailNotVerified : GetHouseholdResult;
}

/// <summary>PUT /household/settings outcomes (API Spec §3.3).</summary>
public abstract record UpdateSettingsResult
{
    public sealed record Ok(HouseholdResponse Household) : UpdateSettingsResult;
    public sealed record ValidationFailed(string Detail) : UpdateSettingsResult;
    /// <summary>Parent row missing — protocol violation (GET auto-registers first).</summary>
    public sealed record ParentUnknown : UpdateSettingsResult;
}

/// <summary>DELETE /household outcomes (API Spec §3.4).</summary>
public abstract record DeleteHouseholdResult
{
    public sealed record Deleted : DeleteHouseholdResult;
    public sealed record OwnerOnly : DeleteHouseholdResult;
    public sealed record ParentUnknown : DeleteHouseholdResult;
}

/// <summary>PUT /household/parents/me/pin outcomes (API Spec §4.1).</summary>
public abstract record SetParentPinResult
{
    public sealed record Ok : SetParentPinResult;
    public sealed record ValidationFailed(string Detail) : SetParentPinResult;
    /// <summary>401 — currentPin does not match the stored hash.</summary>
    public sealed record InvalidCredentials : SetParentPinResult;
    public sealed record ParentUnknown : SetParentPinResult;
}

/// <summary>POST /household/parents/me/pin/verify outcomes (code review v01.1.0 M9).</summary>
public abstract record VerifyParentPinResult
{
    public sealed record Ok : VerifyParentPinResult;
    public sealed record ValidationFailed(string Detail) : VerifyParentPinResult;
    /// <summary>401 — supplied PIN does not match the stored hash.</summary>
    public sealed record InvalidCredentials : VerifyParentPinResult;
    /// <summary>409 — parent has not configured a Parent Lock PIN yet.</summary>
    public sealed record PinNotSet : VerifyParentPinResult;
    /// <summary>423 — too many consecutive failed verification attempts; retry after <see cref="LockedUntil"/>.</summary>
    public sealed record Locked(DateTimeOffset LockedUntil) : VerifyParentPinResult;
    public sealed record ParentUnknown : VerifyParentPinResult;
}
