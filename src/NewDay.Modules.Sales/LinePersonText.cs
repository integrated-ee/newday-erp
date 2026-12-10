using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Sales;

// Invoice line person names (docs/specs/invoice-line-person-names.md, #508).

/// <summary>
/// A line's text as it names a person (spec invoice-line-person-names decision 9): sealed with that person's document
/// key, like the customer's name on the same invoice. Used by <see cref="SalesLine.PersonText"/>,
/// <see cref="PostedSalesLine.PersonText"/> and the e-invoice line's <c>PersonItemName</c>.
/// </summary>
/// <param name="SubjectKind">The person's subject kind; always set (Projects passes <c>resource</c>). Sales names no module.</param>
/// <param name="SubjectId">The person's subject id; never empty.</param>
/// <param name="Text">The line text with the person's name.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record LinePersonText(
    [Label("en", "Subject kind"), Label("et", "Andmesubjekti liik")] string SubjectKind,
    [Label("en", "Subject"), Label("et", "Andmesubjekt")] Guid SubjectId,
    [PersonalData(SalesStreams.CustomerPartyKind, nameof(SubjectId), KindMember = nameof(SubjectKind), Document = true)]
    [Label("en", "Text"), Label("et", "Tekst")] string Text);

/// <summary>The display text of a sales document line (spec invoice-line-person-names decision 9, <i>Model</i>).</summary>
public static class SalesLineText
{
    /// <summary>
    /// What a line shows: <paramref name="personText"/>'s text unless it is null or reads as
    /// <see cref="ErasedPersonalData.Placeholder"/>, else <paramref name="description"/>.
    /// </summary>
    /// <param name="description">The line's plaintext description.</param>
    /// <param name="personText">The line's person text, as opened, or null.</param>
    public static string Display(string description, LinePersonText? personText) =>
        personText is { Text: { } text } && !IsErased(personText) ? text : description;

    /// <summary>
    /// True when <paramref name="personText"/> is set and its text opens as <see cref="ErasedPersonalData.Placeholder"/>:
    /// the person was erased (spec invoice-line-person-names decision 9, N2). Only the whole placeholder counts.
    /// </summary>
    /// <param name="personText">The line's person text, as opened, or null.</param>
    public static bool IsErased(LinePersonText? personText) =>
        personText is not null && string.Equals(personText.Text?.Trim(), ErasedPersonalData.Placeholder, StringComparison.Ordinal);

    /// <summary>
    /// The checks of a caller's <see cref="SalesLine.PersonText"/> on <c>sales.post-invoice</c> and
    /// <c>sales.post-standalone-credit-memo</c> (decision 9): a well-formed kind, a subject id, a subject some module
    /// holds, a text. The first failure of the line is added as <see cref="SalesErrors.PersonTextInvalid"/>.
    /// </summary>
    /// <param name="line">The command line, or null.</param>
    /// <param name="index">The line's index.</param>
    /// <param name="reads">The decision's reads.</param>
    /// <param name="errors">The errors found so far.</param>
    internal static void Check(SalesLine? line, int index, IReadContext reads, List<TypedError> errors)
    {
        if (line?.PersonText is not { } person)
        {
            return;
        }

        var at = string.Create(CultureInfo.InvariantCulture, $"lines[{index}].personText");
        if (!PersonalDataAttribute.IsValidKind(person.SubjectKind))
        {
            errors.Add(Invalid(at + ".subjectKind", "person-kind-valid", "The person text's subject kind is not a valid kind."));
        }
        else if (person.SubjectId == Guid.Empty)
        {
            errors.Add(Invalid(at + ".subjectId", "person-subject-set", "The person text needs its subject's id."));
        }
        else if (reads.Provide(PersonalDataSlots.Subjects, new PersonalDataSubject(person.SubjectKind, person.SubjectId)) is null)
        {
            errors.Add(Invalid(at + ".subjectId", "person-subject-known", "No module knows the person text's subject."));
        }
        else if (string.IsNullOrWhiteSpace(person.Text))
        {
            errors.Add(Invalid(at + ".text", "person-text-set", "The person text is empty."));
        }
    }

    private static TypedError Invalid(string field, string rule, string message) =>
        new(SalesErrors.PersonTextInvalid, message, field, rule);
}
