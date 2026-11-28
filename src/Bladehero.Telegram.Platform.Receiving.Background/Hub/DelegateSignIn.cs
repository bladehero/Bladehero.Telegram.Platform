namespace Bladehero.Telegram.Platform.Hub;

/// <summary>
/// The one sign-in's contract between an app and the delegate that signs people in for it (Family): the paths, the
/// scope and the parameter names both sides use. See <c>AddDelegateSignIn</c> and <c>MapDelegateSignIn</c>.
/// </summary>
public static class DelegateSignIn
{
    /// <summary>The delegate's page an app sends the browser to, at the delegate's <c>Site</c>.</summary>
    public const string AuthorizePath = "/sso/authorize";

    /// <summary>Where an app's server redeems a code, at the delegate's <c>Url</c> inside the network.</summary>
    public const string RedeemPath = DelegateSignInFormat.RedeemPath;

    /// <summary>
    /// Where the hop starts in the app, <c>?return=/path</c>. Fixed, since the delegate builds the callback from it.
    /// </summary>
    public const string StartPath = "/api/auth/family";

    /// <summary>Where the delegate sends the browser back to, at the app's hub site.</summary>
    public const string CallbackPath = StartPath + "/callback";

    /// <summary>The page the delegate loads in a hidden frame to sign this device out of the app.</summary>
    public const string SignOutPath = StartPath + "/signout";

    /// <summary>Where the app's browser lands after any failure: its sign-in page, which doesn't start the hop again.</summary>
    public const string FailedPath = "/login?family=failed";

    /// <summary>
    /// How many callbacks one address may make in a minute (an IPv6 address by its /64); past that the callback lands on
    /// <see cref="FailedPath"/> without redeeming, so no one can push redeems at the delegate in a loop.
    /// </summary>
    public const int CallbacksPerMinute = 20;

    /// <summary>The scope the hub grants an app at the delegate, so its pass may redeem a code.</summary>
    public const string Scope = DelegateSignInFormat.Scope;

    /// <summary>The app's hub slug, on <see cref="AuthorizePath"/>.</summary>
    public const string AppParameter = "app";

    /// <summary>The app's random state, on <see cref="AuthorizePath"/> and <see cref="CallbackPath"/>, and in the redeem.</summary>
    public const string StateParameter = DelegateSignInFormat.StateField;

    /// <summary>The one-time code, on <see cref="CallbackPath"/> and in the redeem.</summary>
    public const string CodeParameter = DelegateSignInFormat.CodeField;

    /// <summary>Why the delegate gave no code, on <see cref="CallbackPath"/>: <see cref="SignInError"/> or <see cref="RefusedError"/>.</summary>
    public const string ErrorParameter = "error";

    /// <summary>The path to land on after the sign-in, on <see cref="StartPath"/>.</summary>
    public const string ReturnParameter = "return";

    /// <summary>Nobody is signed in at the delegate, and its sign-in page can't show in a frame.</summary>
    public const string SignInError = "signin";

    /// <summary>The delegate won't sign this person in to this app.</summary>
    public const string RefusedError = "refused";

    /// <summary>The redeem answer's member naming the person, by Telegram id.</summary>
    public const string PersonField = DelegateSignInFormat.PersonField;

    /// <summary>The redeem's one refusal, for every reason: <c>400 {"error": "invalid_code"}</c>.</summary>
    public const string InvalidCode = DelegateSignInFormat.InvalidCode;
}
