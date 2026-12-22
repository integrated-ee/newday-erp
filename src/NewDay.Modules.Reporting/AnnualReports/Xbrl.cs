using System.Globalization;
using System.Text;
using System.Xml;
using NewDay.Kernel;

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
/// <param name="Decimals">The decimals every amount is written with and stated to: 0, 1 or 2.</param>
public sealed record XbrlInstance(
    string SchemaRef,
    IReadOnlyList<XbrlNamespace> Namespaces,
    string EntityScheme,
    string EntityIdentifier,
    XbrlPeriod Current,
    XbrlPeriod? Prior,
    IReadOnlyList<XbrlFact> Facts,
    int Decimals = 2); // stub for tests (#822): the writer does not read it yet

/// <summary>Writes an <see cref="XbrlInstance"/> canonically (decision 15). Pure.</summary>
public static class XbrlInstanceWriter
{
    /// <summary>The instance as UTF-8 bytes without BOM, <c>\n</c> line ends, two-space indentation.</summary>
    /// <param name="instance">The instance.</param>
    /// <exception cref="XbrlInstanceException">The instance is not writable: <see cref="Check"/> found errors.</exception>
    public static byte[] Write(XbrlInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (Check(instance) is { Count: > 0 } errors)
        {
            throw new XbrlInstanceException(errors);
        }

        var namespaces = instance.Namespaces ?? [];
        string UriOf(string prefix) =>
            namespaces.FirstOrDefault(n => string.Equals(n.Prefix, prefix, StringComparison.Ordinal))?.Uri
            ?? throw new ArgumentException($"The prefix {prefix} is not one of the instance's namespaces.", nameof(instance));

        // The contexts the facts use: per base in the fixed order, the plain context first, then the member contexts
        // numbered from 2 in order of first use (decision 15).
        var facts = instance.Facts ?? [];
        var contexts = new List<(string Id, string Base, IReadOnlyList<XbrlMember> Members)>();
        var factContexts = new string[facts.Count];
        foreach (var contextBase in Bases)
        {
            if (facts.Any(f => f.ContextBase == contextBase && (f.Members ?? []).Count == 0))
            {
                contexts.Add((contextBase, contextBase, []));
            }

            var numbered = new List<(string Key, string Id, IReadOnlyList<XbrlMember> Members)>();
            for (var i = 0; i < facts.Count; i++)
            {
                if (facts[i].ContextBase != contextBase)
                {
                    continue;
                }

                var members = Canonical(facts[i].Members);
                if (members.Count == 0)
                {
                    factContexts[i] = contextBase;
                    continue;
                }

                var key = string.Join("\n", members.Select(m => m.Dimension + "=" + m.Member));
                var found = numbered.FindIndex(n => n.Key == key);
                if (found < 0)
                {
                    numbered.Add((key, contextBase + "-" + (numbered.Count + 2).ToString(CultureInfo.InvariantCulture), members));
                    found = numbered.Count - 1;
                }

                factContexts[i] = numbered[found].Id;
            }

            contexts.AddRange(numbered.Select(n => (n.Id, contextBase, n.Members)));
        }

        if (factContexts.Any(c => c is null))
        {
            throw new ArgumentException("A fact's context base is not one of CY_END, CY, PY_END and PY.", nameof(instance));
        }

        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
            OmitXmlDeclaration = false,
        };
        using var stream = new MemoryStream();
        using (var xml = XmlWriter.Create(stream, settings))
        {
            xml.WriteStartDocument();
            xml.WriteStartElement("xbrli", "xbrl", XbrliNs);

            // Declared explicitly, in the fixed order of decision 15 (the writer would put its own element's last).
            xml.WriteAttributeString("xmlns", "xbrli", null, XbrliNs);
            xml.WriteAttributeString("xmlns", "link", null, LinkNs);
            xml.WriteAttributeString("xmlns", "xlink", null, XlinkNs);
            xml.WriteAttributeString("xmlns", "iso4217", null, Iso4217Ns);
            if (contexts.Any(c => c.Members.Count > 0))
            {
                xml.WriteAttributeString("xmlns", "xbrldi", null, XbrldiNs);
            }

            foreach (var ns in namespaces)
            {
                xml.WriteAttributeString("xmlns", ns.Prefix, null, ns.Uri);
            }

            xml.WriteStartElement("link", "schemaRef", LinkNs);
            xml.WriteAttributeString("xlink", "type", XlinkNs, "simple");
            xml.WriteAttributeString("xlink", "href", XlinkNs, instance.SchemaRef);
            xml.WriteEndElement();

            foreach (var (id, contextBase, members) in contexts)
            {
                var period = contextBase is XbrlContextBases.Current or XbrlContextBases.CurrentEnd
                    ? instance.Current
                    : instance.Prior ?? throw new ArgumentException("A fact uses a prior context but the instance has no prior year.", nameof(instance));
                xml.WriteStartElement("xbrli", "context", XbrliNs);
                xml.WriteAttributeString("id", id);
                xml.WriteStartElement("xbrli", "entity", XbrliNs);
                xml.WriteStartElement("xbrli", "identifier", XbrliNs);
                xml.WriteAttributeString("scheme", instance.EntityScheme);
                xml.WriteString(instance.EntityIdentifier);
                xml.WriteEndElement();
                xml.WriteEndElement();
                xml.WriteStartElement("xbrli", "period", XbrliNs);
                if (contextBase is XbrlContextBases.CurrentEnd or XbrlContextBases.PriorEnd)
                {
                    xml.WriteElementString("xbrli", "instant", XbrliNs, Date(period.End));
                }
                else
                {
                    xml.WriteElementString("xbrli", "startDate", XbrliNs, Date(period.Start));
                    xml.WriteElementString("xbrli", "endDate", XbrliNs, Date(period.End));
                }

                xml.WriteEndElement();
                if (members.Count > 0)
                {
                    xml.WriteStartElement("xbrli", "scenario", XbrliNs);
                    foreach (var member in members)
                    {
                        xml.WriteStartElement("xbrldi", "explicitMember", XbrldiNs);
                        xml.WriteAttributeString("dimension", member.Dimension);
                        xml.WriteString(member.Member);
                        xml.WriteEndElement();
                    }

                    xml.WriteEndElement();
                }

                xml.WriteEndElement();
            }

            xml.WriteStartElement("xbrli", "unit", XbrliNs);
            xml.WriteAttributeString("id", Unit);
            xml.WriteElementString("xbrli", "measure", XbrliNs, "iso4217:" + Unit);
            xml.WriteEndElement();

            for (var i = 0; i < facts.Count; i++)
            {
                var fact = facts[i];
                var colon = fact.Element.IndexOf(':', StringComparison.Ordinal);
                if (colon <= 0 || colon == fact.Element.Length - 1)
                {
                    throw new ArgumentException($"The element {fact.Element} is not a prefixed name.", nameof(instance));
                }

                var prefix = fact.Element[..colon];
                xml.WriteStartElement(prefix, fact.Element[(colon + 1)..], UriOf(prefix));
                xml.WriteAttributeString("contextRef", factContexts[i]);
                xml.WriteAttributeString("unitRef", Unit);
                xml.WriteAttributeString("decimals", "2");
                xml.WriteString(Amount(fact.Value));
                xml.WriteEndElement();
            }

            xml.WriteEndElement();
            xml.WriteEndDocument();
        }

        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    /// <summary>
    /// The instance's problems as typed errors (<c>annual-report.format-invalid</c>, field <c>definition</c>, rule
    /// <c>format-valid</c>): a format namespace prefix that is empty, reserved by the core's declarations (<c>xbrli</c>,
    /// <c>link</c>, <c>xlink</c>, <c>iso4217</c>, <c>xbrldi</c>, <c>xml</c>, <c>xmlns</c>) or declared twice; a fact whose
    /// element or dimension names no declared prefix; an unknown context base; a prior context without a prior year; an
    /// amount with more than two decimals. <see cref="Write"/> refuses such an instance; the read reports these errors.
    /// </summary>
    /// <param name="instance">The instance.</param>
    public static IReadOnlyList<TypedError> Check(XbrlInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var errors = new List<TypedError>();
        void Add(string reason, params (string Name, string? Value)[] args) => errors.Add(new TypedError(
            AnnualReportErrors.FormatInvalid,
            $"The annual report format wrote an invalid XBRL instance: {reason}",
            "definition",
            "format-valid",
            args: ErrorArgs.Of([("reason", reason), .. args])));

        var prefixes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var ns in instance.Namespaces ?? [])
        {
            if (string.IsNullOrWhiteSpace(ns?.Prefix) || string.IsNullOrWhiteSpace(ns.Uri))
            {
                Add("a namespace has no prefix or no URI.");
            }
            else if (Reserved.Contains(ns.Prefix))
            {
                Add($"the prefix {ns.Prefix} is the core's own.", ("prefix", ns.Prefix));
            }
            else if (!prefixes.Add(ns.Prefix))
            {
                Add($"the prefix {ns.Prefix} is declared twice.", ("prefix", ns.Prefix));
            }
        }

