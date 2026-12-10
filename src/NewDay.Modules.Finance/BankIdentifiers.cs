namespace NewDay.Modules.Finance;

/// <summary>
/// Bank account identifiers by the international standards only, so the core knows no country: an IBAN (ISO 13616) is
/// two letters, two check digits and 11 to 30 letters or digits whose mod-97 check (ISO 7064) gives 1; a BIC (ISO 9362)
/// is 4 letters (bank), 2 letters (country), 2 letters or digits (location) and optionally 3 more (branch). Both are
/// stored without spaces in upper case. Shared by vendor bank accounts and company bank accounts.
/// </summary>
public static class BankIdentifiers
{
    private const int MinIbanLength = 15;

    private const int MaxIbanLength = 34;

    /// <summary>The value as stored: every white-space character removed, letters in upper case (invariant); null gives "".</summary>
    /// <param name="value">An IBAN or BIC as typed, e.g. <c>ee38 2200 2210 2014 5685</c>.</param>
    public static string Compact(string? value) =>
        string.Concat((value ?? "").Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    /// <summary>True when <paramref name="iban"/> (compacted) is an IBAN with correct check digits.</summary>
    /// <param name="iban">The IBAN, without spaces, upper case.</param>
    public static bool IsIban(string? iban)
    {
        if (iban is null
            || iban.Length is < MinIbanLength or > MaxIbanLength
            || !char.IsAsciiLetterUpper(iban[0]) || !char.IsAsciiLetterUpper(iban[1])
            || !char.IsAsciiDigit(iban[2]) || !char.IsAsciiDigit(iban[3])
            || !iban.All(char.IsAsciiLetterOrDigit))
        {
            return false;
        }

        // ISO 7064 MOD 97-10: move the first four characters to the end, letters become 10..35, the number mod 97 is 1.
        var remainder = 0;
        foreach (var c in iban[4..] + iban[..4])
        {
            var value = char.IsAsciiDigit(c) ? c - '0' : c - 'A' + 10;
            remainder = value < 10 ? ((remainder * 10) + value) % 97 : ((remainder * 100) + value) % 97;
        }

        return remainder == 1;
    }

    /// <summary>True when <paramref name="bic"/> (compacted) is a BIC of 8 or 11 characters.</summary>
    /// <param name="bic">The BIC, without spaces, upper case.</param>
    public static bool IsBic(string? bic) =>
        bic is { Length: 8 or 11 }
        && bic[..6].All(char.IsAsciiLetterUpper)
        && bic[6..].All(char.IsAsciiLetterOrDigit);
}
