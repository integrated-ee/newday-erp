using System.Diagnostics.CodeAnalysis;

namespace NewDay.Kernel;

// The number series rule (docs/specs/reservation-due-date-numbering-rules.md Model §3, #549, ADR 0041 item 9): which
// series a new document draws from is the decision rule numbering.series; the counter, the format and uniqueness stay
// in the kernel (decision 15). Families of series (X.suffix) and the company's prefixes record keep every number unique
// in the company (decision 17).

/// <summary>The request of <c>numbering.series</c>: the facts the numbering command already read.</summary>
/// <param name="Company">The company.</param>
/// <param name="DocumentKind">The kind of document being numbered, e.g. <c>sales.invoice</c> (Model §3, the sites table).</param>
/// <param name="DefaultSeries">The series the site draws from without a rule; the built-in answer.</param>
/// <param name="Command">The deciding command's contract name.</param>
/// <param name="DocumentDate">The document's own date as the handler resolves it (document, order or as-of date); else null.</param>
/// <param name="PostingDate">The command's posting date when it has one; else null.</param>
/// <param name="Party">The document's customer or vendor when it has one; else null.</param>
/// <param name="LocationCode">The header location when the command has one; else null.</param>
/// <param name="Currency">The document currency when the command has one; else null.</param>
[ContractName("numbering.series-request")]
public sealed record NumberSeriesRequest(
    CompanyId Company,
    string DocumentKind,
    string DefaultSeries,
    string Command,
    DateOnly? DocumentDate,
    DateOnly? PostingDate,
    PartyRef? Party,
    string? LocationCode,
    string? Currency) : IRuleRequest;

/// <summary>The result of <c>numbering.series</c>: a series code.</summary>
/// <param name="Series">The default series, or a checked member of its family (<c>{default}.{suffix}</c>).</param>
[ContractName("numbering.series-result")]
public sealed record NumberSeriesResult(string Series);

/// <summary>How a series entered <c>number-series.prefixes/{company}</c> (Model §3).</summary>
public enum NumberSeriesKind
{
    /// <summary>A code without ".": a document's default series or any other base.</summary>
    Base,

    /// <summary>A family member <c>X.suffix</c> defined since families exist: its prefix was checked against every series.</summary>
    Member,

    /// <summary>A code with "." defined before families existed: never checked, so never a rule's answer.</summary>
    Legacy,
}

/// <summary>One series of <c>number-series.prefixes/{company}</c>.</summary>
/// <param name="Code">The series code.</param>
/// <param name="Prefix">Its prefix.</param>
/// <param name="Kind">How it entered the record.</param>
public sealed record NumberSeriesPrefix(string Code, string Prefix, NumberSeriesKind Kind);

/// <summary>
/// The kernel record <c>number-series.prefixes/{company}</c>: every series of the company with its prefix, in definition
/// order (the index adds the series it finds in no particular order). Only the kernel writes it.
/// </summary>
/// <param name="Indexed">True once <c>number-series.index-prefixes</c> listed every series defined before the record existed.</param>
/// <param name="Series">The series.</param>
[Label("en", "Number series prefixes"), Label("et", "Numbriseeriate eesliited")]
public sealed record NumberSeriesPrefixesState(bool Indexed, IReadOnlyList<NumberSeriesPrefix> Series);

/// <summary>
/// A series a handler may draw from: only <see cref="Numbering.SeriesFor"/> makes one, after asking <c>numbering.series</c>,
/// so a site that skips the rule does not compile (review m3).
/// </summary>
public readonly record struct ChosenSeries
{
    internal ChosenSeries(string code) => Code = code;

    /// <summary>The series code; null only for <c>default</c>, which no number can be drawn from.</summary>
    public string Code { get; }
}

