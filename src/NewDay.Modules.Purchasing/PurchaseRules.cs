using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>Checks and errors shared by the purchasing handlers.</summary>
internal static class PurchaseRules
{
    /// <summary>The contract name of a command type, for suggestions.</summary>
    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    /// <summary>True when the context's company has been created (a value read: only its existence matters).</summary>
    public static bool CompanyExists(IReadContext reads) =>
        reads.Use<CompanyState, bool>(FinanceStreams.Company(reads.Context.Company), s => s is not null);

    /// <summary>The refusal for a command whose company does not exist (finance's code).</summary>
    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(Name<CreateCompany>(), "Create the company first."));

    /// <summary>The refusal for a reference to a vendor that does not exist.</summary>
    public static TypedError VendorNotFound(Guid vendorId, string field) => new(
        PurchaseErrors.VendorNotFound,
        $"Vendor {vendorId:D} does not exist.",
        field,
        "vendor-exists",
        new SuggestedCommand(Name<CreateVendor>(), "Create the vendor first."));

    /// <summary>The longest vendor invoice or credit memo number accepted, in characters after trimming.</summary>
    public const int MaxVendorNumberLength = 50;

    /// <summary>
    /// A vendor's own document number as compared for duplicates: trimmed and in upper case (invariant), so
    /// " a-1001 " and "A-1001" are the same invoice (spec purchases open question 5).
    /// </summary>
    public static string VendorNumberKey(string number) => number.Trim().ToUpperInvariant();
}
