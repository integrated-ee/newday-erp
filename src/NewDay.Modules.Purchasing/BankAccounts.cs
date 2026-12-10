using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// Checks and normalizes vendor bank accounts by the international standards only, so the core knows no
/// country: an IBAN (ISO 13616) is two letters, two check digits and 11 to 30 letters or digits, and its
/// mod-97 check (ISO 7064) gives 1; a BIC (ISO 9362) is 4 letters (bank), 2 letters (country), 2 letters or
/// digits (location) and optionally 3 more (branch). Both are stored without spaces in upper case.
/// </summary>
internal static class BankAccounts
{
    /// <summary>
    /// The accounts as stored (no spaces, upper case, a blank BIC as null), or the errors on their fields
    /// (<c>bankAccounts[i].iban</c>, <c>bankAccounts[i].bic</c>). Null or empty gives an empty list.
    /// </summary>
    public static (IReadOnlyList<VendorBankAccount> Accounts, IReadOnlyList<TypedError> Errors) Normalize(IReadOnlyList<VendorBankAccount>? accounts)
    {
        var result = new List<VendorBankAccount>();
        var errors = new List<TypedError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < (accounts?.Count ?? 0); i++)
        {
            var at = string.Create(CultureInfo.InvariantCulture, $"bankAccounts[{i}]");
            var account = accounts![i];
            if (account is null)
            {
                errors.Add(new TypedError(PurchaseErrors.VendorIbanInvalid, "A bank account is missing.", at + ".iban", "iban-valid"));
                continue;
            }

            var iban = Compact(account.Iban);
            var bic = string.IsNullOrWhiteSpace(account.Bic) ? null : Compact(account.Bic);
            if (!IsIban(iban))
            {
                errors.Add(new TypedError(
                    PurchaseErrors.VendorIbanInvalid,
                    $"'{account.Iban}' is not a valid IBAN: two letters, two check digits and up to 30 letters or digits whose ISO 13616 check gives 1.",
                    at + ".iban",
                    "iban-valid"));
            }
            else if (!seen.Add(iban))
            {
                errors.Add(new TypedError(PurchaseErrors.VendorBankAccountDuplicate, $"IBAN {iban} is listed twice.", at + ".iban", "iban-unique"));
            }

            if (bic is not null && !IsBic(bic))
            {
                errors.Add(new TypedError(
                    PurchaseErrors.VendorBicInvalid,
                    $"'{account.Bic}' is not a valid BIC: 8 or 11 characters, 4 letters for the bank, 2 for the country, then letters or digits.",
                    at + ".bic",
                    "bic-valid"));
            }

            result.Add(new VendorBankAccount(iban, bic));
        }

        return (result, errors);
    }

    /// <summary>True when both lists name the same accounts in the same order.</summary>
    public static bool Same(IReadOnlyList<VendorBankAccount>? a, IReadOnlyList<VendorBankAccount>? b) =>
        a is null ? b is null : b is not null && a.SequenceEqual(b);

    private static string Compact(string? value) => BankIdentifiers.Compact(value);

    private static bool IsIban(string iban) => BankIdentifiers.IsIban(iban);

    private static bool IsBic(string bic) => BankIdentifiers.IsBic(bic);
}
