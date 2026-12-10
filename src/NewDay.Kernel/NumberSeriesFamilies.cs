namespace NewDay.Kernel;

/// <summary>
/// <c>number-series.define</c> with families and <c>number-series.index-prefixes</c> (docs/specs/reservation-due-date-numbering-rules.md
/// Model §3, decisions 17 and 23): every definition reads and writes the company's prefixes record
/// <c>number-series.prefixes/{company}</c>, so a family member's numbers are unique in the whole company. Pure.
/// </summary>
internal static class NumberSeriesFamilies
{
    /// <summary>
    /// <c>number-series.define</c>: today's checks, the family shape of a code with ".", create-only, then the prefixes
    /// record. A member needs the record indexed and a prefix that collides with no series of the company; a base needs a
    /// prefix that collides with no member. The series is added to the record (a base creates it, not indexed, when absent).
    /// </summary>
    /// <param name="c">The command.</param>
    /// <param name="reads">The command's reads.</param>
    public static Decision Define(DefineNumberSeries c, IReadContext reads)
    {
        if (!NumberSeries.IsValidCode(c.Code))
        {
            return Decision.Refuse(new TypedError(
                NumberSeriesErrorCodes.InvalidCode, $"Series code '{c.Code}' must not be empty or contain '/' or ':'.", "code", "series-code-valid"));
        }

        var member = c.Code.Contains('.', StringComparison.Ordinal);
        if (member && !Numbering.IsMemberCode(c.Code))
        {
            return Decision.Refuse(new TypedError(
                NumberSeriesErrorCodes.InvalidCode,
                $"Series code '{c.Code}' has a '.', so it names a member of a family: a base without '.', then '.', then 1–{Numbering.MaxSuffixLength} letters, digits, '_' or '-' (e.g. SI.2026).",
                "code",
                "series-code-valid"));
        }

        static TypedError Format(string field, string message) =>
            new(NumberSeriesErrorCodes.InvalidFormat, message, field, "series-format-valid");

        if (c.Prefix is null)
        {
            return Decision.Refuse(Format("prefix", "Give a prefix; it may be empty."));
        }

        if (c.Width is < 0 or > 18)
        {
            return Decision.Refuse(Format("width", "The width must be 0 to 18 digits."));
        }

        if (c.LastSequence < 0)
        {
            return Decision.Refuse(Format("lastSequence", "The last sequence used cannot be negative."));
        }

        var company = reads.Context.Company;
        var stream = NumberSeries.Definition(company, c.Code);
        if (reads.Get<NumberSeriesState>(stream) is not null)
        {
            // Create-only (review m9): a prefix never changes and a series is never removed.
            return Decision.Refuse(new TypedError(NumberSeriesErrorCodes.Exists, $"Number series '{c.Code}' already exists.", "code", "series-code-unique"));
        }

        var record = Numbering.Prefixes(company);
        var prefixes = reads.Get<NumberSeriesPrefixesState>(record);
        if (member && prefixes is not { Indexed: true })
        {
            return Decision.Refuse(new TypedError(
                NumberSeriesErrorCodes.PrefixesNotIndexed,
                $"The company's number series are being indexed, so the family member '{c.Code}' cannot be defined yet; try again in a moment.",
                "code",
                "series-prefixes-indexed"));
        }

        if (Numbering.TryFindCollision(prefixes, c.Prefix, member, out var colliding))
        {
            return Decision.Refuse(new TypedError(
                NumberSeriesErrorCodes.PrefixCollides,
                $"The prefix '{c.Prefix}' can give the same numbers as series {colliding.Code} (prefix '{colliding.Prefix}'); a document number must be unique in the company.",
                "prefix",
                "series-prefix-unique-in-company",
                args: ErrorArgs.Of(("series", colliding.Code))));
        }

        var entry = new NumberSeriesPrefix(c.Code, c.Prefix, member ? NumberSeriesKind.Member : NumberSeriesKind.Base);
        return Decision.Emit(stream, new NumberSeriesDefined(c.Code, c.Prefix, c.Width, c.LastSequence))
            .AndSave(record, new NumberSeriesPrefixesState(prefixes?.Indexed ?? false, [.. prefixes?.Series ?? [], entry]));
    }

    /// <summary>
    /// <c>number-series.index-prefixes</c>: for the system only. Adds every given code the record does not list yet, as
    /// <see cref="NumberSeriesKind.Legacy"/> when it has a "." (it was never checked) and as
    /// <see cref="NumberSeriesKind.Base"/> otherwise, reading each definition, and marks the record indexed. Idempotent: an
    /// indexed record that lists every code is left as it is.
    /// </summary>
    /// <param name="c">The command.</param>
    /// <param name="reads">The command's reads.</param>
    public static Decision Index(IndexNumberSeriesPrefixes c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.System)
        {
            // The existing internal-command refusal (internal-commands IC4; coordinator ruling on RDN78).
            return Decision.Refuse(new TypedError(
                AccessErrorCodes.InternalCommand,
                "number-series.index-prefixes is run only by the platform itself, when it starts and after a company is created.",
                rule: "internal-command"));
        }

        var company = reads.Context.Company;
        var record = Numbering.Prefixes(company);
        var prefixes = reads.Get<NumberSeriesPrefixesState>(record);
        var series = new List<NumberSeriesPrefix>(prefixes?.Series ?? []);
        var listed = new HashSet<string>(series.Select(s => s.Code), StringComparer.Ordinal);
        foreach (var code in c.Codes ?? [])
        {
            if (!NumberSeries.IsValidCode(code) || !listed.Add(code)
                || reads.Get<NumberSeriesState>(NumberSeries.Definition(company, code)) is not { } definition)
            {
                continue;
            }

            series.Add(new NumberSeriesPrefix(code, definition.Prefix, code.Contains('.', StringComparison.Ordinal) ? NumberSeriesKind.Legacy : NumberSeriesKind.Base));
        }

        return prefixes is { Indexed: true } && series.Count == prefixes.Series.Count
            ? Decision.None
            : Decision.Save(record, new NumberSeriesPrefixesState(true, series));
    }
}
