using System.Net;
using System.Security.Claims;
using Bladehero.Telegram.Platform.Hub;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Telegram.Bot;

namespace Bladehero.Telegram.Platform.Testing.Tests;

// The app's side of the one sign-in: the start's state cookie, the callback's checks, the return path and the sign-out
// frame. The fake Telegram plays the hub and the delegate's redeem.
public sealed class DelegateSignInTests : IAsyncLifetime
{
    private const long Nick = 7_000_000_001;
    private const long Kate = 7_000_000_002;
    private const string Session = "__Host-gym";
    private const string StateCookie = "__Host-gym-family";

    private readonly FakeBotApi _hub = new() { HubSlug = "gym" };
    private Gym _gym = null!;

    public async Task InitializeAsync() => _gym = await Gym.StartAsync(_hub);

    public async Task DisposeAsync() => await _gym.DisposeAsync();

    [Fact]
    public async Task ThroughTheDelegate_APersonShouldBeSignedIn_AndLandOnThePageTheyWanted()
    {
        // Arrange
        var (cookie, state) = await _gym.StartAsync("/week/3");

        // Act
        using var back = await _gym.CallbackAsync(cookie, state, _hub.IssueSignInCode(Nick, state));

        // Assert
        back.StatusCode.Should().Be(HttpStatusCode.Redirect);
        back.Headers.Location!.OriginalString.Should().Be("/week/3");
        SetCookies(back).Should().Contain(line => line.StartsWith($"{Session}=", StringComparison.Ordinal));
        SetCookies(back)
            .Should()
            .Contain(line => line.StartsWith($"{StateCookie}=;", StringComparison.Ordinal), "the state is used once");
        _gym.SignedIn.Should().Equal(new DelegateSignInPerson(Nick, "home"));
    }

    [Fact]
    public async Task WithoutTheStateCookie_TheCallbackShouldRefuse()
    {
        // Arrange
        var (_, state) = await _gym.StartAsync("/");

        // Act
        using var back = await _gym.CallbackAsync(cookie: null, state, _hub.IssueSignInCode(Nick, state));

        // Assert
        ShouldHaveFailed(back);
    }

    [Fact]
    public async Task WithAnotherStartsStateCookie_TheCallbackShouldRefuse()
    {
        // Arrange: a code made for the attacker's own start, put into the victim's browser.
        var (victims, _) = await _gym.StartAsync("/");
        var (attackersCookie, attackers) = await _gym.StartAsync("/");
        var code = _hub.IssueSignInCode(Nick, attackers);

        // Act
        using var back = await _gym.CallbackAsync(victims, attackers, code);

        // Assert: refused before the redeem, so the code is still good with its own cookie.
        ShouldHaveFailed(back);
        using var own = await _gym.CallbackAsync(attackersCookie, attackers, code);
        own.Headers.Location!.OriginalString.Should().Be("/");
    }

    [Theory]
    [InlineData("//evil.example/x")]
    [InlineData("/\\evil.example")]
    [InlineData("https://evil.example/")]
    [InlineData("/api/x")]
    [InlineData("/week\u0001")]
    public async Task AReturnPathOutsideTheAppsPages_ShouldLandOnTheRoot(string wanted)
    {
        // Arrange
        var (cookie, state) = await _gym.StartAsync(wanted);

        // Act
        using var back = await _gym.CallbackAsync(cookie, state, _hub.IssueSignInCode(Nick, state));

        // Assert
        back.StatusCode.Should().Be(HttpStatusCode.Redirect);
        back.Headers.Location!.OriginalString.Should().Be("/");
        _gym.SignedIn.Should().ContainSingle();
    }

    [Fact]
    public async Task APersonTheAppRefuses_ShouldLandOnTheFailedPage_WithNoSession()
    {
        // Arrange
        var (cookie, state) = await _gym.StartAsync("/");

        // Act
        using var back = await _gym.CallbackAsync(cookie, state, _hub.IssueSignInCode(Kate, state));

        // Assert
        ShouldHaveFailed(back);
    }

