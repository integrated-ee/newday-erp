using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// Why a call to a channel did not work, as it is kept with a waiting send or a failed sync and shown on the document (spec
/// e-invoice-channel-seams, decisions 6, 11 and 12): one short line. The text comes from outside, because a channel may pass
/// on what an operator or a library said. So line breaks and control characters go, and so does what can carry a credential:
/// a header's value, a named secret, and everything of an address but its host. This is a safety net and cannot know every
/// secret; a channel puts none into its message in the first place (<see cref="EInvoiceChannelUnavailableException"/>).
/// </summary>
internal static partial class EInvoiceCause
{
    /// <summary>The longest cause that is kept.</summary>
    public const int MaxLength = 200;

    /// <summary>How much of a longer text is read: enough for one line, and a bound for the patterns.</summary>
    private const int MaxRead = 1_000;

    private const string Removed = "[removed]";

    /// <summary>
    /// The cause of a failure. The exceptions a channel and this module throw on purpose say something that is meant to be
    /// shown. Any other exception's message can hold anything, a customer's data included, so only its type is kept; the log
    /// has the whole of it.
    /// </summary>
    /// <param name="exception">The failure.</param>
    public static string Of(Exception exception) => exception switch
    {
        EInvoiceChannelRefusedException refused => Clean(refused.Problem.Message),
        EInvoiceChannelUnavailableException or EInvoiceReceiversUnknownException or EInvoiceCallPausedException or EInvoicePdfNotReadyException => Clean(exception.Message),
        _ => exception.GetType().Name,
    };

    /// <summary>The first line of <paramref name="text"/> that says something, without what must not be kept, cut to <see cref="MaxLength"/>.</summary>
    /// <param name="text">The text from outside.</param>
    public static string Clean(string? text)
    {
        var line = FirstLine(text ?? "");
        line = Address().Replace(line, "$1$2");
        line = Query().Replace(line, "");
        line = Header().Replace(line, "$1: " + Removed);
        line = Scheme().Replace(line, "$1 " + Removed);
        line = Secret().Replace(line, "$1=" + Removed);
        if (line.Length <= MaxLength)
        {
            return line.Length == 0 ? "no reason given" : line;
        }

        var end = MaxLength - 1;
        return line[..(char.IsHighSurrogate(line[end - 1]) ? end - 1 : end)] + "…";
    }

    /// <summary>
    /// <paramref name="text"/> as PostgreSQL can store it: without NUL, and with a replacement character for half of a surrogate
    /// pair. A row that could not be saved for one character would hold up the send subscriber for ever.
    /// </summary>
    /// <param name="text">The text.</param>
    public static string Storable(string text) =>
        string.Concat(text.EnumerateRunes().Where(r => r.Value != 0).Select(r => r.ToString()));

    /// <summary>The first line with a visible character; control characters are spaces, and spaces are single.</summary>
    private static string FirstLine(string text)
    {
        var line = new StringBuilder();
        var space = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is '\n' or '\r' or '\v' or '\f' or 0x85 or 0x2028 or 0x2029)
            {
                if (line.Length > 0)
                {
                    break;
                }

                continue;
            }

            if (Rune.IsControl(rune) || Rune.IsWhiteSpace(rune))
            {
                space = line.Length > 0;
                continue;
            }

            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format)
            {
                continue; // invisible, and some of them turn the reading direction around
            }

            if (space)
            {
                line.Append(' ');
                space = false;
            }

            line.Append(rune.ToString());
            if (line.Length >= MaxRead)
            {
                break;
            }
        }

        return line.ToString();
    }

    /// <summary>An address: its scheme and its host with the port stay; a user, a password, the path and the query go.</summary>
    [GeneratedRegex(@"\b([a-z][a-z0-9+.-]{0,30}://)(?:[^\s/?#]*@)?([^\s/?#""'<>]*)\S*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    /// <summary>The query of an address without a host, such as <c>/send?key=…</c>.</summary>
    [GeneratedRegex(@"\?\S*=\S*", RegexOptions.CultureInvariant)]
    private static partial Regex Query();

    /// <summary>A header that carries a credential, and any header of a vendor's own: to the end of the line, for its value can hold spaces.</summary>
    [GeneratedRegex(@"\b((?:proxy-)?authorization|(?:set-)?cookie|x-[a-z0-9-]{1,60})[""']?\s*[:=].*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Header();

    /// <summary>A credential after the name of its scheme, but not a sentence such as "Basic authentication failed".</summary>
    [GeneratedRegex(@"\b(bearer|basic|digest|negotiate|ntlm)\s+(?!auth|credential)[a-z0-9+/=._~-]{8,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Scheme();

    /// <summary>A named secret, such as <c>client_secret=…</c> or <c>"password": "…"</c>.</summary>
    [GeneratedRegex(@"\b([a-z0-9_.-]{0,30}(?:password|passwd|pwd|passphrase|secret|token|api ?key|[_-]key|credentials?|signature|sig|session(?:[_-]?id)?))[""']?\s*[:=]\s*(?:""[^""]*""|'[^']*'|[^\s,;&]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Secret();
}