        bool Known(string? name) => name is not null && name.IndexOf(':', StringComparison.Ordinal) is > 0 and var colon && prefixes.Contains(name[..colon]);
        foreach (var fact in instance.Facts ?? [])
        {
            if (!Known(fact.Element))
            {
                Add($"the element {fact.Element} names no declared prefix.", ("element", fact.Element));
            }

            foreach (var member in fact.Members ?? [])
            {
                if (!Known(member.Dimension) || !Known(member.Member))
                {
                    Add($"the member {member.Dimension}={member.Member} of {fact.Element} names no declared prefix.", ("element", fact.Element));
                }
            }

            if (!Bases.Contains(fact.ContextBase))
            {
                Add($"the context base {fact.ContextBase} of {fact.Element} is not one of CY_END, CY, PY_END and PY.", ("element", fact.Element));
            }
            else if (instance.Prior is null && fact.ContextBase is XbrlContextBases.PriorEnd or XbrlContextBases.Prior)
            {
                Add($"{fact.Element} uses a prior context but the instance has no prior year.", ("element", fact.Element));
            }

            if (decimal.Round(fact.Value, 2) != fact.Value)
            {
                Add($"the amount {fact.Value.ToString(CultureInfo.InvariantCulture)} of {fact.Element} has more than two decimals.", ("element", fact.Element));
            }
        }