    [Theory]
    [InlineData("same-site", "iframe", HttpStatusCode.OK)]
    [InlineData("same-origin", "iframe", HttpStatusCode.OK)]
    [InlineData("cross-site", "iframe", HttpStatusCode.Forbidden)]
    [InlineData("none", "iframe", HttpStatusCode.Forbidden)]
    [InlineData(null, "iframe", HttpStatusCode.Forbidden)]
    [InlineData("same-site", "document", HttpStatusCode.Forbidden)]
    public async Task SignOut_ShouldTakeOnlyAFrameFromTheSameSite(string? site, string dest, HttpStatusCode expected)
    {
        // Arrange
        using var request = new HttpRequestMessage(HttpMethod.Get, DelegateSignIn.SignOutPath);
        if (site is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", site);
        }

        request.Headers.Add("Sec-Fetch-Dest", dest);

        // Act
        using var response = await _gym.Client.SendAsync(request);

        // Assert
        response.StatusCode.Should().Be(expected);
        _gym.SignedOut.Should().Be(expected == HttpStatusCode.OK ? 1 : 0);
    }

    private void ShouldHaveFailed(HttpResponseMessage back)
    {
        back.StatusCode.Should().Be(HttpStatusCode.Redirect);
        back.Headers.Location!.OriginalString.Should().Be(DelegateSignIn.FailedPath);
        SetCookies(back).Should().NotContain(line => line.StartsWith($"{Session}=", StringComparison.Ordinal));
    }

    private static IEnumerable<string> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var lines) ? lines : [];

    private sealed class Gym : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private Gym(WebApplication app)
        {
            _app = app;
            Client = app.GetTestClient();
        }

        public HttpClient Client { get; }

        public List<DelegateSignInPerson> SignedIn { get; } = [];

        public int SignedOut { get; private set; }

        public static async Task<Gym> StartAsync(FakeBotApi hub)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["DelegateSignIn:Site"] = "https://family.test",
                    ["DelegateSignIn:Url"] = "http://family:8080",
                    ["DelegateSignIn:App"] = "gym",
                }
            );
            builder.Services.AddSingleton<ITelegramBotClient>(hub.CreateClient());
            builder.Services.AddDelegateSignIn(builder.Configuration.GetSection("DelegateSignIn"));
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
            builder
                .Services.AddHttpClient(DelegateSignInFormat.RedeemClient)
                .ConfigurePrimaryHttpMessageHandler(hub.CreateHandler);
            builder
                .Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(options => options.Cookie.Name = Session);

            var app = builder.Build();
            Gym? gym = null;
            app.UseAuthentication();
            app.MapDelegateSignIn(
                async (person, http, _) =>
                {
                    if (person.TelegramId != Nick)
                    {
                        return false;
                    }

                    gym!.SignedIn.Add(person);
                    await http.SignInAsync(
                        new ClaimsPrincipal(new ClaimsIdentity([new Claim("telegram_id", "1")], "Telegram"))
                    );
                    return true;
                },
                http =>
                {
                    gym!.SignedOut++;
                    return http.SignOutAsync();
                }
            );
            await app.StartAsync();
            gym = new Gym(app);
            return gym;
        }

        // The state cookie as the browser would send it back, and the state the delegate was sent.
        public async Task<(string Cookie, string State)> StartAsync(string wanted)
        {
            using var started = await Client.GetAsync(
                $"{DelegateSignIn.StartPath}?{DelegateSignIn.ReturnParameter}={Uri.EscapeDataString(wanted)}"
            );
            started.StatusCode.Should().Be(HttpStatusCode.Redirect);
            var location = started.Headers.Location!;
            location.GetLeftPart(UriPartial.Path).Should().Be("https://family.test/sso/authorize");
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query);
            query["app"].ToString().Should().Be("gym");
            var state = query["state"].ToString();
            state.Should().MatchRegex("^[A-Za-z0-9_-]{43}$");
            var cookie = SetCookies(started)
                .Single(line => line.StartsWith($"{StateCookie}=", StringComparison.Ordinal));
            return (cookie[..cookie.IndexOf(';', StringComparison.Ordinal)], state);
        }

        public async Task<HttpResponseMessage> CallbackAsync(string? cookie, string state, string code)
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{DelegateSignIn.CallbackPath}?code={Uri.EscapeDataString(code)}&state={Uri.EscapeDataString(state)}"
            );
            if (cookie is not null)
            {
                request.Headers.Add("Cookie", cookie);
            }

            return await Client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.DisposeAsync();
        }
    }
}
