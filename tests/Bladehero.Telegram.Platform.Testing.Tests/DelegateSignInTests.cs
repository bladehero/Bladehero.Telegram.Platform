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
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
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

    [Fact]
    public async Task AReturnPathWithLettersBeyondAscii_ShouldGoBackEscaped()
    {
        // Arrange
        var (cookie, state) = await _gym.StartAsync("/exercise/Жим?q=ü#top");

        // Act
        using var back = await _gym.CallbackAsync(cookie, state, _hub.IssueSignInCode(Nick, state));

        // Assert: a Location must be ASCII, or Kestrel answers 500 after the code was spent.
        back.StatusCode.Should().Be(HttpStatusCode.Redirect);
        back.Headers.Location!.OriginalString.Should().Be("/exercise/%D0%96%D0%B8%D0%BC?q=%C3%BC#top");
    }

    [Fact]
    public async Task AFullLog_ShouldHoldNoCodeAndNoState()
    {
        // Arrange
        var logs = new LogLines();
        await using var gym = await Gym.StartAsync(_hub, logs);
        var (cookie, state) = await gym.StartAsync("/week");
        var code = _hub.IssueSignInCode(Nick, state);

        // Act
        using var back = await gym.CallbackAsync(cookie, state, code);

        // Assert
        back.Headers.Location!.OriginalString.Should().Be("/week");
        logs.Lines.Should().Contain(line => line.Contains("signed in", StringComparison.Ordinal));
        logs.Lines.Should().NotContain(line => line.Contains(code, StringComparison.Ordinal));
        logs.Lines.Should().NotContain(line => line.Contains(state, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PastTheLimitFromOneAddress_TheCallbackShouldRefuse_WithoutRedeeming()
    {
        // Arrange: the minute's callbacks used up by junk.
        for (var junk = 0; junk < DelegateSignIn.CallbacksPerMinute; junk++)
        {
            using var refused = await _gym.CallbackAsync(cookie: null, "state", "code");
            ShouldHaveFailed(refused);
        }

        var (cookie, state) = await _gym.StartAsync("/week");

        // Act
        using var back = await _gym.CallbackAsync(cookie, state, _hub.IssueSignInCode(Nick, state));

        // Assert
        ShouldHaveFailed(back);
        _gym.SignedIn.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutABot_TheAppShouldBuildInDevelopment_WithTheOneSignInOff()
    {
        // Arrange: the settings set, but no bot, so no hub key; Development validates every service when built.
        var builder = WebApplication.CreateSlimBuilder(
            new WebApplicationOptions { EnvironmentName = Environments.Development }
        );
        builder.WebHost.UseTestServer();
        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateOnBuild = true;
            options.ValidateScopes = true;
        });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["DelegateSignIn:Site"] = "https://family.test",
                ["DelegateSignIn:Url"] = "http://family:8080",
                ["DelegateSignIn:App"] = "gym",
            }
        );
        builder.Services.AddDelegateSignIn(builder.Configuration.GetSection("DelegateSignIn"));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();

        // Act
        await using var app = builder.Build();
        app.MapDelegateSignIn((_, _, _) => Task.FromResult(true), _ => Task.CompletedTask);
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var start = await client.GetAsync($"{DelegateSignIn.StartPath}?{DelegateSignIn.ReturnParameter}=%2F");
        using var back = await client.GetAsync($"{DelegateSignIn.CallbackPath}?code=code&state=state");

        // Assert
        app.Services.GetRequiredService<IOptions<DelegateSignInOptions>>().Value.IsOn.Should().BeFalse();
        start.Headers.Location!.OriginalString.Should().Be(DelegateSignIn.FailedPath);
        back.Headers.Location!.OriginalString.Should().Be(DelegateSignIn.FailedPath);
    }

    [Theory]
    [InlineData("same-site", "iframe", "https://family.test/", HttpStatusCode.OK)]
    [InlineData("same-origin", "iframe", "https://family.test/", HttpStatusCode.OK)]
    [InlineData(null, null, "https://family.test/", HttpStatusCode.OK)]
    [InlineData("cross-site", "iframe", "https://family.test/", HttpStatusCode.Forbidden)]
    [InlineData("none", "iframe", "https://family.test/", HttpStatusCode.Forbidden)]
    [InlineData("same-site", "document", "https://family.test/", HttpStatusCode.Forbidden)]
    [InlineData("same-site", "iframe", "https://evil.test/", HttpStatusCode.Forbidden)]
    [InlineData("same-site", "iframe", null, HttpStatusCode.Forbidden)]
    [InlineData(null, null, null, HttpStatusCode.Forbidden)]
    public async Task SignOut_ShouldTakeOnlyTheDelegatesFrame(
        string? site,
        string? dest,
        string? referer,
        HttpStatusCode expected
    )
    {
        // Arrange
        using var request = new HttpRequestMessage(HttpMethod.Get, DelegateSignIn.SignOutPath);
        if (site is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", site);
        }

        if (dest is not null)
        {
            request.Headers.Add("Sec-Fetch-Dest", dest);
        }

        if (referer is not null)
        {
            request.Headers.Referrer = new Uri(referer);
        }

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

        public static async Task<Gym> StartAsync(FakeBotApi hub, LogLines? logs = null)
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
            if (logs is not null)
            {
                // Everything from Trace up, ASP.NET Core's request lines asked for by name, as a debugging env would.
                builder.Logging.AddProvider(logs);
                builder.Configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["Logging:LogLevel:Default"] = "Trace",
                        ["Logging:LogLevel:Microsoft.AspNetCore"] = "Trace",
                        ["Logging:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics"] = "Information",
                        [$"Logging:{typeof(LogLines).FullName}:LogLevel:Default"] = "Trace",
                    }
                );
            }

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

    private sealed class LogLines : ILoggerProvider
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose() { }

        private sealed class Logger(LogLines lines, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter
            )
            {
                lock (lines._lines)
                {
                    lines._lines.Add($"{category}: {formatter(state, exception)} {exception}");
                }
            }
        }
    }
}
