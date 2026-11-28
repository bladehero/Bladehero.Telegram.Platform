using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bladehero.Telegram.Platform.Hub;

namespace Bladehero.Telegram.Platform.Testing;

// The delegate's redeem for the one sign-in, so an app's callback can be tested without Family: a code the test issues
// is answered once, for its state, to a request carrying a pass this fake signed for the delegate with scope signin.
public sealed partial class FakeBotApi
{
    private readonly Dictionary<string, SignInCode> _signInCodes = new(StringComparer.Ordinal);

    /// <summary>
    /// A one-time code as the delegate (Family) would put on the app's callback, for <paramref name="person"/> and the
    /// <paramref name="state"/> the app's start sent: <c>/api/auth/family/callback?code=…&amp;state=…</c>.
    /// </summary>
    /// <remarks>
    /// The fake answers the app's redeem (<c>POST /internal/sso/redeem</c>, which <c>TelegramTestHost</c> sends here) once
    /// with <c>{"person": …}</c>, when the state matches and the request carries a pass for <paramref name="via"/> with
    /// <c>signin</c>, which this grants the app under test. Any other code, a second use or another state is
    /// <c>400 invalid_code</c>, as the delegate answers; no pass, or a wrong one, is 401.
    /// </remarks>
    /// <param name="person">The person the delegate vouches for, by Telegram id.</param>
    /// <param name="state">The state from the start's redirect, its <c>state</c> parameter.</param>
    /// <param name="via">The delegate's slug: <c>home</c> by default.</param>
    /// <returns>The code.</returns>
    public string IssueSignInCode(long person, string state, string via = "home")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(via);

        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        lock (_gate)
        {
            _signInCodes[code] = new SignInCode(person, state, via);
            var granted = _hubGrants.GetValueOrDefault(via) ?? [];
            _hubGrants[via] = [.. granted.Union([DelegateSignInFormat.Scope], StringComparer.Ordinal)];
        }

        return code;
    }

    private async Task<HttpResponseMessage> RedeemSignInCodeAsync(HttpRequestMessage request, CancellationToken token)
    {
        var audience = PassAudience(request.Headers.Authorization?.Scheme, request.Headers.Authorization?.Parameter);
        if (audience is null)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        JsonNode? body;
        try
        {
            body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(token));
        }
        catch (JsonException)
        {
            body = null;
        }

        var code =
            (body?[DelegateSignInFormat.CodeField] as JsonValue)?.TryGetValue<string>(out var c) == true ? c : null;
        var state =
            (body?[DelegateSignInFormat.StateField] as JsonValue)?.TryGetValue<string>(out var s) == true ? s : null;
        SignInCode? issued = null;
        lock (_gate)
        {
            if (code is not null && _signInCodes.Remove(code, out var found))
            {
                issued = found;
            }
        }

        return issued is not null && issued.State == state && issued.Via == audience
            ? Respond(HttpStatusCode.OK, new JsonObject { [DelegateSignInFormat.PersonField] = issued.Person })
            : Respond(
                HttpStatusCode.BadRequest,
                new JsonObject { [DelegateSignInFormat.ErrorField] = DelegateSignInFormat.InvalidCode }
            );
    }

    // The audience of a good pass this fake signed carrying signin, else null.
    private string? PassAudience(string? scheme, string? token)
    {
        if (
            !string.Equals(scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || token is null
            || !HubPassFormat.TryRead(token, out var pass)
            || pass.Header["kid"] is not JsonValue kid
            || !kid.TryGetValue<string>(out var id)
        )
        {
            return null;
        }

        ECDsa? key;
        lock (_gate)
        {
            key = _hubPassKeys.FirstOrDefault(known => known.Id == id).Key;
        }

        if (key is null || !key.VerifyData(pass.Signed, pass.Signature, HashAlgorithmName.SHA256))
        {
            return null;
        }

        var expires = (pass.Claims["exp"] as JsonValue)?.TryGetValue<long>(out var e) == true ? e : 0;
        var scopes = (pass.Claims["scope"] as JsonValue)?.TryGetValue<string>(out var words) == true ? words : "";
        return
            expires > HubTime.GetUtcNow().ToUnixTimeSeconds()
            && scopes.Split(' ').Contains(DelegateSignInFormat.Scope, StringComparer.Ordinal)
            && (pass.Claims["aud"] as JsonValue)?.TryGetValue<string>(out var audience) == true
            ? audience
            : null;
    }

    private sealed record SignInCode(long Person, string State, string Via);
}
