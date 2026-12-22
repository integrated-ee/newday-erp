using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns;

/// <summary>One reconciliation rule with the sides computed from the period's tax lines (the ledger side is read later).</summary>
/// <param name="Rule">The rule.</param>
/// <param name="Declared">The sum of the boxes times their factors.</param>
/// <param name="Booked">The tax the period's tax lines booked on the rule's accounts, times the sign.</param>
/// <param name="Allowance">The rounding allowance between declared and booked.</param>
internal sealed record TaxReconciliationBase(TaxReconciliationRule Rule, decimal Declared, decimal Booked, decimal Allowance);

/// <summary>
/// The figures of one period, computed in a read context: what its page (spec vat-returns-web §2, §4) and the VAT
/// reconciliation over a range (docs/specs/standard-reports.md section 5) both show.
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="Definition">The definition.</param>
/// <param name="State">The period's state, or null when it has no filing.</param>
/// <param name="Return">The return as it would be filed now.</param>
/// <param name="Booked">The tax the period's tax lines booked.</param>
/// <param name="Next">What filing the period needs next.</param>
/// <param name="Difference">Against the counting filing, or null.</param>
/// <param name="Changed">The return as it would be filed now differs from the counting filing.</param>
/// <param name="Required">False for a period without nil returns that declares nothing and has no counting filing.</param>
/// <param name="Reconciliation">The reconciliation rules with their declared and booked sides.</param>
internal sealed record TaxPeriodFigures(
    CompanyState Company,
    TaxReturnDefinition Definition,
    TaxPeriodState? State,
    TaxReturn Return,
    IReadOnlyList<TaxBookedAmount> Booked,
    TaxReturnNextStep Next,
    TaxReturnDifference? Difference,
    bool Changed,
    bool Required,
    IReadOnlyList<TaxReconciliationBase> Reconciliation)
{
    /// <summary>The accounting currency's precision.</summary>
    public int Decimals => Company.BaseCurrencyDecimals;
}

/// <summary>What the preview of one period computed in a read context (spec vat-returns-web §2).</summary>
/// <param name="Figures">The period's figures.</param>
/// <param name="File">The file as it would be filed now, or null.</param>
/// <param name="Errors">What filing would be refused with that comes from the books.</param>
/// <param name="Channels">The channels that carry the definition's format, <c>manual</c> first.</param>
/// <param name="AnnexWarnings">
/// The parties the annexes leave out for want of an identifier (spec issued-numbers-and-annex-warnings IN30), then the
/// documents posted in the period but dated before the return's first period (<see cref="TaxReturnErrors.BeforeFirstPeriod"/>).
/// </param>
/// <param name="WarningParties">The party of each annex warning with its current name, in the warnings' order.</param>
internal sealed record TaxPeriodRead(
    TaxPeriodFigures Figures,
    TaxReturnFile? File,
    IReadOnlyList<TypedError> Errors,
    IReadOnlyList<TaxFilingChannelInfo> Channels,
    IReadOnlyList<TypedError> AnnexWarnings,
    IReadOnlyList<TaxWarningParty> WarningParties);

/// <summary>
/// The preview of a tax period (spec vat-returns-web §2), computed by the same code as <c>vat.file-return</c> and
/// <c>vat.amend-return</c> (<see cref="TaxReturnHandlers"/>): the return, the file, the format's and the settlement's
/// refusals in the order the handlers meet them, and what the period needs next. Pure: reads through the context only.
/// </summary>
internal static class TaxReturnPreviews
{
    /// <summary>
    /// The figures of <paramref name="returnCode"/>'s period from <paramref name="periodStart"/>: the return as it would be
    /// filed now, what the period needs next and the checks' declared and booked sides. Writes no file and asks for no
    /// warning, so a range of periods does not pay for them.
    /// </summary>
    /// <exception cref="TaxReturnReadException">No company, the return is not offered, or the date starts no period of it.</exception>
    public static TaxPeriodFigures Figures(string returnCode, DateOnly periodStart, IReadContext reads)
    {
        var (company, definition, problems) = TaxReturnHandlers.ResolveDefinition(returnCode, periodStart, reads);
        if (problems.Count > 0 || company is null || definition is null)
        {
            throw new TaxReturnReadException(problems.Count > 0 ? problems[0] : new TypedError(TaxReturnErrors.ReturnUnknown, "The return is not offered.", "returnCode", "return-offered"));
        }

        var state = reads.Get<TaxPeriodState>(TaxReturnStreams.Period(reads.Context.Company, definition.Code, periodStart));
        var counting = TaxReturnFolds.Counting(state);
        var (taxReturn, booked) = TaxReturnHandlers.Compute(company, definition, periodStart, reads);
        var difference = counting is null ? null : TaxReturnCalculator.Difference(counting.Return, taxReturn);
        var changed = difference is not null && TaxReturnCalculator.NeedsAmendment(difference);
        var pending = state?.Filings.Any(f => f.Status == TaxFilingStatus.Pending) == true;
        var required = definition.NilReturnRequired || counting is not null || TaxReturnCalculator.Declares(taxReturn);
        var next = pending ? TaxReturnNextStep.None
            : counting is null ? (required ? TaxReturnNextStep.File : TaxReturnNextStep.None)
            : changed || state!.LateDocuments.Count > 0 ? TaxReturnNextStep.Amend
            : TaxReturnNextStep.None;

        var settlement = reads.Provide(TaxReturnSlots.Settlement, new TaxSettlementRequest(reads.Context.Company, company.Country, definition.Code));
        var reconciliation = Reconcile(settlement?.Reconciliation ?? [], taxReturn, booked, company.BaseCurrencyDecimals);
        return new TaxPeriodFigures(company, definition, state, taxReturn, booked, next, difference, changed, required, reconciliation);
    }

