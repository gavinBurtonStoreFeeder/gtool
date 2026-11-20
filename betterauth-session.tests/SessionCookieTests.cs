using FluentAssertions;
using Xunit;

namespace Gavin.Plugins.BetterAuthSession.Tests;

public class SessionCookieTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Max_age_sets_the_expiry_from_now()
    {
        var cookie = SessionCookie.FromSetCookieHeaders(
            ["better-auth.session_token=abc.sig; Max-Age=604800; Path=/; HttpOnly; SameSite=Lax"], Now);

        cookie.IsFound.Should().BeTrue();
        cookie.Name.Should().Be("better-auth.session_token");
        cookie.Value.Should().Be("abc.sig");
        cookie.CookieHeader.Should().Be("better-auth.session_token=abc.sig");
        cookie.ExpiresUtc.Should().Be(Now.AddDays(7));
        cookie.ExpiryText.Should().Be("2026-11-27 10:00:00 UTC");
    }

    [Fact]
    public void Expires_is_read_when_there_is_no_max_age()
    {
        var cookie = SessionCookie.FromSetCookieHeaders(
            ["__Secure-better-auth.session_token=x%2By; Expires=Fri, 27 Nov 2026 09:30:00 GMT; Secure"], Now);

        cookie.Name.Should().Be("__Secure-better-auth.session_token");
        cookie.Value.Should().Be("x%2By");
        cookie.ExpiresUtc.Should().Be(new DateTimeOffset(2026, 11, 27, 9, 30, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Max_age_wins_over_expires()
    {
        var cookie = SessionCookie.FromSetCookieHeaders(
            ["better-auth.session_token=v; Expires=Fri, 27 Nov 2026 09:30:00 GMT; Max-Age=60"], Now);

        cookie.ExpiresUtc.Should().Be(Now.AddSeconds(60));
    }

    [Fact]
    public void Other_cookies_and_cleared_session_cookies_are_skipped()
    {
        var cookie = SessionCookie.FromSetCookieHeaders(
        [
            "sf-mfa-pending=; Max-Age=0; Path=/",
            "better-auth.session_token=; Max-Age=0",
            "better-auth.dont_remember=true",
            "better-auth.session_token=stale; Max-Age=0",
            "better-auth.session_token=live; Max-Age=10",
        ], Now);

        cookie.Value.Should().Be("live");
    }

    [Fact]
    public void A_cookie_with_no_expiry_says_so()
    {
        var cookie = SessionCookie.FromSetCookieHeaders(["better-auth.session_token=v; Path=/"], Now);

        cookie.ExpiresUtc.Should().BeNull();
        cookie.ExpiryText.Should().StartWith("end of browser session");
    }

    [Fact]
    public void No_session_cookie_is_not_found()
    {
        SessionCookie.FromSetCookieHeaders(["better-auth.session_data=x"], Now).Should().BeSameAs(SessionCookie.NotFound);
    }
}
