using System.Text.RegularExpressions;
using PocketMoney.Global;

namespace PocketMoney.Application;

/// <summary>
/// Input validation rules, SDS §9 (normative for V1). All strings arrive
/// already trimmed by the caller (SDS §9.1).
/// </summary>
public static partial class InputValidation
{
    /// <summary>PINs (child &amp; parent): exactly 4 digits (SDS §9.2).</summary>
    public static bool IsValidPin(string? pin) =>
        pin is not null && pin.Length == 4 && pin.All(char.IsDigit);

    /// <summary>
    /// Display names (SDS §9.2): Unicode letters, digits, space, '-', ''', '.'.
    /// Caller enforces the length cap (household 60 / person 100).
    /// </summary>
    public static bool IsValidDisplayName(string value) =>
        value.Length > 0 && value.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '\'' or '.');

    /// <summary>
    /// Invitation/parent email (SDS §9.2): ≤ 320, RFC-5322 shape.
    /// Deliberately a shape check — Firebase re-verifies the address at
    /// acceptance; an SMTP-level validation is out of scope for V1.
    /// </summary>
    public static bool IsValidEmail(string? email) =>
        email is not null
        && email.Length > 0
        && email.Length <= Constants.Parent.EmailMaxLength
        && EmailShape().IsMatch(email);

    /// <summary>
    /// Transaction amount (SDS §9.4): strictly positive, ≤ 9,999,999,999.999,
    /// fractional scale ≤ the child's currency DecimalDigits — rejected, never
    /// rounded.
    /// </summary>
    public const decimal MaxTransactionAmount = 9_999_999_999.999m;

    public static bool IsValidTransactionAmount(decimal amount, byte currencyDecimalDigits)
    {
        if (amount <= 0 || amount > MaxTransactionAmount)
            return false;

        // Scale check: amount * 10^digits must be integral.
        var scaled = decimal.Round(amount, currencyDecimalDigits);
        return scaled == amount;
    }

    /// <summary>
    /// Transaction reason sanitization (SDS §9.2): control characters
    /// (U+0000–U+001F, U+007F) stripped; emoji restricted to
    /// <see cref="Constants.Transaction.ReasonEmojiWhitelist"/> — non-whitelisted
    /// emoji are stripped at the API boundary.
    /// </summary>
    public static string SanitizeReason(string raw)
    {
        var sb = new System.Text.StringBuilder(raw.Length);
        var i = 0;

        while (i < raw.Length)
        {
            var cp = char.ConvertToUtf32(raw, i);
            var len = i + 1 < raw.Length && char.IsSurrogatePair(raw[i], raw[i + 1]) ? 2 : 1;

            // A trailing variation selector belongs to this grapheme —
            // consume it with the base and normalize it away on output.
            var seqLen = len;
            if (i + len < raw.Length && raw[i + len] == '\uFE0F')
                seqLen += 1;

            // L10 + SDS §9.2: Strip C0 controls (U+0000–U+001F), DEL/C1 controls
            // (U+007F–U+009F), ZWJ/VS-16, and bidirectional override/embedding/isolate
            // format characters (U+061C, U+200E–U+200F, U+202A–U+202E, U+2066–U+2069).
            if (IsStrippedControlOrFormatCodepoint(cp))
            {
                i += seqLen;
                continue;
            }

            if (IsEmojiCodepoint(cp))
            {
                if (WhitelistedReasonEmojis.Contains(cp))
                    sb.Append(raw, i, len); // keep base, drop variation selector
                // Non-whitelisted emoji: strip.
                i += seqLen;
                continue;
            }

            sb.Append(raw, i, len);
            i += len;
        }

        return sb.ToString().Trim();
    }

    private static bool IsStrippedControlOrFormatCodepoint(int cp) =>
        cp <= 0x1F
        || cp is >= 0x7F and <= 0x9F
        || cp is 0x061C or 0x200D or 0x200E or 0x200F or 0xFE0F
        || cp is >= 0x202A and <= 0x202E
        || cp is >= 0x2066 and <= 0x2069;

    /// <summary>
    /// Unicode emoji presentation &amp; pictograph blocks (UTS #51, L10).
    /// Narrowed in BMP blocks so ordinary text symbols such as <c>✓</c> (U+2713),
    /// <c>⬅</c> (U+2B05), and <c>⌘</c> (U+2318) are preserved while emoji
    /// pictographs (<c>✅</c> U+2705, <c>👿</c> U+1F47F, etc.) are checked against
    /// <see cref="WhitelistedReasonEmojis"/>.
    /// </summary>
    private static bool IsEmojiCodepoint(int cp) =>
        cp is >= 0x1F000 and <= 0x1FAFF                       // supplementary pictographs, emoticons, symbols, skin-tones
        || cp is >= 0x2600 and <= 0x26FF                      // misc symbols (☀ ☺ ⚽ …)
        || cp is 0x231A or 0x231B or (>= 0x23E9 and <= 0x23FA)// watch, hourglass, media/alarm clocks (⏰ …; excludes ⌘ U+2318)
        || cp is 0x2B50 or 0x2B55                             // ⭐ ⭕ (excludes plain arrows such as ⬅ U+2B05)
        || cp is 0x2702 or 0x2705 or (>= 0x2708 and <= 0x270F)
            or 0x2712 or 0x2714 or 0x2716 or 0x271D or 0x2721
            or 0x2728 or 0x2733 or 0x2734 or 0x2744 or 0x2747
            or 0x274C or 0x274E or (>= 0x2753 and <= 0x2755)
            or 0x2757 or 0x2763 or 0x2764 or (>= 0x2795 and <= 0x2797)
            or 0x27A1 or 0x27B0 or 0x27BF;                    // dingbat emoji (✅ ✏ ✨ ❌ ❤ …; excludes plain ✓ U+2713)

    /// <summary>Base codepoints of the whitelist, variation selectors excluded.</summary>
    private static readonly HashSet<int> WhitelistedReasonEmojis = BuildWhitelist();

    private static HashSet<int> BuildWhitelist()
    {
        var set = new HashSet<int>();
        var s = Constants.Transaction.ReasonEmojiWhitelist;
        for (var i = 0; i < s.Length;)
        {
            var cp = char.ConvertToUtf32(s, i);
            if (cp is not (0xFE0F or 0x200D))
                set.Add(cp);
            i += char.IsSurrogatePair(s, i) ? 2 : 1;
        }
        return set;
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex EmailShape();
}