    /// <summary>The preview of <paramref name="returnCode"/>'s period from <paramref name="periodStart"/>.</summary>
    /// <exception cref="TaxReturnReadException">No company, the return is not offered, or the date starts no period of it.</exception>
    public static TaxPeriodRead Read(string returnCode, DateOnly periodStart, IReadContext reads)
    {
        var figures = Figures(returnCode, periodStart, reads);
        var (company, definition, state, taxReturn, next) = (figures.Company, figures.Definition, figures.State, figures.Return, figures.Next);
        var channels = TaxReturnHandlers.Channels(company, definition, reads);
        IReadOnlyList<TaxFilingChannelInfo> ordered = [.. channels.Where(c => c.Code == TaxFilingChannels.Manual), .. channels.Where(c => c.Code != TaxFilingChannels.Manual)];
        var manual = ordered.FirstOrDefault(c => c.Code == TaxFilingChannels.Manual) ?? new TaxFilingChannelInfo(TaxFilingChannels.Manual, false, null);
        var setup = new TaxReturnHandlers.Setup(company, definition, manual, TaxReturnHandlers.Filer(company, reads));
        var (file, formatErrors) = TaxReturnHandlers.Write(setup, taxReturn, reads);
        var annexWarnings = TaxReturnHandlers.AnnexWarnings(company, definition, periodStart, reads);

        // The refusals the next command meets from the books, in the handlers' order: the format, then the settlement.
        // An amendment without a difference files nothing, so it meets neither.
        IReadOnlyList<TypedError> errors;
        if (next == TaxReturnNextStep.File || (next == TaxReturnNextStep.Amend && figures.Changed))
        {
            if (formatErrors.Count > 0)
            {
                errors = formatErrors;
            }
            else
            {
                var command = next == TaxReturnNextStep.File ? TaxReturnHandlers.Name<FileTaxReturn>() : TaxReturnHandlers.Name<AmendTaxReturn>();
                var stream = TaxReturnStreams.Period(reads.Context.Company, definition.Code, periodStart);
                var settled = TaxReturnHandlers.SettleFiling(Decision.None, stream, setup, taxReturn, figures.Booked, state, (state?.Filings.Count ?? 0) + 1, command, reads);
                errors = settled.IsRefused ? settled.Errors : [];
            }
        }
        else
        {
            errors = next == TaxReturnNextStep.None ? formatErrors : [];
        }

        // Documents posted in the period but dated before the company's first period of the return (spec
        // vat-returns-history decision 16): read from the period's posting months of the late-lines index only.
        var beforeFirst = TaxLateLines.ForPeriod(company, definition, periodStart, reads);
        IReadOnlyList<TypedError> warnings = beforeFirst.Count == 0 ? annexWarnings : [.. annexWarnings, .. beforeFirst];

        // The name of each annex warning's party as it is now: the warning names it by kind and id only (spec
        // command-warnings section 7); the reader may read the name, and nothing stores it.
        IReadOnlyList<TaxWarningParty> parties =
        [
            .. annexWarnings
                .Where(w => w.Code == TaxReturnErrors.AnnexIdentifierMissing && w.Args?.ContainsKey("confirmKey") == true)
                .Select(w => new TaxWarningParty(
                    w.Args!["confirmKey"],
                    w.Args.GetValueOrDefault("partyKind") ?? string.Empty,
                    w.Args.GetValueOrDefault("partyId") ?? string.Empty,
                    TaxReturnHandlers.PartyRecord(w.Args.GetValueOrDefault("partyKind") ?? string.Empty, w.Args.GetValueOrDefault("partyId") ?? string.Empty, reads)?.Name)),
        ];
        return new TaxPeriodRead(figures, file, errors, ordered, warnings, parties);
    }

