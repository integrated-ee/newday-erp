using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// What a channel said, as it is kept with a waiting send, a failed sync or a document, and as it is logged (spec
/// e-invoice-channel-seams, decisions 6, 11 and 12): one short line. The text comes from outside, because a channel may pass
/// on what an operator or a library said. So line breaks and control characters go, and so does what can carry a credential:
/// a header's value, a named secret, and everything of an address but its host. This is a safety net and cannot know every
/// secret; a channel puts none into its message in the first place (<see cref="EInvoiceChannelUnavailableException"/>).
/// <para>
/// An exception itself is never given to a logger: a logger writes its message as it came, and those of the exceptions inside
/// it. The log gets <see cref="ForLog"/>.
/// </para>
/// </summary>
internal static partial class EInvoiceCause
{
    /// <summary>The longest cause that is kept.</summary>
    public const int MaxLength = 200;

    /// <summary>How much of a longer text is read: enough for one line, and a bound for the patterns.</summary>
    private const int MaxRead = 1_000;

    /// <summary>How much of where an unexpected failure came from is logged.</summary>
    private const int MaxTrace = 4_000;

    private const string Removed = "[removed]";

    /// <summary>
    /// The cause of a failure. The exceptions a channel and this module throw on purpose say something that is meant to be
    /// shown. Any other exception's message can hold anything, a customer's data or a credential included, so only its type is
    /// kept.
    /// </summary>
    /// <param name="exception">The failure.</param>
    public static string Of(Exception exception) => exception switch
    {
        EInvoiceChannelRefusedException refused => Clean(refused.Problem.Message),
        EInvoiceCallFailedException { InnerException: { } inner } => Of(inner),
        _ => IsOnPurpose(exception) ? Clean(exception.Message) : exception.GetType().Name,
    };

    /// <summary>
    /// A failure as it is logged: the cause of one that was thrown on purpose, the types of the exceptions inside it with the
    /// database's error code, and where one that nobody threw on purpose came from. None of their messages.
    /// </summary>
    /// <param name="exception">The failure.</param>
    public static string ForLog(Exception exception)
    {
        var types = new List<string>();
        for (var e = exception; e is not null; e = e.InnerException)
        {
            types.Add(e is DbException { SqlState: { } state } ? $"{e.GetType().Name} {state}" : e.GetType().Name);
        }

        var chain = string.Join(" < ", types);
        return IsOnPurpose(exception) ? $"{Of(exception)} ({chain})"
            : exception.StackTrace is { } trace ? chain + Environment.NewLine + Cut(trace, MaxTrace)
            : chain;
    }

    /// <summary>A channel's refusal as it is kept: every part of it cleaned (<see cref="Clean(string?)"/>).</summary>
    /// <param name="problem">What the channel answered.</param>
    public static EInvoiceProblem Clean(EInvoiceProblem problem) =>
        new(Part(problem.Code) ?? EInvoiceErrors.ChannelRejected, Clean(problem.Message), Part(problem.Field), Part(problem.Rule));

    /// <summary>The first line of <paramref name="text"/> that says something, without what must not be kept, cut to <see cref="MaxLength"/>.</summary>
    /// <param name="text">The text from outside.</param>
    public static string Clean(string? text) => Part(text) ?? "no reason given";

    /// <summary>As <see cref="Clean(string?)"/>, but null when nothing is left.</summary>
    /// <param name="text">The text from outside.</param>
    public static string? Part(string? text)
    {
        var line = FirstLine(text ?? "");
        line = Address().Replace(line, "$1$2");
        line = Query().Replace(line, "");
        line = Header().Replace(line, "$1: " + Removed);
        line = Scheme().Replace(line, "$1 " + Removed);
        line = Secret().Replace(line, "$1=" + Removed);
        return line.Length == 0 ? null
            : line.Length <= MaxLength ? line
            : Cut(line, MaxLength - 1) + "…";
    }

    /// <summary>
    /// A channel's message id as it is kept: without control characters and cut to <see cref="MaxLength"/>, and otherwise as the
    /// channel gave it, because the channel is asked with it. Nothing is left of an id of control characters only.
    /// </summary>
    /// <param name="id">The id as the channel gave it.</param>
    public static string MessageId(string? id) =>
        Cut(string.Concat((id ?? "").EnumerateRunes().Where(r => !Rune.IsControl(r)).Take(MaxLength).Select(r => r.ToString())), MaxLength);

    /// <summary>
    /// <paramref name="text"/> as PostgreSQL can store it: without NUL, and with a replacement character for half of a surrogate
    /// pair. A row that could not be saved for one character would hold up the send subscriber for ever.
    /// </summary>
    /// <param name="text">The text.</param>
    public static string Storable(string text) =>
        string.Concat(text.EnumerateRunes().Where(r => r.Value != 0).Select(r => r.ToString()));

    private static bool IsOnPurpose(Exception exception) => exception
        is EInvoiceChannelUnavailableException or EInvoiceChannelRefusedException or EInvoiceReceiversUnknownException or EInvoiceCallPausedException
        or EInvoicePdfNotReadyException or EInvoiceNotRecordedException or EInvoiceAnswerNotRecordedException;

    /// <summary>At most the first <paramref name="length"/> characters, without half of a surrogate pair at the end.</summary>
    private static string Cut(string text, int length) => EInvoiceText.Cut(text, length);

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
