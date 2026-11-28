namespace Bladehero.Telegram.Platform.Hub;

// The one sign-in's wire, shared by the app's side (DelegateSignIn, in Receiving.Background) and the fake delegate in
// Testing, which can't see that package.
internal static class DelegateSignInFormat
{
    public const string RedeemPath = "/internal/sso/redeem";
    public const string Scope = "signin";
    public const string CodeField = "code";
    public const string StateField = "state";
    public const string PersonField = "person";
    public const string ErrorField = "error";
    public const string InvalidCode = "invalid_code";

    // The named HttpClient the app redeems codes with, so a test can point it at a fake.
    public const string RedeemClient = "Bladehero.Telegram.Platform.DelegateSignIn";
}
