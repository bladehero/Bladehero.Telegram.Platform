using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Bladehero.Telegram.Platform.Hub;

// The app's side of the one sign-in: the start sends the browser to the delegate with a fresh state kept in a protected
// cookie, the callback checks that state and redeems the code from inside the network, and the app's own delegate signs
// the person in. Codes and states never reach a log line.
internal sealed class DelegateSignInFlow(
    IOptionsMonitor<DelegateSignInOptions> options,
    IOptions<TelegramBotConfiguration> bot,
    IDataProtectionProvider protection,
    IHttpClientFactory clients,
    TimeProvider time,
    ILogger<DelegateSignInFlow> logger
) : IDisposable
{
    public const int MostReturnLength = 2048;
    public static readonly TimeSpan RedeemTimeout = TimeSpan.FromSeconds(5);

    private const string Purpose = "Bladehero.Telegram.Platform.DelegateSignIn.State.v1";
    private const int StateBytes = 32;
    private const int MostCodeLength = 200;
    private static readonly Uri Nowhere = new("https://app.invalid/");
    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(1);

    private readonly IDataProtector _protector = protection.CreateProtector(Purpose);

    // Counted here, not by the app's rate limiter, so every app gets it and none can forget UseRateLimiter.
    private readonly PartitionedRateLimiter<HttpContext> _callbacks = PartitionedRateLimiter.Create<
        HttpContext,
        string
    >(http =>
        RateLimitPartition.GetFixedWindowLimiter(
            AddressOf(http),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = DelegateSignIn.CallbacksPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }
        )
    );

    public Task StartAsync(HttpContext http)
    {
        NoStore(http);
        var settings = options.CurrentValue;
        if (!settings.IsOn || AppOf(settings) is not { } app)
        {
            logger.LogWarning(
                "Sign-in through {Delegate} was asked for, but it isn't set up: {Missing}",
                settings.Delegate,
                settings.IsOn ? "no app slug (DelegateSignIn:App)" : "no Site and Url, or no bot"
            );
            return FailAsync(http);
        }

        var state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(StateBytes));
        var kept = new JsonObject
        {
            ["s"] = state,
            ["r"] = SafeReturn(Single(http.Request.Query[DelegateSignIn.ReturnParameter])),
            ["t"] = time.GetUtcNow().ToUnixTimeSeconds(),
        };
        http.Response.Cookies.Append(
            CookieName(app),
            _protector.Protect(kept.ToJsonString()),
            CookieOptions(settings.StateLifetime)
        );
        http.Response.Redirect(
            $"{settings.Site!.TrimEnd('/')}{DelegateSignIn.AuthorizePath}?{DelegateSignIn.AppParameter}={Uri.EscapeDataString(app)}&{DelegateSignIn.StateParameter}={state}"
        );
        return Task.CompletedTask;
    }

    public async Task CallbackAsync(
        HttpContext http,
        Func<DelegateSignInPerson, HttpContext, CancellationToken, Task<bool>> signIn
    )
    {
        NoStore(http);
        var settings = options.CurrentValue;
        using var lease = _callbacks.AttemptAcquire(http);
        if (!lease.IsAcquired)
        {
            await FailAsync(http, settings, "too many callbacks from this address");
            return;
        }

        if (AppOf(settings) is not { } app)
        {
            await FailAsync(http, settings, "no app slug (DelegateSignIn:App)");
            return;
        }

        var name = CookieName(app);
        var kept = Read(http.Request.Cookies[name], settings);
        http.Response.Cookies.Delete(name, CookieOptions(null));
        if (kept is null)
        {
            await FailAsync(http, settings, "no state cookie, or an old one");
            return;
        }

        var query = http.Request.Query;
        if (query.ContainsKey(DelegateSignIn.ErrorParameter))
        {
            var error = Single(query[DelegateSignIn.ErrorParameter]);
            await FailAsync(
                http,
                settings,
                error is DelegateSignIn.SignInError or DelegateSignIn.RefusedError
                    ? $"the delegate gave no code ({error})"
                    : "the delegate gave no code"
            );
            return;
        }

        if (!SameState(Single(query[DelegateSignIn.StateParameter]), kept.State))
        {
            await FailAsync(http, settings, "the state differs from the cookie's");
            return;
        }

        if (Single(query[DelegateSignIn.CodeParameter]) is not { Length: > 0 and <= MostCodeLength } code)
        {
            await FailAsync(http, settings, "no code");
            return;
        }

        if (!settings.IsOn)
        {
            await FailAsync(http, settings, "it was turned off");
            return;
        }

        if (await RedeemAsync(code, kept.State, settings, http.RequestAborted) is not { } person)
        {
            await FailAsync(http, settings, "the code wasn't redeemed");
            return;
        }

        if (!await signIn(new DelegateSignInPerson(person, settings.Delegate), http, http.RequestAborted))
        {
            await FailAsync(http, settings, "the app refused the person");
            return;
        }

        logger.LogInformation("Sign-in through {Delegate}: signed in", settings.Delegate);
        http.Response.Redirect(kept.Return);
    }

    public async Task SignOutAsync(HttpContext http, Func<HttpContext, Task> signOut)
    {
        NoStore(http);
        // A frame the delegate's page loaded: by Sec-Fetch-* when the browser sends them, and by the Referer always.
        var site = http.Request.Headers["Sec-Fetch-Site"].ToString();
        var framed = site switch
        {
            "" => true,
            "same-site" or "same-origin" => http.Request.Headers["Sec-Fetch-Dest"] == "iframe",
            _ => false,
        };
        if (!framed || !FromDelegate(http.Request, options.CurrentValue))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await signOut(http);
        http.Response.ContentType = "text/html; charset=utf-8";
        await http.Response.WriteAsync("<!DOCTYPE html><title></title>", http.RequestAborted);
    }

    // A path on this app to land on, else "/": one leading slash, no "//", no backslash, no control character, under
    // 2048 characters, the same origin once resolved, and neither the sign-in page nor the API.
    internal static string SafeReturn(string? wanted)
    {
        if (
            wanted is not { Length: > 0 and < MostReturnLength }
            || wanted[0] != '/'
            || wanted.Contains("//", StringComparison.Ordinal)
            || wanted.Contains('\\', StringComparison.Ordinal)
            || wanted.Any(char.IsControl)
            || !Uri.TryCreate(Nowhere, wanted, out var resolved)
            || resolved.GetLeftPart(UriPartial.Authority) != Nowhere.GetLeftPart(UriPartial.Authority)
        )
        {
            return "/";
        }

        var path = resolved.AbsolutePath;
        // The escaped form, as a Location header must be ASCII: "/exercise/Жим" goes back as "/exercise/%D0%96%D0%B8%D0%BC".
        return
            path.Equals("/login", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/login/", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            ? "/"
            : resolved.GetComponents(UriComponents.PathAndQuery | UriComponents.Fragment, UriFormat.UriEscaped);
    }

    // Family's frames load the sign-out with referrerpolicy="strict-origin", so the Referer names the delegate's origin;
    // it is the only proof a browser without Sec-Fetch-* gives, and it keeps sibling sites' frames out.
    private static bool FromDelegate(HttpRequest request, DelegateSignInOptions settings)
    {
        if (!Uri.TryCreate(settings.Site, UriKind.Absolute, out var site))
        {
            return false;
        }

        var from =
            request.Headers.Origin is [{ Length: > 0 } origin] && origin != "null"
                ? origin
                : request.Headers.Referer.ToString();
        return Uri.TryCreate(from, UriKind.Absolute, out var url)
            && string.Equals(
                url.GetLeftPart(UriPartial.Authority),
                site.GetLeftPart(UriPartial.Authority),
                StringComparison.OrdinalIgnoreCase
            );
    }

    private string? AppOf(DelegateSignInOptions settings) =>
        string.IsNullOrWhiteSpace(settings.App) ? TelegramHubClient.SlugOf(bot.Value.Token ?? "") : settings.App;

    public void Dispose() => _callbacks.Dispose();

    // The client's address, as the app's forwarded headers left it; an IPv6 one by its /64, which one home gets whole.
    private static string AddressOf(HttpContext http)
    {
        if (http.Connection.RemoteIpAddress is not { } address)
        {
            return "";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, bytes.Length - 8);
        return $"{new IPAddress(bytes)}/64";
    }

    private static string CookieName(string app) => $"__Host-{app}-family";

    private static CookieOptions CookieOptions(TimeSpan? lifetime) =>
        new()
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = lifetime,
            IsEssential = true,
        };

    private Kept? Read(string? cookie, DelegateSignInOptions settings)
    {
        if (string.IsNullOrEmpty(cookie))
        {
            return null;
        }

        try
        {
            var kept = JsonNode.Parse(_protector.Unprotect(cookie));
            if (
                kept?["s"] is not JsonValue state
                || !state.TryGetValue<string>(out var text)
                || kept["r"] is not JsonValue back
                || !back.TryGetValue<string>(out var path)
                || kept["t"] is not JsonValue at
                || !at.TryGetValue<long>(out var seconds)
            )
            {
                return null;
            }

            var age = time.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(seconds);
            return age > settings.StateLifetime || age < -Skew ? null : new Kept(text, SafeReturn(path));
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    private static bool SameState(string? given, string kept) =>
        given is not null
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(kept));

    private async Task<long?> RedeemAsync(
        string code,
        string state,
        DelegateSignInOptions settings,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var client = clients.CreateClient(DelegateSignInFormat.RedeemClient);
            using var response = await client.PostAsJsonAsync(
                new Uri(new Uri(settings.Url!.TrimEnd('/') + "/"), DelegateSignIn.RedeemPath.TrimStart('/')),
                new JsonObject { [DelegateSignInFormat.CodeField] = code, [DelegateSignInFormat.StateField] = state },
                cancellationToken
            );
            if (!response.IsSuccessStatusCode)
            {
                logger.LogInformation(
                    "Sign-in through {Delegate}: the code was refused ({Status})",
                    settings.Delegate,
                    (int)response.StatusCode
                );
                return null;
            }

            var answer = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken);
            if (
                answer?[DelegateSignInFormat.PersonField] is JsonValue value
                && value.TryGetValue<long>(out var person)
                && person > 0
            )
            {
                return person;
            }

            logger.LogWarning("Sign-in through {Delegate}: the redeem answer names no person", settings.Delegate);
        }
        catch (HttpRequestException error)
        {
            logger.LogWarning(
                "Sign-in through {Delegate}: the delegate can't be reached: {Error}",
                settings.Delegate,
                error.GetType().Name
            );
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Sign-in through {Delegate}: the redeem timed out", settings.Delegate);
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            logger.LogWarning("Sign-in through {Delegate}: the redeem answer is unreadable", settings.Delegate);
        }

        return null;
    }

    private Task FailAsync(HttpContext http, DelegateSignInOptions settings, string why)
    {
        logger.LogInformation("Sign-in through {Delegate}: {Outcome}", settings.Delegate, why);
        return FailAsync(http);
    }

    private static Task FailAsync(HttpContext http)
    {
        http.Response.Redirect(DelegateSignIn.FailedPath);
        return Task.CompletedTask;
    }

    private static string? Single(StringValues values) => values.Count == 1 ? values[0] : null;

    private static void NoStore(HttpContext http) => http.Response.Headers.CacheControl = "no-store";

    private sealed record Kept(string State, string Return);
}
