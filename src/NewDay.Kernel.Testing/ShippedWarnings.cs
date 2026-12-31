using System.Globalization;

namespace NewDay.Kernel.Testing;

/// <summary>The kind of a warning arg's value (spec <c>docs/specs/command-warnings.md</c> section 8): no kind fits a name.</summary>
public enum WarningArgKind
{
    /// <summary>A GUID.</summary>
    Id,

    /// <summary>A document, party or series number: no white space.</summary>
    Number,

    /// <summary>Numbers joined by <c>", "</c>.</summary>
    Numbers,

    /// <summary>A code: no white space.</summary>
    Code,

    /// <summary>An invariant decimal.</summary>
    Amount,

    /// <summary>A date <c>yyyy-MM-dd</c>.</summary>
    Date,

    /// <summary>Dates joined by <c>", "</c>.</summary>
    Dates,

    /// <summary>One of the listed values.</summary>
    Enum,

    /// <summary>A principal id: no white space.</summary>
    Principal,
}

/// <summary>One arg of a warning code, with its kind.</summary>
/// <param name="Name">The arg's name.</param>
/// <param name="Kind">The kind its value must have.</param>
/// <param name="Values">For <see cref="WarningArgKind.Enum"/> the values allowed; null otherwise.</param>
public sealed record WarningArg(string Name, WarningArgKind Kind, IReadOnlyList<string>? Values = null);

/// <summary>A warning code and the args it may carry (any may be left out).</summary>
/// <param name="Code">The warning code.</param>
/// <param name="Args">The args, each with its kind.</param>
public sealed record WarningRule(string Code, IReadOnlyList<WarningArg> Args);

/// <summary>
/// Every warning code the shipped modules emit, with each arg's kind (spec <c>docs/specs/command-warnings.md</c> section 8,
/// orchestrator decision 1): a warning names parties and people by kind, id and number only, never by a name or other
/// free text, because stored warnings outlive an erasure. <see cref="KernelProperties.Check"/> fails on a warning that
/// does not keep its row; a new warning needs a row here.
/// </summary>
public static class ShippedWarnings
{
    private static WarningArg A(string name, WarningArgKind kind, params string[] values) => new(name, kind, values.Length == 0 ? null : values);

