using System.Security.Claims;
using FluentAssertions;
using PocketMoney.Authentication;
using Xunit;

namespace PocketMoney.Application.Test;

public class FirebaseClaimsTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("False", false)]
    [InlineData("1", false)]
    [InlineData("yes", false)]
    [InlineData("", false)]
    public void IsEmailVerified_parses_claim_strictly(string claimValue, bool expected)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(FirebaseAuthDefaults.UserIdClaim, "uid-1"),
            new Claim(FirebaseAuthDefaults.EmailVerifiedClaim, claimValue),
        ], FirebaseAuthDefaults.Scheme));

        FirebaseClaims.IsEmailVerified(principal).Should().Be(expected);
    }

    [Fact]
    public void IsEmailVerified_returns_false_when_claim_is_absent()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(FirebaseAuthDefaults.UserIdClaim, "uid-1"),
            new Claim(FirebaseAuthDefaults.EmailClaim, "invitee@test.local"),
        ], FirebaseAuthDefaults.Scheme));

        FirebaseClaims.IsEmailVerified(principal)
            .Should().BeFalse("missing email_verified claims must fail closed");
    }
}
