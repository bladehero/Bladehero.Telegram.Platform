using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot;

namespace Bladehero.Telegram.Platform.Hub;

/// <summary>
/// The one sign-in: a person signed in at the delegate (Family) is signed in to this app too, by one redirect hop, inside
/// Family's frame or opened directly.
/// </summary>
public static class DelegateSignInExtensions
{
    /// <summary>
    /// Registers the one sign-in with <paramref name="configuration"/>'s settings, <c>DelegateSignIn</c>:
    /// <c>Site</c> (<c>https://family.dermenzhi.dev</c>), <c>Url</c> (<c>http://family:8080</c>), <c>Delegate</c>
    /// (<c>home</c>), <c>StateLifetime</c> (10 minutes) and <c>App</c> (the slug in the bot's token). Both URLs blank is
    /// off; one of them alone stops the start. With no bot registered (no <c>ITelegramBotClient</c>, so no hub key) it is
    /// off too, whatever the settings say, and the app still builds.
    /// </summary>
    /// <remarks>
    /// Codes are redeemed on a client of its own with the app's hub pass for the delegate (scope <c>signin</c>, which the
    /// hub's env grants: <c>Hub__Grants__&lt;app&gt;__home=signin</c>), following no redirect, using no proxy, and giving
    /// up after 5 seconds. The state cookie is protected with the app's Data Protection keys.
    /// Map the routes with <see cref="MapDelegateSignIn"/>.
    /// <para>
    /// The callback's URL carries a code and a state, so ASP.NET Core's request lines
    /// (<c>Microsoft.AspNetCore.Hosting.Diagnostics</c>, which write a URL with its query) stay at Warning in the whole
    /// app, whatever its logging configuration says.
    /// </para>
    /// </remarks>
    /// <param name="services">The app's services.</param>
    /// <param name="configuration">The settings' section, such as <c>configuration.GetSection("DelegateSignIn")</c>.</param>
    /// <param name="configure">Changes the settings after the section, such as a test's <c>App</c>.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    public static IServiceCollection AddDelegateSignIn(
        this IServiceCollection services,
        IConfiguration configuration,
        Action<DelegateSignInOptions>? configure = null
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = services.AddOptions<DelegateSignInOptions>().Bind(configuration);
        if (configure is not null)
        {
            options.Configure(configure);
        }

