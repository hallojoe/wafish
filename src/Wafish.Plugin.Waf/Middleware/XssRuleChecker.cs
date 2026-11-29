using System.Text.RegularExpressions;

namespace Wafish.Plugin.Waf;

/// <summary>
/// Detects cross-site scripting (XSS) attacks in the decoded query string and request body.
/// Matches script/iframe tags, javascript: protocol, data:text/html URIs, and event-handler attributes.
/// Atomic group on <c>on\w+</c> prevents backtracking over long word sequences.
/// </summary>
public sealed class XssRuleChecker : IWafRuleChecker
{
    public string RuleId => "xss";
    public static readonly XssRuleChecker Instance = new();

    private static readonly Regex Pattern = new(
        @"(?i)<script[^>]*>|</script>|javascript:|data:text/html|<iframe[^>]*>|\bon(?>\w+)(?>\s*)=",
        RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(50));

    /// <inheritdoc/>
    public WafCheckResult Check(WafCheckContext context)
    {
        if (!context.Options.EnableXssDetection)
        {
            return WafCheckResult.Passed;
        }

        if (!string.IsNullOrEmpty(context.DecodedQueryString) && Pattern.IsMatch(context.DecodedQueryString))
        {
            return WafCheckResult.Blocked("XssBlocked", Truncate(context.DecodedQueryString));
        }

        if (!string.IsNullOrEmpty(context.DecodedBodyText) && Pattern.IsMatch(context.DecodedBodyText))
        {
            return WafCheckResult.Blocked("XssBlocked", Truncate(context.DecodedBodyText));
        }

        return WafCheckResult.Passed;
    }

    /// <summary>
    /// Limits xss rule checker to the allowed length.
    /// </summary>
    /// <param name="value">The value used for xss rule checker.</param>
    /// <param name="maxLength">The max length used for xss rule checker.</param>
    private static string Truncate(string value, int maxLength = 200) =>
        value.Length <= maxLength ? value : value[..maxLength] + "...";
}
