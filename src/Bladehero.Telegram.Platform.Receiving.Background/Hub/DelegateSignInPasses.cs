using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot;

namespace Bladehero.Telegram.Platform.Hub;

// The redeem client's hub pass, found when the first code is redeemed rather than when the app is built. An app without a
// bot (no hub key) has no ITelegramBotClient, so TelegramHubPasses can't be made: its one sign-in is off and never gets
// here, and the app still builds, ValidateOnBuild (Development) included. An app with a bot shares the passes
// AddTelegramHubPasses registered, when it did.
internal sealed class DelegateSignInPasses(IServiceProvider services)
{
    private readonly Lazy<ITelegramHubPasses?> _passes = new(() =>
        services.GetService<ITelegramBotClient>() is null
            ? null
            : services.GetService<ITelegramHubPasses>()
                ?? ActivatorUtilities.CreateInstance<TelegramHubPasses>(services)
    );

    public ITelegramHubPasses? Passes => _passes.Value;
}

// Puts the pass for the delegate on each redeem; with no bot, the redeem fails as an unreachable delegate does.
internal sealed class DelegateSignInPassHandler(DelegateSignInPasses passes, string audience) : DelegatingHandler
{
    private static readonly IReadOnlyCollection<string> Scopes = [DelegateSignInFormat.Scope];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        var hub = passes.Passes ?? throw new TelegramHubPassUnavailableException(audience, null);
        var pass = await hub.GetAsync(audience, Scopes, cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pass.Token);
        return await base.SendAsync(request, cancellationToken);
    }
}
