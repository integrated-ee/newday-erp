namespace NewDay.Modules.Reporting;

// The generic XBRL 2.1 instance writer (docs/specs/annual-report.md decisions 4 and 15). XBRL 2.1 is an international
// standard; a localization's format builds the instance from the computed report and its own data.

/// <summary>The base ids of the contexts a fact may use (decision 15).</summary>
public static class XbrlContextBases
{
    /// <summary>The instant of the current year's last day.</summary>
    public const string CurrentEnd = "CY_END";

    /// <summary>The current year's duration.</summary>
    public const string Current = "CY";

    /// <summary>The instant of the prior year's last day.</summary>
    public const string PriorEnd = "PY_END";

    /// <summary>The prior year's duration.</summary>
    public const string Prior = "PY";
}

/// <summary>A namespace the format declares on the root, after the core's.</summary>
/// <param name="Prefix">The prefix, e.g. <c>t</c>.</param>
/// <param name="Uri">The namespace URI.</param>
public sealed record XbrlNamespace(string Prefix, string Uri);

/// <summary>A year's dates for the contexts.</summary>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
public sealed record XbrlPeriod(DateOnly Start, DateOnly End);

/// <summary>A numeric fact in EUR with two decimals.</summary>
/// <param name="Element">The element's QName.</param>
/// <param name="ContextBase">One of <see cref="XbrlContextBases"/>.</param>
/// <param name="Members">The dimension members of the fact's context; empty for the base context.</param>
/// <param name="Value">The amount.</param>
public sealed record XbrlFact(string Element, string ContextBase, IReadOnlyList<XbrlMember> Members, decimal Value);

/// <summary>An XBRL instance: no contexts; the writer derives them from the facts (decision 15).</summary>
/// <param name="SchemaRef">The schema reference URL.</param>
/// <param name="Namespaces">The format's namespaces, declared after the core's in this order.</param>
/// <param name="EntityScheme">The entity identifier scheme.</param>
/// <param name="EntityIdentifier">The entity identifier.</param>
/// <param name="Current">The current year.</param>
/// <param name="Prior">The prior year, or null when there is no prior column.</param>
/// <param name="Facts">The facts, in the order they are written.</param>
public sealed record XbrlInstance(
    string SchemaRef,
    IReadOnlyList<XbrlNamespace> Namespaces,
    string EntityScheme,
    string EntityIdentifier,
    XbrlPeriod Current,
    XbrlPeriod? Prior,
    IReadOnlyList<XbrlFact> Facts);

/// <summary>Writes an <see cref="XbrlInstance"/> canonically (decision 15). Pure.</summary>
public static class XbrlInstanceWriter
{
    /// <summary>The instance as UTF-8 bytes without BOM, <c>\n</c> line ends, two-space indentation.</summary>
    /// <param name="instance">The instance.</param>
    public static byte[] Write(XbrlInstance instance) => throw new NotImplementedException();
}

/// <summary>Turns a computed report into XBRL facts as decision 15 says. Pure.</summary>
public static class AnnualReportXbrl
{
    /// <summary>
    /// One fact per (line, column) in statement and line order, current before prior: balance sheet lines on
    /// <c>CY_END</c>/<c>PY_END</c>, income statement lines on <c>CY</c>/<c>PY</c>; written when not zero or the line is
    /// required; none for headings and for a column that does not exist. Each fact carries its line's element and members.
    /// </summary>
    /// <param name="input">The format's input.</param>
    public static IReadOnlyList<XbrlFact> Facts(AnnualReportFormatInput input) => throw new NotImplementedException();
}