        return errors;
    }

    /// <summary>An amount in invariant culture with exactly two decimals (decision 15); never a negative zero.</summary>
    /// <param name="value">The amount, at most two decimals.</param>
    /// <exception cref="ArgumentOutOfRangeException">The amount has more than two decimals: it is never rounded silently.</exception>
    public static string Amount(decimal value) =>
        decimal.Round(value, 2) != value
            ? throw new ArgumentOutOfRangeException(nameof(value), value, "An XBRL amount has at most two decimals.")
            : (value == 0m ? 0m : value).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>The prefixes the writer declares itself, and the XML ones.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) { "xbrli", "link", "xlink", "iso4217", "xbrldi", "xml", "xmlns" };

    private const string XbrliNs = "http://www.xbrl.org/2003/instance";
    private const string LinkNs = "http://www.xbrl.org/2003/linkbase";
    private const string XlinkNs = "http://www.w3.org/1999/xlink";
    private const string Iso4217Ns = "http://www.xbrl.org/2003/iso4217";
    private const string XbrldiNs = "http://xbrl.org/2006/xbrldi";
    private const string Unit = "EUR";

    private static readonly string[] Bases = [XbrlContextBases.CurrentEnd, XbrlContextBases.Current, XbrlContextBases.PriorEnd, XbrlContextBases.Prior];

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The members sorted by dimension QName, then member QName (ordinal); duplicates are kept as given.</summary>
    private static IReadOnlyList<XbrlMember> Canonical(IReadOnlyList<XbrlMember>? members) =>
        [.. (members ?? []).OrderBy(m => m.Dimension, StringComparer.Ordinal).ThenBy(m => m.Member, StringComparer.Ordinal)];
}

/// <summary>An XBRL instance the writer refuses, with the typed errors of <see cref="XbrlInstanceWriter.Check"/>.</summary>
/// <param name="errors">The errors.</param>
public sealed class XbrlInstanceException(IReadOnlyList<TypedError> errors)
    : ArgumentException(string.Join(" ", errors.Select(e => e.Message)))
{
    /// <summary>The errors (<c>annual-report.format-invalid</c>).</summary>
    public IReadOnlyList<TypedError> Errors { get; } = errors;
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
    public static IReadOnlyList<XbrlFact> Facts(AnnualReportFormatInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var facts = new List<XbrlFact>();
        foreach (var statement in input.Statements)
        {
            var balance = statement.Kind == StatementKind.BalanceAtEnd;
            foreach (var line in statement.Lines)
            {
                if (line.Kind == AnnualReportLineKind.Heading || string.IsNullOrEmpty(line.Element))
                {
                    continue;
                }

                if (line.Current is { } current && (current.Value != 0m || line.Required))
                {
                    facts.Add(new XbrlFact(line.Element, balance ? XbrlContextBases.CurrentEnd : XbrlContextBases.Current, line.Members, current.Value));
                }

                if (input.PriorYear is not null && line.Prior is { } prior && (prior.Value != 0m || line.Required))
                {
                    facts.Add(new XbrlFact(line.Element, balance ? XbrlContextBases.PriorEnd : XbrlContextBases.Prior, line.Members, prior.Value));
                }
            }
        }

        return facts;
    }
}