    /// <summary>The table.</summary>
    public static IReadOnlyList<WarningRule> All { get; } =
    [
        new("customer.duplicate-registration-number", [A("number", WarningArgKind.Number), A("customerId", WarningArgKind.Id)]),
        new("customer.duplicate-vat-number", [A("number", WarningArgKind.Number), A("customerId", WarningArgKind.Id)]),
        new("vendor.duplicate-registration-number", [A("number", WarningArgKind.Number), A("vendorId", WarningArgKind.Id)]),
        new("vendor.duplicate-vat-number", [A("number", WarningArgKind.Number), A("vendorId", WarningArgKind.Id)]),
        // company-archive erratum #994: the policy limits who can unarchive the company.
        new("company.unarchive-depends-on-policy", [A("policyRule", WarningArgKind.Code)]),
        // second-person-setting decisions 8 and 10 (#1107): one person can finish alone, and where the callback phone comes from.
        new("policy.second-person-off", []),
        new("vendor.callback-phone-same-person", []),
        new("payment.bank-rate-deviates", [A("rate", WarningArgKind.Amount), A("tableRate", WarningArgKind.Amount)]),
        new("count.approver-is-counter", [A("person", WarningArgKind.Principal)]),
        new("vat.annex-identifier-missing",
        [
            A("annex", WarningArgKind.Code),
            A("partyKind", WarningArgKind.Enum, "customer", "vendor"),
            A("partyId", WarningArgKind.Id),
            A("partyNumber", WarningArgKind.Number),
            A("amount", WarningArgKind.Amount),
            A("threshold", WarningArgKind.Amount),
            A("documents", WarningArgKind.Numbers),
            A("confirmKey", WarningArgKind.Code),
        ]),
        new("vat.bank-posting-without-vendor-document", [A("annex", WarningArgKind.Code), A("documentNo", WarningArgKind.Number)]),
        new("vat.first-period-hides-periods", [A("returnCode", WarningArgKind.Code), A("periods", WarningArgKind.Dates)]),
        new("vat.before-first-period",
        [
            A("returnCode", WarningArgKind.Code),
            A("documentNo", WarningArgKind.Number),
            A("taxDate", WarningArgKind.Date),
            A("firstPeriod", WarningArgKind.Date),
            A("reverses", WarningArgKind.Number),
        ]),

        // Planning P3 (spec planning "Proposal sets and acceptance"): a vendorless proposal, or one drawing only on one, is not saved.
        new("planning.proposal-skipped", [A("id", WarningArgKind.Code), A("reason", WarningArgKind.Enum, "no-vendor", "depends-on-skipped")]),

        // Sales assistant (spec sales-assistant SA50): signals people's feedback mutes are ignored, counted, never named.
        new("follow-up.muted-ignored", [A("count", WarningArgKind.Amount)]),
        // Contracts §9 (#304): a scheduled billing run left a refused contract out.
        new("contract.period-not-billed", [A("contract", WarningArgKind.Code), A("periodStart", WarningArgKind.Date), A("error", WarningArgKind.Code)]),

        // Costing (spec manufacturing.md, "Forwarding is paged", #943): movements given by hand while a late cost is still shared out.
        new("cost.late-cost-first", [A("item", WarningArgKind.Code), A("location", WarningArgKind.Code), A("version", WarningArgKind.Number)]),

        // E-invoice channels (spec e-invoice-channel-seams decision 9a, #84): a person sends to a customer whose country nobody
        // knows. The warning names nobody: the document says who the customer is.
        new("e-invoice.buyer-country-missing", []),

        // Correcting a company's country (spec parties section 9, #1017): e-invoices already sent keep the old one.
        new("company.sent-e-invoices-keep-country", [A("previousCountry", WarningArgKind.Code)]),

        // A simulation's warning only (an execution refuses); its args are the refusal's: none.
        new(KernelErrorCodes.ReasonRequired, []),
    ];

    /// <summary>
    /// Null when <paramref name="warning"/>'s code is listed in <paramref name="rules"/> and each of its args is listed with a
    /// value of its kind; else the problem, naming the code and the arg.
    /// </summary>
    /// <param name="warning">The warning.</param>
    /// <param name="rules">The table.</param>
    public static string? Violation(TypedError warning, IReadOnlyList<WarningRule> rules)
    {
        ArgumentNullException.ThrowIfNull(warning);
        ArgumentNullException.ThrowIfNull(rules);
        var rule = rules.LastOrDefault(r => string.Equals(r.Code, warning.Code, StringComparison.Ordinal));
        if (rule is null)
        {
            return $"Warning {warning.Code} is not listed in ShippedWarnings: add its row (code and args by kind).";
        }

        foreach (var (name, value) in warning.Args ?? new Dictionary<string, string>())
        {
            var arg = rule.Args.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal));
            if (arg is null)
            {
                return $"Warning {warning.Code} carries arg '{name}', which its row does not list.";
            }

            if (!Fits(arg, value))
            {
                return $"Warning {warning.Code}: arg '{name}' = '{value}' does not have the form of a {arg.Kind}.";
            }
        }

        return null;
    }

    private static bool Fits(WarningArg arg, string value) => arg.Kind switch
    {
        WarningArgKind.Id => Guid.TryParse(value, out _),
        WarningArgKind.Number or WarningArgKind.Code or WarningArgKind.Principal => Word(value),
        WarningArgKind.Numbers => value.Split(", ").All(Word),
        WarningArgKind.Amount => decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _),
        WarningArgKind.Date => IsDate(value),
        WarningArgKind.Dates => value.Split(", ").All(IsDate),
        WarningArgKind.Enum => arg.Values?.Contains(value, StringComparer.Ordinal) == true,
        _ => false,
    };

    private static bool Word(string value) => value.Length > 0 && !value.Any(char.IsWhiteSpace);

    private static bool IsDate(string value) => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