/// <summary>
/// Lists every series of the command's company in <c>number-series.prefixes/{company}</c> and marks it indexed (Model §3,
/// "Building it once"). Run by the host as the system at start-up for every company not indexed yet and right after
/// <c>company.create</c>; idempotent. Internal: no REST, MCP or UI caller may send it.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Codes">The codes of the company's definition streams (<c>number-series.definition/{company}:{code}</c>).</param>
[ContractName("number-series.index-prefixes")]
[InternalCommand]
[Label("en", "Index number series prefixes")]
[Label("et", "Indekseeri numbriseeriate eesliited")]
public sealed record IndexNumberSeriesPrefixes(
    Guid CommandId,
    [Label("en", "Codes"), Label("et", "Koodid")] IReadOnlyList<string> Codes) : Command(CommandId);

/// <summary>The kernel's decision rule slots.</summary>
public static partial class KernelSlots
{
    /// <summary>
    /// <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3): which series a new document
    /// draws from. A decision rule the kernel declares; its built-in rule is the site's default series. Asked through
    /// <see cref="Numbering.SeriesFor"/> only.
    /// </summary>
    public static readonly ProviderSlot<NumberSeriesRequest, NumberSeriesResult> SeriesChoice =
        ProviderSlot.Chained<NumberSeriesRequest, NumberSeriesResult>("numbering.series", r => new(r.DefaultSeries), Numbering.Check);
}

/// <summary>Number series families, the prefixes record and the one way a handler names its series. Pure.</summary>
public static class Numbering
{
    /// <summary>The kernel record category of the company's series prefixes.</summary>
    public const string PrefixesCategory = "number-series.prefixes";

    /// <summary>The most characters of a family member's suffix.</summary>
    public const int MaxSuffixLength = 20;

    /// <summary>The <c>problem</c> of an answer the prefixes record does not list as a checked member (decision 18).</summary>
    public const string NotCheckedMember = "The series is not a checked member of the family.";

    private const string RuleTitle = "Number series choice";

    /// <summary>The prefixes record of a company: <c>number-series.prefixes/{company}</c>.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Prefixes(CompanyId company) => StreamId.For(PrefixesCategory, company.ToString());

    /// <summary>True when <paramref name="suffix"/> is 1–20 characters of <c>[A-Za-z0-9_-]</c>.</summary>
    /// <param name="suffix">The text after the first ".".</param>
    public static bool IsValidSuffix(string? suffix) =>
        suffix is { Length: > 0 and <= MaxSuffixLength } && suffix.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    /// <summary>
    /// True when a code with a "." has the family shape: a base before the first "." that is non-empty and a valid suffix
    /// after it (so no second "."). A code without "." is not a member.
    /// </summary>
    /// <param name="code">The code.</param>
    public static bool IsMemberCode(string? code)
    {
        var dot = code?.IndexOf('.', StringComparison.Ordinal) ?? -1;
        return dot > 0 && IsValidSuffix(code![(dot + 1)..]);
    }

    /// <summary>True when <paramref name="series"/> is <paramref name="defaultSeries"/> or a member of its family (ordinal).</summary>
    /// <param name="defaultSeries">The default series.</param>
    /// <param name="series">The candidate.</param>
    public static bool InFamily(string defaultSeries, string? series) =>
        series is not null && (string.Equals(series, defaultSeries, StringComparison.Ordinal)
            || (series.Length > defaultSeries.Length + 1
                && series.StartsWith(defaultSeries + ".", StringComparison.Ordinal)
                && IsValidSuffix(series[(defaultSeries.Length + 1)..])));

    /// <summary>
    /// True when two prefixes collide: they are equal, or one is the other followed by one or more ASCII digits. Only then
    /// can two series give the same number, whatever their widths (Model §3, Collision). Ordinal.
    /// </summary>
    /// <param name="p">One prefix.</param>
    /// <param name="q">The other.</param>
    public static bool Collide(string p, string q)
    {
        ArgumentNullException.ThrowIfNull(p);
        ArgumentNullException.ThrowIfNull(q);
        return string.Equals(p, q, StringComparison.Ordinal) || DigitsAfter(p, q) || DigitsAfter(q, p);
    }