    /// <summary>
    /// The warnings of the checks that do not reconcile (spec §4): <see cref="TaxReturnErrors.ReconciliationBoxDiffers"/>
    /// when declared and booked differ beyond the allowance, <see cref="TaxReturnErrors.ReconciliationLedgerDiffers"/>
    /// when the ledger differs from booked, and first <see cref="TaxReturnErrors.ReconciliationUnavailable"/> when the
    /// ledger side was not read (<paramref name="ledgerUnread"/>).
    /// </summary>
    public static IReadOnlyList<TypedError> Warnings(IReadOnlyList<TaxReconciliationCheck> checks, int decimals, bool ledgerUnread = false)
    {
        string Text(decimal amount) => amount.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        var warnings = new List<TypedError>();
        if (ledgerUnread)
        {
            warnings.Add(new TypedError(
                TaxReturnErrors.ReconciliationUnavailable,
                "The ledger was not compared with the return: the tax accounts have too many journal lines to read here.",
                "reconciliation",
                "ledger-readable"));
        }

        for (var i = 0; i < checks.Count; i++)
        {
            var check = checks[i];
            var field = string.Create(CultureInfo.InvariantCulture, $"reconciliation[{i}]");
            if (Math.Abs(check.Declared - check.Booked) > check.Allowance)
            {
                var difference = check.Declared - check.Booked;
                warnings.Add(new TypedError(
                    TaxReturnErrors.ReconciliationBoxDiffers,
                    $"The {check.Code} boxes declare {Text(check.Declared)}, but the documents booked {Text(check.Booked)} on the accounts (difference {Text(difference)}).",
                    field,
                    "declared-equals-booked",
                    args: ErrorArgs.Of(("check", check.Code), ("declared", Text(check.Declared)), ("booked", Text(check.Booked)), ("difference", Text(difference)))));
            }

            if (check.LedgerKnown && check.Ledger != check.Booked)
            {
                var difference = check.Ledger - check.Booked;
                warnings.Add(new TypedError(
                    TaxReturnErrors.ReconciliationLedgerDiffers,
                    $"The ledger has {Text(check.Ledger)} on the {check.Code} accounts for this period, but the documents booked {Text(check.Booked)} (difference {Text(difference)}).",
                    field,
                    "booked-equals-ledger",
                    args: ErrorArgs.Of(("check", check.Code), ("booked", Text(check.Booked)), ("ledger", Text(check.Ledger)), ("difference", Text(difference)))));
            }
        }

        return warnings;
    }

    /// <summary>What <paramref name="taxReturn"/> declares for <paramref name="rule"/>: its boxes times their factors, at the currency's precision.</summary>
    public static decimal Declared(TaxReconciliationRule rule, TaxReturn taxReturn, int decimals) => decimal.Round(
        rule.Boxes.Sum(t => t.Factor * (taxReturn.Boxes.FirstOrDefault(b => string.Equals(b.Code, t.Box, StringComparison.Ordinal))?.Amount ?? 0m)),
        decimals,
        MidpointRounding.AwayFromZero);

    /// <summary>
    /// The declared and booked sides of each rule: the boxes times their factors; the tax the period's lines booked on the
    /// rule's accounts times its sign; the allowance as the settlement guard's (one unit per taxed document line behind
    /// the booked amounts, two for a line of a document in another currency).
    /// </summary>
    private static TaxReconciliationBase[] Reconcile(IReadOnlyList<TaxReconciliationRule> rules, TaxReturn taxReturn, IReadOnlyList<TaxBookedAmount> booked, int decimals)
    {
        var unit = TaxSettlements.Unit(decimals);
        return
        [
            .. rules.Select(rule =>
            {
                var declared = Declared(rule, taxReturn, decimals);
                var mine = booked.Where(b => rule.Accounts.Contains(b.Account, StringComparer.Ordinal)).ToArray();
                var allowance = unit * mine.DistinctBy(b => (b.DocumentKind, b.DocumentNo, b.Line)).Sum(b => b.DocumentLines * (b.ForeignCurrency ? 2 : 1));
                return new TaxReconciliationBase(rule, declared, rule.AccountSign * mine.Sum(b => b.Amount), allowance);
            }),
        ];
    }
}
