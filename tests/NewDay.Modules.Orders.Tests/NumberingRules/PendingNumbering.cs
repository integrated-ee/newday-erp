using NewDay.Kernel;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// NUMBERING RULE PENDING MEMBERS (test-first, #549). docs/specs/reservation-due-date-numbering-rules.md adds the slot
/// <c>KernelSlots.SeriesChoice</c> and the system command <c>number-series.index-prefixes</c>, whose record the spec does not
/// spell out ("the host passes the codes of the company's definition streams"). A test project cannot add them, so the
/// tests reach them through these helpers. Each body throws until the member exists. THE IMPLEMENTATION REPLACES EACH BODY
/// WITH THE EXPRESSION IN ITS COMMENT (adjusted to the record it defines) and changes nothing else in the tests.
/// <para>The names the spec does give (stream, error codes, rules, texts) are constants here and need no change.</para>
/// </summary>
public static class PendingNumbering
{
    /// <summary>The slot name.</summary>
    public const string SlotName = "numbering.series";

    /// <summary>The contract name of the system command that indexes a company's series.</summary>
    public const string IndexPrefixesContract = "number-series.index-prefixes";

    /// <summary>The category of the kernel record <c>number-series.prefixes/{company}</c>.</summary>
    public const string PrefixesCategory = "number-series.prefixes";

    public const string PrefixCollides = "number-series.prefix-collides";
    public const string PrefixCollidesRule = "series-prefix-unique-in-company";
    public const string PrefixesNotIndexed = "number-series.prefixes-not-indexed";
    public const string PrefixesNotIndexedRule = "series-prefixes-indexed";

    /// <summary>The <c>problem</c> of <c>kernel.rule-result-invalid</c> for an answer the prefixes record does not list as a checked member (decision 18).</summary>
    public const string NotCheckedMember = "The series is not a checked member of the family.";

    /// <summary>The start of the slot check's text (Model §3); the parenthesis after it is "({default}.{suffix})".</summary>
    public const string FamilyCheck = "The series must be the document's default series or a member of its family";

    private static NotImplementedException Pending(string member) => new($"Numbering rule pending member: {member} (#549).");

    /// <summary><c>number-series.prefixes/{company}</c> (the key is the company, as the definition streams' <c>{company}:{code}</c>).</summary>
    public static StreamId PrefixesOf(CompanyId company) => StreamId.For(PrefixesCategory, company.ToString());

    /// <summary><c>KernelSlots.SeriesChoice</c></summary>
    public static ProviderSlot<NumberSeriesRequest, NumberSeriesResult> Slot => KernelSlots.SeriesChoice;

    /// <summary><c>new IndexNumberSeriesPrefixes(commandId, codes)</c>: <c>number-series.index-prefixes</c> with the codes of the company's definition streams.</summary>
    public static Command IndexPrefixes(Guid commandId, IReadOnlyList<string> codes) => new IndexNumberSeriesPrefixes(commandId, codes);
}
