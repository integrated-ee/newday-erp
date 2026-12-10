using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian pack's format check of party numbers (spec docs/specs/slice-4/parties.md decision 3), filling
/// <c>finance.party-numbers</c> for a company the Estonian pack was applied to: a party whose country is <c>EE</c> needs a
/// registry code of exactly 8 digits; any VAT number that starts with <c>EE</c> must be <c>EE</c> and exactly 9 digits.
/// Formats only, no check digits (open question 2). The core knows no country (design rule 8), so the rule lives here.
/// </summary>
public static class EstonianPartyNumbers
{
    /// <summary>Estonia's country code (ISO 3166-1 alpha-2), as a party's country names it.</summary>
    internal const string CountryCode = "EE";

    /// <summary>A party in Estonia whose registration number is not 8 digits.</summary>
    [Text("en", "An Estonian registry code has 8 digits.")]
    [Text("et", "Eesti registrikoodis on 8 numbrit.")]
    [NextStep("en", "Enter the 8-digit registry code from the business register, or the party's own country.")]
    [NextStep("et", "Sisesta äriregistri 8-kohaline registrikood või osapoole tegelik riik.")]
    public const string InvalidRegistrationNumber = "localization.ee.invalid-registration-number";

    /// <summary>The rule of <see cref="InvalidRegistrationNumber"/>.</summary>
    public const string RegistrationNumberRule = "ee-registry-code";

    /// <summary>A VAT number starting with <c>EE</c> that is not <c>EE</c> and 9 digits.</summary>
    [Text("en", "An Estonian VAT number is EE and 9 digits.")]
    [Text("et", "Eesti KMKR number on EE ja 9 numbrit.")]
    [NextStep("en", "Enter the VAT number as EE followed by 9 digits, like EE100000001.")]
    [NextStep("et", "Sisesta KMKR number kujul EE ja 9 numbrit, näiteks EE100000001.")]
    public const string InvalidVatNumber = "localization.ee.invalid-vat-number";

    /// <summary>The rule of <see cref="InvalidVatNumber"/>.</summary>
    public const string VatNumberRule = "ee-vat-number";

    /// <summary>True when <paramref name="registrationNumber"/> is an Estonian registry code: exactly 8 digits (surrounding spaces ignored).</summary>
    /// <param name="registrationNumber">The registration number, or null.</param>
    public static bool IsRegistryCode(string? registrationNumber) =>
        registrationNumber?.Trim() is { Length: 8 } code && code.All(char.IsAsciiDigit);

    /// <summary>
    /// True when <paramref name="vatNumber"/> is an Estonian VAT number: <c>EE</c> (any case) and exactly 9 digits, spaces
    /// anywhere ignored.
    /// </summary>
    /// <param name="vatNumber">The VAT number, or null.</param>
    public static bool IsVatNumber(string? vatNumber)
    {
        if (vatNumber is null)
        {
            return false;
        }

        var compact = new string(vatNumber.Where(ch => ch != ' ').ToArray());
        return compact.Length == 11 && compact.StartsWith("EE", StringComparison.OrdinalIgnoreCase) && compact[2..].All(char.IsAsciiDigit);
    }

    /// <summary>
    /// True when <paramref name="vatNumber"/> starts with <c>EE</c>, case and spaces ignored: a number the Estonian rule
    /// checks (open question 3: foreign numbers are left to their own localizations).
    /// </summary>
    /// <param name="vatNumber">The VAT number, or null.</param>
    public static bool StartsWithEe(string? vatNumber) =>
        vatNumber is not null && new string(vatNumber.Where(ch => ch != ' ').ToArray()).StartsWith("EE", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The problems of a party's numbers for a company the Estonian pack was applied to (the <c>finance.party-numbers</c>
    /// slot). A VAT number is checked as the duplicate comparison reads it, ignoring <c>. - /</c> as well as spaces, so
    /// <c>EE 100-000-001</c> is accepted like <c>EE100000001</c>; a party in EE without a registration number (a private
    /// person) is not refused.
    /// </summary>
    internal sealed class Provider : IChainedProvider<PartyNumbersRequest, IReadOnlyList<PartyNumberProblem>>
    {
        public IReadOnlyList<PartyNumberProblem> Provide(PartyNumbersRequest request, IReadOnlyList<PartyNumberProblem> previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            if (reads.Get<AppliedSetupPackState>(FinanceStreams.SetupPack(request.Company, EstonianLocalizationModule.PackCode)) is null)
            {
                return previous;
            }

            var problems = previous.ToList();
            if (request.CountryCode == CountryCode && request.RegistrationNumber is { } registration && !IsRegistryCode(registration))
            {
                problems.Add(new PartyNumberProblem(
                    PartyNumber.RegistrationNumber,
                    InvalidRegistrationNumber,
                    $"The {request.PartyKind} is in Estonia, but '{registration}' is not an 8-digit registry code.",
                    RegistrationNumberRule));
            }

            if (StartsWithEe(request.VatNumber) && !IsVatNumber(new string(request.VatNumber!.Where(ch => ch is not '.' and not '-' and not '/').ToArray())))
            {
                problems.Add(new PartyNumberProblem(
                    PartyNumber.VatNumber,
                    InvalidVatNumber,
                    $"'{request.VatNumber}' starts with EE, but an Estonian VAT number is EE and 9 digits.",
                    VatNumberRule));
            }

            return problems;
        }
    }

    /// <summary>
    /// The form a party's registration number is stored in for a company the Estonian pack was applied to (the
    /// <c>finance.party-registration-number</c> slot, spec docs/specs/registration-normalisation.md decision 4): the
    /// compact form (<see cref="RegistrationNumbers.Compact"/>) for a customer or vendor in EE or without a country; empty
    /// (none) when nothing is left. A foreign party's number and other companies pass through.
    /// </summary>
    internal sealed class FormProvider : IChainedProvider<PartyRegistrationNumberRequest, string>
    {
        public string Provide(PartyRegistrationNumberRequest request, string previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            if (reads.Get<AppliedSetupPackState>(FinanceStreams.SetupPack(request.Company, EstonianLocalizationModule.PackCode)) is null)
            {
                return previous;
            }

            // A foreign party's number keeps its own spacing (only trimmed by the core); the annexes read every snapshot compact.
            return request.CountryCode is null or CountryCode ? RegistrationNumbers.Compact(previous) ?? string.Empty : previous;
        }
    }
}
