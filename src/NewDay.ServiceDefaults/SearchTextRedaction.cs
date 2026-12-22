using System.Diagnostics;
using System.Text.RegularExpressions;

namespace NewDay.ServiceDefaults;

/// <summary>
/// Keeps search text out of logs and traces (docs/specs/global-search.md decision 12, GS46): the <c>q</c> of a read can be
/// a person's name or personal code. The one pattern of the host's log redaction and of the traces' enrichment.
/// </summary>
public static partial class SearchTextRedaction
{
    /// <summary>What a redacted value is replaced with.</summary>
    public const string Mask = "***";

    /// <summary>The text with the value of every <c>q</c> query parameter masked; the same instance when there is none.</summary>
    /// <param name="text">A URL, a query string or a message that holds one.</param>
    public static string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Contains("q=", StringComparison.OrdinalIgnoreCase)
            || text.Contains("q%3D", StringComparison.OrdinalIgnoreCase)
            || text.Contains("%71", StringComparison.Ordinal)
            || text.Contains("%51", StringComparison.Ordinal)
            ? SearchParameter().Replace(text, Mask)
            : text;
    }

    /// <summary>
    /// Masks the search text in every text tag of a request's activity, <c>url.query</c> among them, whatever the
    /// instrumentation's own redaction of query values is set to.
    /// </summary>
    /// <param name="activity">The request's activity.</param>
    internal static void Redact(Activity activity)
    {
        foreach (var (name, value) in activity.TagObjects.ToArray())
        {
            if (value is string text && Redact(text) is var redacted && !ReferenceEquals(redacted, text))
            {
                activity.SetTag(name, redacted);
            }
        }
    }

    /// <summary>
    /// The value of a <c>q</c> query parameter: after <c>?q=</c> or <c>&amp;q=</c>, or first in a text that is a query
    /// string without its question mark (a trace's <c>url.query</c>), the name written plainly or
    /// percent-encoded, or their URL-encoded forms, up to the next parameter or white space. A quote does not end it: a
    /// browser sends an apostrophe as it is, and hiding too much of a log line is better than half a name.
    /// </summary>
    [GeneratedRegex(@"(?<=(?:^|[?&]|%3F|%26)(?:q|%71|%51)(?:=|%3D))[^&\s]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SearchParameter();
}
