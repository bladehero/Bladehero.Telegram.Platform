namespace Bladehero.Telegram.Platform.Hub;

/// <summary>Where the delegate that signs people in (Family) is, for <c>AddDelegateSignIn</c>.</summary>
public sealed class DelegateSignInOptions
{
    /// <summary>The delegate's public site, such as <c>https://family.dermenzhi.dev</c>: the browser goes there.</summary>
    public string? Site { get; set; }

    /// <summary>The delegate inside the network, such as <c>http://family:8080</c>: the app's server redeems codes there.</summary>
    public string? Url { get; set; }

    /// <summary>The delegate's hub slug, the audience of the pass that redeems a code. <c>home</c> by default.</summary>
    public string Delegate { get; set; } = "home";

    /// <summary>How long a started sign-in may take, Family's own QR sign-in included. 10 minutes by default, and at most.</summary>
    public TimeSpan StateLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// This app's hub slug, which the delegate checks the person may use. By default the slug in the bot's token, a hub
    /// key; set it where the token isn't one, as in a test against the fake Telegram.
    /// </summary>
    public string? App { get; set; }

    /// <summary>Whether the one sign-in is on: <see cref="Site"/> and <see cref="Url"/> both set. Both blank is off.</summary>
    public bool IsOn => !string.IsNullOrWhiteSpace(Site) && !string.IsNullOrWhiteSpace(Url);
}