        // Without a bot there is no hub key, so no pass to redeem a code with: the one sign-in is off, as if both URLs
        // were blank, and the app builds and runs without it.
        options.PostConfigure<IServiceProviderIsService>(
            (settings, known) =>
            {
                if (!known.IsService(typeof(ITelegramBotClient)))
                {
                    settings.Site = null;
                    settings.Url = null;
                }
            }
        );
        options.ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<DelegateSignInOptions>, DelegateSignInOptionsCheck>()
        );

        // The pass's audience is fixed when the client is registered, so it is read here as the options will be.
        var registered = new DelegateSignInOptions();
        configuration.Bind(registered);
        configure?.Invoke(registered);

        services.TryAddSingleton(TimeProvider.System);
        services.AddDataProtection();
        services
            .AddHttpClient(
                DelegateSignInFormat.RedeemClient,
                client =>
                {
                    client.Timeout = DelegateSignInFlow.RedeemTimeout;
                    client.MaxResponseContentBufferSize = 16 * 1024;
                }
            )
            .ConfigurePrimaryHttpMessageHandler(() =>
                new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }
            )
            .AddHttpMessageHandler(provider => new DelegateSignInPassHandler(
                provider.GetRequiredService<DelegateSignInPasses>(),
                string.IsNullOrWhiteSpace(registered.Delegate) ? "home" : registered.Delegate
            ));
        services.TryAddSingleton(provider => new DelegateSignInPasses(provider));
        services.TryAddSingleton<DelegateSignInFlow>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<LoggerFilterOptions>>(
                new QuietRequestLines("Microsoft.AspNetCore.Hosting.Diagnostics")
            )
        );

        return services;
    }

    /// <summary>
    /// Maps the one sign-in's three routes, open to anyone: <c>GET /api/auth/family?return=/path</c> starts the hop,
    /// <c>GET /api/auth/family/callback</c> ends it, and <c>GET /api/auth/family/signout</c> signs this device out when
    /// the delegate loads it in a hidden frame.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <paramref name="signIn"/> gets the person the delegate vouched for, once their code was redeemed. It checks the
    /// app's own list of people (<c>TelegramLogin.Allows</c>), names the person from it, and signs them in with the
    /// same cookie a QR sign-in gives, then answers <c>true</c>; <c>false</c> refuses them. Every failure, a refusal
    /// included, lands on <c>/login?family=failed</c>, which never starts the hop by itself. Success lands on the
    /// <c>return</c> path the start was given, when it is one of this app's pages, else on <c>/</c>.
    /// </para>
    /// <para>
    /// The callback takes at most <see cref="DelegateSignIn.CallbacksPerMinute"/> a minute from one address (an IPv6
    /// address by its /64, after the app's forwarded headers), counted by the routes themselves, so no rate limiter of the
    /// app's is needed; past that it lands on <c>/login?family=failed</c> without asking the delegate.
    /// </para>
    /// <para>
    /// The sign-out takes only a request whose <c>Referer</c> (or <c>Origin</c>) is on the delegate's <c>Site</c> and,
    /// from a browser that sends <c>Sec-Fetch-Site</c>, whose <c>Sec-Fetch-Site</c> is <c>same-site</c> or
    /// <c>same-origin</c> and whose <c>Sec-Fetch-Dest</c> is <c>iframe</c> (else 403); it calls
    /// <paramref name="signOut"/> and answers 200 with an empty page.
    /// </para>
    /// </remarks>
    /// <param name="endpoints">The app.</param>
    /// <param name="signIn">Signs the person in, or answers <c>false</c>.</param>
    /// <param name="signOut">Signs this device out, as the app's own «Выйти».</param>
    /// <returns>The routes' group, for more conventions such as a rate limit.</returns>
    public static RouteGroupBuilder MapDelegateSignIn(
        this IEndpointRouteBuilder endpoints,
        Func<DelegateSignInPerson, HttpContext, CancellationToken, Task<bool>> signIn,
        Func<HttpContext, Task> signOut
    )
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(signIn);
        ArgumentNullException.ThrowIfNull(signOut);

        var group = endpoints.MapGroup(DelegateSignIn.StartPath).AllowAnonymous().ExcludeFromDescription();
        group.MapGet("", (HttpContext http) => FlowOf(http).StartAsync(http));
        group.MapGet("/callback", (HttpContext http) => FlowOf(http).CallbackAsync(http, signIn));
        group.MapGet("/signout", (HttpContext http) => FlowOf(http).SignOutAsync(http, signOut));

        return group;
    }

    private static DelegateSignInFlow FlowOf(HttpContext http) =>
        http.RequestServices.GetService<DelegateSignInFlow>()
        ?? throw new InvalidOperationException(
            "MapDelegateSignIn needs AddDelegateSignIn: services.AddDelegateSignIn(configuration.GetSection(\"DelegateSignIn\"))."
        );
}

internal sealed class DelegateSignInOptionsCheck : IValidateOptions<DelegateSignInOptions>
{
    public ValidateOptionsResult Validate(string? name, DelegateSignInOptions options)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Site) != string.IsNullOrWhiteSpace(options.Url))
        {
            problems.Add("DelegateSignIn: set both Site and Url, or neither to leave the one sign-in off.");
        }

        if (!string.IsNullOrWhiteSpace(options.Site) && !IsBase(options.Site, rootOnly: true))
        {
            problems.Add("DelegateSignIn:Site is the delegate's public origin, such as https://family.dermenzhi.dev.");
        }

        if (!string.IsNullOrWhiteSpace(options.Url) && !IsBase(options.Url, rootOnly: false))
        {
            problems.Add("DelegateSignIn:Url is the delegate inside the network, such as http://family:8080.");
        }

        if (string.IsNullOrWhiteSpace(options.Delegate))
        {
            problems.Add("DelegateSignIn:Delegate is the delegate's hub slug, such as home.");
        }

        if (options.StateLifetime <= TimeSpan.Zero || options.StateLifetime > TimeSpan.FromMinutes(10))
        {
            problems.Add("DelegateSignIn:StateLifetime is more than nothing and at most 10 minutes.");
        }

        return problems.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(problems);
    }

    private static bool IsBase(string value, bool rootOnly) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url)
        && url.Scheme is "https" or "http"
        && url is { Query: "", Fragment: "", UserInfo: "" }
        && (!rootOnly || url.AbsolutePath == "/");
}
