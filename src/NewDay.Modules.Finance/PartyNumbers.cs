using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Which number of a party a <see cref="PartyNumberProblem"/> is about.</summary>
public enum PartyNumber
{
    /// <summary>The business register code.</summary>
    RegistrationNumber,

    /// <summary>The VAT (tax) registration number.</summary>
    VatNumber,
}

/// <summary>
/// What <see cref="PartySlots.Numbers"/> is asked about: a customer's or vendor's numbers and country as they will be after
/// the command (spec docs/specs/slice-4/parties.md decision 3).
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="PartyKind"><c>customer</c> or <c>vendor</c>.</param>
/// <param name="CountryCode">The party's country (ISO 3166-1 alpha-2, upper case), or null when it has none.</param>
/// <param name="RegistrationNumber">The registration number (trimmed), or null.</param>
/// <param name="VatNumber">The VAT number (trimmed), or null.</param>
public sealed record PartyNumbersRequest(CompanyId Company, string PartyKind, string? CountryCode, string? RegistrationNumber, string? VatNumber);

/// <summary>A registration or VAT number a localization refuses, with the typed error's code, message and rule.</summary>
/// <param name="Number">Which number.</param>
/// <param name="Code">The stable error code, owned by the localization, e.g. <c>localization.ee.invalid-vat-number</c>.</param>
/// <param name="Message">Why, in English.</param>
/// <param name="Rule">The rule, e.g. <c>ee-vat-number</c>.</param>
public sealed record PartyNumberProblem(PartyNumber Number, string Code, string Message, string Rule);

/// <summary>
/// The format check of party numbers (spec docs/specs/slice-4/parties.md decision 3): the core knows no country (design
/// rule 8), so each localization adds the problems it sees for the companies it serves; chained, starting from none.
/// Asked by <c>customer.create</c>, <c>vendor.create</c> and by an update that gives a number or a country.
/// </summary>
public static class PartySlots
{
    /// <summary>
    /// The problems with a party's registration and VAT number; starts empty. A later provider keeps every problem (number
    /// and code), since each refuses the command (spec period-close erratum #909).
    /// </summary>
    public static readonly ProviderSlot<PartyNumbersRequest, IReadOnlyList<PartyNumberProblem>> Numbers =
        ProviderSlot.Chained<PartyNumbersRequest, IReadOnlyList<PartyNumberProblem>>(
            "finance.party-numbers",
            _ => [],
            keeps: problems => problems.Select(p => new KeptAnswer($"{p.Code} ({p.Number})")));

    /// <summary>
    /// The form a party's registration number is stored in (spec docs/specs/registration-normalisation.md decision 1):
    /// asked by <c>customer.create</c>, <c>vendor.create</c> and their updates whenever the command gives a registration
    /// number that is not blank, with the trimmed value; starts from that value, so the core stores it as entered. Each
    /// localization may rewrite it (e.g. <see cref="RegistrationNumbers.Compact"/>); every check and the stored value use
    /// the answer.
    /// </summary>
    public static readonly ProviderSlot<PartyRegistrationNumberRequest, string> RegistrationNumberForm =
        ProviderSlot.Chained<PartyRegistrationNumberRequest, string>("finance.party-registration-number", r => r.RegistrationNumber);
}

/// <summary>
/// What <see cref="PartySlots.RegistrationNumberForm"/> is asked about (spec docs/specs/registration-normalisation.md).
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="PartyKind"><c>customer</c> or <c>vendor</c>.</param>
/// <param name="CountryCode">The party's country after the command (ISO 3166-1 alpha-2, upper case), or null.</param>
/// <param name="RegistrationNumber">The registration number the command gives, trimmed; never blank.</param>
public sealed record PartyRegistrationNumberRequest(CompanyId Company, string PartyKind, string? CountryCode, string RegistrationNumber);

/// <summary>
/// Country-neutral forms of a registration number (spec docs/specs/registration-normalisation.md decision 2). The core
/// applies none on its own; a localization chooses one for its parties (<see cref="PartySlots.RegistrationNumberForm"/>)
/// and its annexes (<c>TaxReturnAnnexDefinition.RegistrationForm</c>).
/// </summary>
public static class RegistrationNumbers
{
    /// <summary>
    /// The compact form: every white-space character (<see cref="char.IsWhiteSpace(char)"/>, e.g. space, tab, line breaks,
    /// U+00A0, U+2007, U+202F) and every format character (Unicode category Cf, e.g. U+200B, U+2060, U+FEFF, U+00AD)
    /// removed (by rune, so above the BMP too), ASCII a-z upper-cased and the rest kept in order, hyphens, dots and slashes included. Null when
    /// <paramref name="registrationNumber"/> is null or nothing is left.
    /// </summary>
    /// <param name="registrationNumber">The registration number as entered or posted, or null.</param>
    public static string? Compact(string? registrationNumber)
    {
        if (registrationNumber is null)
        {
            return null;
        }

        if (IsCompact(registrationNumber))
        {
            return registrationNumber.Length == 0 ? null : registrationNumber;
        }

        // By rune, so a format character above the BMP (e.g. U+E0001 language tag) goes as a whole, never half a pair; a lone
        // surrogate is kept as it is (the shape rules refuse it).
        var builder = new System.Text.StringBuilder(registrationNumber.Length);
        var rest = registrationNumber.AsSpan();
        while (!rest.IsEmpty)
        {
            if (System.Text.Rune.DecodeFromUtf16(rest, out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
            {
                builder.Append(rest[0]);
                rest = rest[1..];
                continue;
            }

            if (!System.Text.Rune.IsWhiteSpace(rune) && System.Text.Rune.GetUnicodeCategory(rune) != System.Globalization.UnicodeCategory.Format)
            {
                // Only ASCII a-z is upper-cased: no culture or Unicode case mapping changes a number's other letters.
                if (rune.Value is >= 'a' and <= 'z')
                {
                    builder.Append((char)(rune.Value - ('a' - 'A')));
                }
                else
                {
                    builder.Append(rest[..consumed]);
                }
            }

            rest = rest[consumed..];
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    /// <summary>True when <see cref="Compact"/> would return <paramref name="text"/> unchanged: no white space, surrogate, format character or ASCII lower case.</summary>
    private static bool IsCompact(string text)
    {
        foreach (var ch in text)
        {
            if (char.IsAsciiLetterLower(ch) || char.IsWhiteSpace(ch) || char.IsSurrogate(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format)
            {
                return false;
            }
        }

        return true;
    }
}