    private static bool DigitsAfter(string longer, string shorter) =>
        longer.Length > shorter.Length
        && longer.StartsWith(shorter, StringComparison.Ordinal)
        && longer.AsSpan(shorter.Length).IndexOfAnyExceptInRange('0', '9') < 0;

    /// <summary>
    /// The check of a provider's answer (Model §3): null when the series is the default or default + "." + a valid suffix;
    /// else the problem, with the default filled in. A null or empty series fails. Never throws.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="result">The provider's answer.</param>
    public static string? Check(NumberSeriesRequest request, NumberSeriesResult result)
    {
        var defaultSeries = request?.DefaultSeries ?? string.Empty;
        return request is not null && result is not null && InFamily(defaultSeries, result.Series)
            ? null
            : $"The series must be the document's default series or a member of its family ({defaultSeries}.{{suffix}}).";
    }

    /// <summary>
    /// Asks <see cref="KernelSlots.SeriesChoice"/> for the series a document draws from; the one way to get a
    /// <see cref="ChosenSeries"/>. An answer other than the default must be a <see cref="NumberSeriesKind.Member"/> listed in
    /// <c>number-series.prefixes/{company}</c>, which is then read (decision 18); otherwise the command is refused
    /// <c>kernel.rule-result-invalid</c>. Ask it right before the draw, only when a number will be drawn.
    /// </summary>
    /// <param name="reads">The command's reads.</param>
    /// <param name="request">The request.</param>
    /// <exception cref="RuleRefusedException">The rule refused (missing or failing provider, an invalid answer).</exception>
    public static ChosenSeries SeriesFor(this IReadContext reads, NumberSeriesRequest request)
    {
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(request);
        var answer = reads.Provide(KernelSlots.SeriesChoice, request).Series;
        if (string.Equals(answer, request.DefaultSeries, StringComparison.Ordinal))
        {
            return new ChosenSeries(answer);
        }

        var record = reads.Get<NumberSeriesPrefixesState>(Prefixes(request.Company));
        if (record?.Series.Any(s => s.Kind == NumberSeriesKind.Member && string.Equals(s.Code, answer, StringComparison.Ordinal)) == true)
        {
            return new ChosenSeries(answer);
        }

        // The binding was read by the ask above, so naming its provider reads nothing new.
        var slot = KernelSlots.SeriesChoice.Name;
        var provider = reads.Get<RuleBindingState>(RuleBindings.RecordOf(request.Company, slot))?.Provider ?? RuleBindings.BuiltIn;
        throw new RuleRefusedException(new TypedError(
            KernelErrorCodes.RuleResultInvalid,
            $"The company's rule {RuleTitle} ({slot}) got an answer from {provider} that is not valid: {NotCheckedMember} Choose another provider or the built-in rule.",
            rule: "rule-result-valid",
            suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(SetRuleBinding))!, $"Bind {slot} to another provider or to {RuleBindings.BuiltIn}."),
            args: new Dictionary<string, string>(StringComparer.Ordinal) { ["slot"] = slot, ["provider"] = provider, ["problem"] = NotCheckedMember }));
    }

    /// <summary>
    /// The first series of <paramref name="record"/> whose prefix collides with <paramref name="prefix"/> and that a new
    /// series must not collide with: any series for a member, only members for a base (Model §3, Collision).
    /// </summary>
    /// <param name="record">The prefixes record, or null.</param>
    /// <param name="prefix">The new series' prefix.</param>
    /// <param name="member">True when the new series is a family member.</param>
    /// <param name="colliding">The first colliding series in record order, or null.</param>
    public static bool TryFindCollision(NumberSeriesPrefixesState? record, string prefix, bool member, [NotNullWhen(true)] out NumberSeriesPrefix? colliding)
    {
        colliding = record?.Series.FirstOrDefault(s => (member || s.Kind == NumberSeriesKind.Member) && Collide(s.Prefix, prefix));
        return colliding is not null;
    }
}
