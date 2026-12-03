using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Xunit;
using static Gavin.Plugins.BetterAuthSignIn.Tests.FakeIdentityProvider;

namespace Gavin.Plugins.BetterAuthSignIn.Tests;

public class BetterAuthFlowTests
{
    private static SignInOutcome.Refused Refused(SignInOutcome outcome) => outcome.Should().BeOfType<SignInOutcome.Refused>().Subject;

    [Fact]
    public async Task ATimeoutIsRefusedAsATimeoutWithItsCause()
    {
        var provider = new FakeIdentityProvider().On("/sign-in/email", _ => throw new TaskCanceledException("gave up", new TimeoutException("slow provider")));

        var refused = Refused(await Run(provider));

        refused.Step.Should().Be(BetterAuthFlow.SIGN_IN_STEP);
        refused.Error.Should().Be("timeout");
        refused.Description.Should().Contain("slow provider");
    }

    [Fact]
    public async Task ACancellationIsNotReportedAsATimeout()
    {
        var provider = new FakeIdentityProvider().On("/sign-in/email", _ => throw new TaskCanceledException("stopped by caller"));

        var refused = Refused(await Run(provider));

        refused.Error.Should().Be("cancelled");
        refused.Description.Should().Contain("stopped by caller");
    }

    [Fact]
    public async Task ConsentIsSkippedWhenAuthoriseGoesStraightToTheRedirect()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(asLocationHeader: false).WithTokenIssued("jwt-1");

        var outcome = await Run(provider);

