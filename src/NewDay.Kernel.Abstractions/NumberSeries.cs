namespace NewDay.Kernel;

/// <summary>
/// Number series as master data. A series belongs to a company and has a code (what handlers ask
/// for with <see cref="Decision.WithNumber(ChosenSeries, Func{DrawnNumber, Decision})"/>), a prefix and a zero-padding width. It is created by
/// the <c>number-series.define</c> command, which the kernel always installs; its definition lives
/// in the stream <see cref="Definition"/>. The last sequence drawn is kept by the kernel, outside the
/// stream: draws are gapless and unique per company and series.
/// <para>A series defined by a plan can be drawn from by later plans, not by later steps of the same plan.</para>
/// </summary>
public static class NumberSeries
{
    /// <summary>The stream category of series definitions.</summary>
    public const string DefinitionCategory = "number-series.definition";

    /// <summary>The definition stream of a series: key <c>{company}:{code}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The series code.</param>
    public static StreamId Definition(CompanyId company, string code) => StreamId.For(DefinitionCategory, company + ":" + code);

    /// <summary>The company and code of a definition stream.</summary>
    /// <param name="stream">A stream of category <see cref="DefinitionCategory"/>.</param>
    /// <exception cref="ArgumentException">The stream is not a definition stream.</exception>
    public static (CompanyId Company, string Code) ParseDefinition(StreamId stream)
    {
        var colon = stream.Key?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        if (stream.Category != DefinitionCategory || colon <= 0 || colon == stream.Key!.Length - 1
            || !Guid.TryParseExact(stream.Key[..colon], "D", out var company))
        {
            throw new ArgumentException($"'{stream}' is not a number series definition stream.", nameof(stream));
        }

        return (new CompanyId(company), stream.Key[(colon + 1)..]);
    }

    /// <summary>
    /// A number of a series: the prefix and the sequence zero-padded to the width, e.g. <c>SI-</c>, 5, 42 → <c>SI-00042</c>.
    /// The one formatter of draws and of what the setup list shows as the next number (docs/specs/ui-polish.md U46).
    /// </summary>
    /// <param name="prefix">The prefix.</param>
    /// <param name="width">The zero-padding width; 0 for none.</param>
    /// <param name="sequence">The sequence, from 1.</param>
    public static string Format(string prefix, int width, long sequence) =>
        prefix + sequence.ToString("D" + width.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>True when <paramref name="code"/> can name a series: not empty or white space, without '/' or ':'.</summary>
    /// <param name="code">The candidate code.</param>
    public static bool IsValidCode(string? code) =>
        !string.IsNullOrWhiteSpace(code) && code.IndexOfAny(['/', ':']) < 0;
}

/// <summary>Error codes of <c>number-series.define</c>.</summary>
public static class NumberSeriesErrorCodes
{
    /// <summary>The company already has a series with this code.</summary>
    [Text("en", "The company already has a number series with this code.")]
    [Text("et", "Ettevõttel on selle koodiga numbriseeria juba olemas.")]
    public const string Exists = "number-series.exists";

    /// <summary>The code is empty or contains '/' or ':'.</summary>
    [Text("en", "The number series code is not valid.")]
    [Text("et", "Numbriseeria kood ei sobi.")]
    public const string InvalidCode = "number-series.invalid-code";

    /// <summary>The width is outside 0 to 18, the prefix is null, or the last sequence is negative.</summary>
    [Text("en", "The number format is not valid.")]
    [Text("et", "Numbri vorming ei sobi.")]
    public const string InvalidFormat = "number-series.invalid-format";

    /// <summary>
    /// A family member's prefix can give a number another series of the company gives, or a base's prefix one a member
    /// gives (docs/specs/reservation-due-date-numbering-rules.md decision 17). Field <c>prefix</c>, rule
    /// <c>series-prefix-unique-in-company</c>, arg <c>series</c>: the first colliding code.
    /// </summary>
    [Text("en", "The prefix can give the same numbers as series {series}.")]
    [Text("et", "Eesliide võib anda samu numbreid kui seeria {series}.")]
    public const string PrefixCollides = "number-series.prefix-collides";

    /// <summary>
    /// A family member is defined before the host indexed the company's series (Model §3). Field <c>code</c>, rule
    /// <c>series-prefixes-indexed</c>.
    /// </summary>
    [Text("en", "The company's number series are being indexed; try again in a moment.")]
    [Text("et", "Ettevõtte numbriseeriaid indekseeritakse; proovi hetke pärast uuesti.")]
    public const string PrefixesNotIndexed = "number-series.prefixes-not-indexed";

