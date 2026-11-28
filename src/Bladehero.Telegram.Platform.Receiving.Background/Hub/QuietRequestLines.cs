using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bladehero.Telegram.Platform.Hub;

// The one sign-in carries its code and state in URLs, and ASP.NET Core's request lines ("Request starting GET
// /api/auth/family/callback?code=…&state=…", at Information) write a URL with its query. These categories stay at
// Warning whatever the configuration says: a rule is added after every other one for each provider the rules name, so
// it wins over a provider-wide or app-wide level (Logging__LogLevel__Default=Debug, say) and over a longer category
// under it. A wildcard rule is the only thing left that could still let them through.
internal sealed class QuietRequestLines(params string[] categories) : IPostConfigureOptions<LoggerFilterOptions>
{
    public void PostConfigure(string? name, LoggerFilterOptions options)
    {
        var rules = options.Rules.ToList();
        var providers = rules.Select(rule => rule.ProviderName).Append(null).Distinct().ToList();
        foreach (var category in categories)
        {
            foreach (var provider in providers)
            {
                options.Rules.Add(new LoggerFilterRule(provider, category, LogLevel.Warning, null));
            }

            foreach (var longer in rules.Where(rule => Under(rule.CategoryName, category)))
            {
                options.Rules.Add(
                    new LoggerFilterRule(longer.ProviderName, longer.CategoryName, LogLevel.Warning, null)
                );
            }
        }
    }

    private static bool Under(string? rule, string category) =>
        rule is not null
        && rule.Length > category.Length
        && rule.StartsWith(category, StringComparison.OrdinalIgnoreCase)
        && rule[category.Length] == '.';
}