        outcome.Should().Be(new SignInOutcome.Succeeded("jwt-1"));
        provider.Received("/oauth2/consent").Should().BeFalse();
    }

    [Fact]
    public async Task RedirectInALocationHeaderIsFollowedTheSameAsOneInTheBody()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(asLocationHeader: true).WithTokenIssued("jwt-2");

        var outcome = await Run(provider);

        outcome.Should().Be(new SignInOutcome.Succeeded("jwt-2"));
    }

    [Fact]
    public async Task ConsentPageIsAcceptedWithTheOauthQueryAndTheCookie()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToConsent().WithConsentGranting().WithTokenIssued("jwt-3");

        var outcome = await Run(provider);

        outcome.Should().Be(new SignInOutcome.Succeeded("jwt-3"));
        var consent = provider.Single("/oauth2/consent");
        consent.Headers["Cookie"].Should().Be(COOKIE);
        using var body = JsonDocument.Parse(consent.Body);
        body.RootElement.GetProperty("accept").GetBoolean().Should().BeTrue();
        body.RootElement.GetProperty("scope").GetString().Should().Be("openid profile email offline_access");
        body.RootElement.GetProperty("oauth_query").GetString().Should().Be("client_id=app&scope=openid&sig=xyz");
    }

    [Fact]
    public async Task SignInPostsCredentialsWithAnOriginForTheAuthority()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false).WithTokenIssued("jwt");

        await Run(provider);

        var signIn = provider.Single("/sign-in/email");
        signIn.Method.Should().Be(HttpMethod.Post);
        signIn.Headers["Origin"].Should().Be("http://localhost:3000");
        using var body = JsonDocument.Parse(signIn.Body);
        body.RootElement.GetProperty("email").GetString().Should().Be("kaaj@example.com");
    }

    [Fact]
    public async Task AuthoriseSendsPkceStateResourceAndTheCookie()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false).WithTokenIssued("jwt");

        await Run(provider);

        var authorise = provider.Single("/oauth2/authorize");
        authorise.Headers["Cookie"].Should().Be(COOKIE);
        var query = RedirectReader.ParseQuery(authorise.Query);
        query["response_type"].Should().Be("code");
        query["client_id"].Should().Be("app-client");
        query["redirect_uri"].Should().Be(RedirectUri.ToString());
        query["code_challenge_method"].Should().Be("S256");
        query["resource"].Should().Be("http://localhost:60448");
        query["state"].Should().NotBeNullOrEmpty();
        query["scope"].Should().Be("openid profile email offline_access");
    }

    [Fact]
    public async Task TokenExchangeSendsTheVerifierThatMatchesTheChallengeAndTheSecretInTheBody()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false).WithTokenIssued("jwt");

        await Run(provider);

        var challenge = RedirectReader.ParseQuery(provider.Single("/oauth2/authorize").Query)["code_challenge"];
        var form = RedirectReader.ParseQuery(provider.Single("/oauth2/token").Body);
        form["grant_type"].Should().Be("authorization_code");
        form["code"].Should().Be("the-code");
        form["redirect_uri"].Should().Be(RedirectUri.ToString());
        form["client_id"].Should().Be("app-client");
        form["client_secret"].Should().Be("very-secret-value");
        form["resource"].Should().Be("http://localhost:60448");
        Pkce.FromVerifier(form["code_verifier"]).Challenge.Should().Be(challenge);
    }

    [Fact]
    public async Task ResourceIsOmittedFromBothRequestsWhenNotGiven()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false).WithTokenIssued("jwt");

        await Run(provider, Request(resource: null));

        RedirectReader.ParseQuery(provider.Single("/oauth2/authorize").Query).Should().NotContainKey("resource");
        RedirectReader.ParseQuery(provider.Single("/oauth2/token").Body).Should().NotContainKey("resource");
    }

    [Fact]
    public async Task WrongPasswordRefusesAtSignInAndNothingFurtherIsCalled()
    {
        var provider = new FakeIdentityProvider().On("/sign-in/email", _ => Json(HttpStatusCode.Unauthorized, "{\"code\":\"INVALID_EMAIL_OR_PASSWORD\",\"message\":\"Invalid email or password\"}"));

        var refused = Refused(await Run(provider));

        refused.Step.Should().Be(BetterAuthFlow.SIGN_IN_STEP);
        refused.Error.Should().Be("INVALID_EMAIL_OR_PASSWORD");
        refused.Description.Should().Be("Invalid email or password");
        provider.Requests.Should().HaveCount(1);
    }

    [Fact]
    public async Task APersonaNeedingMfaIsReportedAsSuch()
    {
        var provider = new FakeIdentityProvider().On("/sign-in/email", _ => Json(HttpStatusCode.OK, "{\"twoFactorRedirect\":true}"));

        var refused = Refused(await Run(provider));

        refused.MfaRequired.Should().BeTrue();
        refused.Step.Should().Be(BetterAuthFlow.SIGN_IN_STEP);
        refused.Error.Should().Be("mfa_required");
        provider.Received("/oauth2/authorize").Should().BeFalse();
    }

    [Fact]
    public async Task AuthoriseRefusalIsReportedWithBetterAuthsWords()
    {
        var provider = new FakeIdentityProvider().WithSignIn().On("/oauth2/authorize", _ => Json(HttpStatusCode.BadRequest, "{\"error\":\"invalid_client\",\"error_description\":\"client not found\"}"));

        var refused = Refused(await Run(provider));

        refused.Step.Should().Be(BetterAuthFlow.AUTHORISE_STEP);
        refused.Error.Should().Be("invalid_client");
        refused.Description.Should().Be("client not found");
    }

    [Fact]
    public async Task AuthoriseRedirectCarryingAnErrorIsARefusal()
    {
        var provider = new FakeIdentityProvider().WithSignIn().On("/oauth2/authorize", _ => UrlBody($"{RedirectUri}?error=invalid_scope&error_description=bad+scope"));

        var refused = Refused(await Run(provider));

        refused.Step.Should().Be(BetterAuthFlow.AUTHORISE_STEP);
        refused.Error.Should().Be("invalid_scope");
        refused.Description.Should().Be("bad scope");
    }

    [Fact]
    public async Task RedirectToALoginPageIsAnUnexpectedRedirect()
    {
        var provider = new FakeIdentityProvider().WithSignIn().On("/oauth2/authorize", _ => UrlBody("http://localhost:3000/login?x=1"));

        var refused = Refused(await Run(provider));

        refused.Step.Should().Be(BetterAuthFlow.AUTHORISE_STEP);
        refused.Error.Should().Be("unexpected_redirect");
    }

    [Fact]
    public async Task ConsentForbiddenForAnotherAccountsAppIsARefusalAtConsent()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToConsent()
            .On("/oauth2/consent", _ => Json(HttpStatusCode.Forbidden, "{\"error\":\"access_denied\",\"error_description\":\"This app belongs to another StoreFeeder account.\"}"));

        var refused = Refused(await Run(provider));

        refused.Step.Should().Be(BetterAuthFlow.CONSENT_STEP);
        refused.Error.Should().Be("access_denied");
        refused.Description.Should().Be("This app belongs to another StoreFeeder account.");
        provider.Received("/oauth2/token").Should().BeFalse();
    }

    [Fact]
    public async Task ConsentAnswerWithoutACodeIsARefusalAtConsent()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToConsent()
            .On("/oauth2/consent", _ => UrlBody($"{RedirectUri}?state=whatever"));

        var refused = Refused(await Run(provider));

        refused.Step.Should().Be(BetterAuthFlow.CONSENT_STEP);
    }

    [Fact]
    public async Task AMismatchedStateRefusesBeforeTheCodeIsExchanged()
    {
        var provider = new FakeIdentityProvider().WithSignIn().On("/oauth2/authorize", _ => UrlBody($"{RedirectUri}?code=c&state=someone-elses"));

        var refused = Refused(await Run(provider));

        refused.Step.Should().Be(BetterAuthFlow.STATE_STEP);
        refused.Error.Should().Be("state_mismatch");
        provider.Received("/oauth2/token").Should().BeFalse();
    }

    [Fact]
    public async Task ARedirectWithNoStateAtAllIsAMismatch()
    {
        var provider = new FakeIdentityProvider().WithSignIn().On("/oauth2/authorize", _ => UrlBody($"{RedirectUri}?code=c"));

        Refused(await Run(provider)).Step.Should().Be(BetterAuthFlow.STATE_STEP);
    }

    [Fact]
    public async Task TokenRefusalIsReportedAtTheTokenStep()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false)
            .On("/oauth2/token", _ => Json(HttpStatusCode.BadRequest, "{\"error\":\"invalid_client\",\"error_description\":\"bad secret\"}"));

        var refused = Refused(await Run(provider));

        refused.Step.Should().Be(BetterAuthFlow.TOKEN_STEP);
        refused.Error.Should().Be("invalid_client");
        refused.Description.Should().Be("bad secret");
    }

    [Fact]
    public async Task TokenAnswerWithoutAnAccessTokenIsARefusal()
    {
        var provider = new FakeIdentityProvider().WithSignIn().WithAuthoriseRedirectingToCode(false)
            .On("/oauth2/token", _ => Json(HttpStatusCode.OK, "{\"id_token\":\"x\"}"));

        Refused(await Run(provider)).Step.Should().Be(BetterAuthFlow.TOKEN_STEP);
    }

    [Fact]
    public async Task AnErrorWithNoJsonIsReportedByItsStatus()
    {
        var provider = new FakeIdentityProvider().On("/sign-in/email", _ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>bad gateway</html>") });

        var refused = Refused(await Run(provider));

        refused.Error.Should().Be("http_502");
        refused.Description.Should().BeNull();
    }

    [Fact]
    public async Task AnUnreachableProviderIsARefusalNamingTheStepNotACrash()
    {
        var provider = new FakeIdentityProvider().WithSignIn().On("/oauth2/authorize", _ => throw new HttpRequestException("connection refused"));

        var refused = Refused(await Run(provider));

        refused.Step.Should().Be(BetterAuthFlow.AUTHORISE_STEP);
        refused.Error.Should().Be("unreachable");
    }

    [Fact]
    public void TheRequestAndSuccessNeverPrintSecrets()
    {
        var text = Request().ToString() + new SignInOutcome.Succeeded("jwt-secret-token");

        text.Should().NotContain("hunter2-password").And.NotContain("very-secret-value").And.NotContain("jwt-secret-token");
    }
}