    /// <summary>
    /// An agent or a plugin committed a define of a family member (a code with ".") or of a series continuing after a
    /// last sequence above 0 (docs/specs/reservation-due-date-numbering-rules.md decision 26, #549). Field <c>code</c>
    /// for a member, else <c>lastSequence</c>; rule <c>person-required</c>; no suggestion. Raised by the kernel through
    /// <see cref="IPersonCommitRule"/>; a simulation carries it as a warning.
    /// </summary>
    [Text("en", "Only a person can define a family member or a series that continues after a number above 0.")]
    [Text("et", "Pereliiget või seeriat, mis jätkub nullist suurema numbri järel, saab määrata ainult inimene.")]
    public const string NeedsPerson = "number-series.needs-person";
}

/// <summary>
/// Defines a number series for the command's company. Create-only: a prefix never changes and a series is never removed.
/// A code with a "." is a member of the family of the code before it (<c>SI.2026</c>), which a number rule may choose; its
/// prefix may give no number any other series of the company gives (docs/specs/reservation-due-date-numbering-rules.md).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The series code, e.g. <c>SI</c> or the family member <c>SI.2026</c>; non-empty, without '/' or ':'.</param>
/// <param name="Prefix">Text before the sequence, e.g. <c>SI-</c>; may be empty.</param>
/// <param name="Width">Zero-padding width of the sequence, 0 to 18; 0 means none.</param>
/// <param name="LastSequence">The last sequence already used (e.g. when migrating); the first draw gets this plus one.</param>
[ContractName("number-series.define")]
[Label("en", "Define number series")]
[Label("et", "Määra numbriseeria")]
public sealed record DefineNumberSeries(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")]
    [Hint("en", "A code like SI.2026 is a member of series SI's family; a number rule may choose it.")]
    [Hint("et", "Kood kujul SI.2026 kuulub seeria SI perre; numbrireegel võib selle valida.")]
    string Code,
    [Label("en", "Prefix"), Label("et", "Eesliide")] string Prefix,
    [Label("en", "Width"), Label("et", "Laius")] int Width,
    [Label("en", "Last sequence"), Label("et", "Viimane järjenumber")]
    [Hint("en", "The last number already used; the first new number follows it. Above 0, only a person can define the series.")]
    [Hint("et", "Viimane juba kasutatud number; esimene uus number tuleb selle järel. Kui see on nullist suurem, saab seeria määrata ainult inimene.")]
    long LastSequence = 0) : Command(CommandId), IPersonCommitRule
{
    /// <summary>
    /// Only a person commits a define of a family member (a code containing ".") or of a series that continues after a
    /// last sequence above 0 (decision 26, #549). Field <c>code</c> for a member, else <c>lastSequence</c>. A null or
    /// empty code is not a member: the handler refuses it <c>number-series.invalid-code</c>.
    /// </summary>
    /// <returns>The refusal for an agent or a plugin, or null when anyone with the scope may commit it.</returns>
    public TypedError? PersonRequired()
    {
        if (!string.IsNullOrEmpty(Code) && Code.Contains('.', StringComparison.Ordinal))
            return NeedsPerson("code", "Only a person can define a family member (a code containing '.').");
        if (LastSequence > 0)
            return NeedsPerson("lastSequence", "Only a person can define a series that continues after a number above 0.");
        return null;
    }

    private static TypedError NeedsPerson(string field, string message) =>
        new(NumberSeriesErrorCodes.NeedsPerson, message, field, "person-required");
}

/// <summary>A number series was defined.</summary>
/// <param name="Code">The series code.</param>
/// <param name="Prefix">The prefix.</param>
/// <param name="Width">The zero-padding width.</param>
/// <param name="LastSequence">The last sequence already used when it was defined.</param>
[ContractName("number-series.defined")]
[Label("en", "Number series defined"), Label("et", "Numbriseeria määratud")]
public sealed record NumberSeriesDefined(string Code, string Prefix, int Width, long LastSequence) : Event;

/// <summary>The state of a definition stream.</summary>
/// <param name="Code">The series code.</param>
/// <param name="Prefix">The prefix.</param>
/// <param name="Width">The zero-padding width.</param>
public sealed record NumberSeriesState(string Code, string Prefix, int Width);
