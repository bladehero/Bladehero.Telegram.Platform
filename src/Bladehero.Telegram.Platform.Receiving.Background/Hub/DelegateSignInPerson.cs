namespace Bladehero.Telegram.Platform.Hub;

/// <summary>The person a delegate signed in for this app, once their code was redeemed, for <c>MapDelegateSignIn</c>.</summary>
/// <param name="TelegramId">The person, by Telegram id. The app still checks its own list of people.</param>
/// <param name="Via">The delegate that signed them in, such as <c>home</c>.</param>
public sealed record DelegateSignInPerson(long TelegramId, string Via);
