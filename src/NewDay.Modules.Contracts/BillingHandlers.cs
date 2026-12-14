using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Contracts;

/// <summary>
/// Contract billing (spec contracts C6–C27, open question 2), the same way projects bill (#291): a billing command
/// decides which periods to invoice and records each as <see cref="ContractBillingRequested"/>; <see cref="Reactor"/>
/// runs <c>sales.post-invoice</c> for each as the next steps of the same plan (numbered, taxed and posted by the sales
/// engine); <see cref="InvoiceContributor"/> records <see cref="ContractPeriodInvoiced"/> in that step with the drawn
/// number. <see cref="CreditContributor"/> records <see cref="ContractPeriodCredited"/> when <c>sales.post-credit-memo</c>
/// credits a contract invoice. If any step is refused, nothing of the plan is kept.
/// </summary>
internal static class BillingHandlers
{
    /// <summary>The kind of the derived id of a billing run's <c>sales.post-invoice</c> step.</summary>
    private const string RunStepKind = "contract-run-invoice";

    /// <summary>The kind of the derived id of a <c>contract.bill-period</c>'s <c>sales.post-invoice</c> step.</summary>
    private const string PeriodStepKind = "contract-period-invoice";

    /// <summary>The en dash between the period's dates in an invoice line's text (spec model).</summary>
    private const string Dash = " – ";

    /// <summary>The most entries of <see cref="RunContractBilling.Refused"/>: the input's walk stops at 50 refusals (spec §9 decision 1.5).</summary>
    internal const int MaxRefused = 50;

    /// <summary>The command whose period rules a run's billing date must meet: the invoices it posts.</summary>
    private static readonly string PostInvoice = ContractNameAttribute.Of(typeof(PostSalesInvoice))!;

    /// <summary>A contract with due periods never invoiced, oldest first.</summary>
    private sealed record DueContract(ContractState Contract, List<(ContractPeriod Period, DateOnly Due)> Periods);

    /// <summary>The walk order of spec §9 decision 1.2: the due date of the contract's oldest due period, then contract code.</summary>
    private sealed class WalkOrder : IComparer<DueContract>
    {
        public static readonly WalkOrder Instance = new();

        public int Compare(DueContract? x, DueContract? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            var byDue = x.Periods[0].Due.CompareTo(y.Periods[0].Due);
            return byDue != 0 ? byDue : string.CompareOrdinal(x.Contract.Code, y.Contract.Code);
        }
    }

    public static Decision RunBilling(RunContractBilling c, IReadContext reads)
    {
        var listed = c.Refused is { Count: > 0 } refused ? refused : null;
        if (listed is not null && RefusedListError(c, listed) is { } invalid)
        {
            return Decision.Refuse(invalid);
        }

        var company = reads.Context.Company;
        IReadOnlyList<string> codes;
        if (c.ContractCode is { } only)
        {
            if (ContractRules.Contract(only, reads) is null)
            {
                return Decision.Refuse(ContractRules.NotFound(only, "contractCode"));
            }

            codes = [only];
        }
        else
        {
            codes = reads.Get<ContractDirectoryState>(ContractStreamsInternal.Directory(company))?.Codes ?? [];
        }

        var due = new List<DueContract>();
        foreach (var code in codes.Distinct(StringComparer.Ordinal))
        {
            if (ContractRules.Contract(code, reads) is not { } contract)
            {
                continue;
            }

            var periods = ContractRules.DuePeriods(contract, ContractRules.Billing(code, reads), c.BillingDate);
            if (periods.Count > 0)
            {
                due.Add(new DueContract(contract, periods));
            }
        }

        if (due.Count == 0)
        {
            return Decision.None;
        }

        // The billing date's period is checked once, by the run, before anything else (spec §9 decision 6): no contract is
        // recorded as refused when the date cannot be posted on.
        var verdict = reads.Use<PeriodCalendar, PeriodVerdict>(Periods.Calendar(company), calendar => PeriodCalendar.Check(calendar, c.BillingDate, PostInvoice));
        if (!verdict.Allowed)
        {
            return Decision.Refuse(OnBillingDate(PeriodRefusals.Of(c.BillingDate, verdict, reads.PeriodOpenerCommand)));
        }

        var listedCodes = new HashSet<string>(listed?.Select(r => r.Code) ?? [], StringComparer.Ordinal);
        var refusedDue = due.Where(d => listedCodes.Contains(d.Contract.Code)).OrderBy(d => d, WalkOrder.Instance).ToArray();
        var candidates = due.Where(d => !listedCodes.Contains(d.Contract.Code)).ToArray();

        // With 50 entries the input's walk stopped at its 50th refusal, before it reached every contract: only contracts
        // before the last listed one in the walk order passed its simulation (spec §9 decision 2).
        var eligible = candidates;
        if (listed is { Count: MaxRefused })
        {
            eligible = refusedDue.Length == 0
                ? []
                : [.. candidates.Where(d => WalkOrder.Instance.Compare(d, refusedDue[^1]) < 0)];
        }

        var billed = Select(eligible);
        var decision = Decision.None;
        foreach (var (contract, period, _) in billed)
        {
            var salesCommandId = DerivedIds.For(
                reads.Context.Tenant, RunStepKind, company.Value.ToString("D"), c.CommandId.ToString("D"), contract.Code, ContractRules.Day(period.Start));
            decision = decision.AndEmit(ContractStreamsInternal.Request(company, salesCommandId), Request(contract, period, salesCommandId, c.BillingDate, reads));
        }

        // Each listed contract with a due period is recorded as refused for its oldest one, with a warning (decision 3).
        foreach (var refusedContract in refusedDue)
        {
            var code = refusedContract.Contract.Code;
            var period = refusedContract.Periods[0].Period;
            var errors = listed!.First(r => r.Code == code).Errors;
            decision = decision
                .AndEmit(ContractStreams.Billing(company, code), new ContractBillingRefused(code, period.Start, period.End, c.BillingDate, [.. errors]))
                .AndWarn(new TypedError(
                    ContractErrors.PeriodNotBilled,
                    $"Contract {code} was not billed for the period from {ContractRules.Day(period.Start)}: {errors[0].Code}.",
                    args: ErrorArgs.Of(("contract", code), ("periodStart", ContractRules.Day(period.Start)), ("error", errors[0].Code))));
        }

        if (billed.Length == 0 && refusedDue.Length == 0)
        {
            return Decision.None;
        }

        return decision.AndEmit(
            ContractStreams.Run(company, c.BillingDate),
            new ContractBillingRunCompleted(
                c.BillingDate,
                c.ContractCode,
                billed.Length,
                candidates.Sum(d => d.Periods.Count) - billed.Length,
                refusedDue.Length == 0 ? null : refusedDue.Length));
    }

    /// <summary>
    /// The periods a run bills (spec §9 decision 5): round by round, every contract's oldest due period, then every
    /// contract's second oldest, and so on, each round by due date, then contract code, until 50; billed in today's order
    /// (due date, contract code, period start).
    /// </summary>
    private static (ContractState Contract, ContractPeriod Period, DateOnly Due)[] Select(IReadOnlyList<DueContract> contracts)
    {
        var selected = new List<(ContractState Contract, ContractPeriod Period, DateOnly Due)>();
        for (var round = 0; selected.Count < ContractsModule.MaxPeriodsPerRun; round++)
        {
            var inRound = contracts
                .Where(d => d.Periods.Count > round)
                .Select(d => (d.Contract, d.Periods[round].Period, d.Periods[round].Due))
                .OrderBy(p => p.Due)
                .ThenBy(p => p.Contract.Code, StringComparer.Ordinal)
                .ToArray();
            if (inRound.Length == 0)
            {
                break;
            }

            selected.AddRange(inRound.Take(ContractsModule.MaxPeriodsPerRun - selected.Count));
        }

        return [.. selected.OrderBy(p => p.Due).ThenBy(p => p.Contract.Code, StringComparer.Ordinal).ThenBy(p => p.Period.Start)];
    }

    /// <summary>
    /// Why a <c>refused</c> list is not accepted (spec §9 decision 4), or null: only a kernel-derived command id (the
    /// scheduler's step ids) without a contract code may carry one, with at most 50 entries, one per code, each with errors.
    /// </summary>
    private static TypedError? RefusedListError(RunContractBilling c, IReadOnlyList<ContractRefusal> listed)
    {
        if (!DerivedIds.IsReserved(c.CommandId) || c.ContractCode is not null)
        {
            return new TypedError(
                ContractErrors.RefusedListSchedulerOnly,
                c.ContractCode is null
                    ? "Only the scheduler can list contracts to leave out of a billing run."
                    : "A billing run for one contract cannot list contracts to leave out.",
                "refused",
                "refused-list-from-scheduler");
        }

        var valid = listed.Count <= MaxRefused
            && listed.All(r => r is not null && ContractRules.IsCode(r.Code) && r.Errors is { Count: > 0 } && r.Errors.All(e => e is not null && !string.IsNullOrWhiteSpace(e.Code)))
            && listed.Select(r => r.Code).Distinct(StringComparer.Ordinal).Count() == listed.Count;
        return valid
            ? null
            : new TypedError(
                ContractErrors.RefusedListSchedulerOnly,
                FormattableString.Invariant($"The list of refused contracts must have at most {MaxRefused} entries, one per contract, each with its errors."),
                "refused",
                "refused-list-invalid");
    }

    /// <summary>The period refusal of the run's own check, on <c>billingDate</c> instead of <c>postingDate</c>.</summary>
    private static TypedError OnBillingDate(TypedError error) =>
        new(error.Code, error.Message, "billingDate", error.Rule, error.Suggestion, error.Args);

    public static Decision BillPeriod(BillContractPeriod c, IReadContext reads)
    {
        if (ContractRules.Contract(c.Code, reads) is not { } contract)
        {
            return Decision.Refuse(ContractRules.NotFound(c.Code, "code"));
        }

        if (ContractPeriods.StartingOn(contract.StartDate, contract.Interval, contract.EndDate, c.PeriodStart) is not { } period)
        {
            return Decision.Refuse(new TypedError(
                ContractErrors.PeriodNotFound,
                $"Contract {contract.Code} has no billing period starting on {ContractRules.Day(c.PeriodStart)}.",
                "periodStart",
                "period-of-contract"));
        }

        if (period.Start < ContractRules.FirstBilled(contract))
        {
            return Decision.Refuse(new TypedError(
                ContractErrors.PeriodBeforeBillFrom,
                $"The period {ContractRules.Day(period.Start)} – {ContractRules.Day(period.End)} is before contract {contract.Code}'s first period to bill, {ContractRules.Day(ContractRules.FirstBilled(contract))}.",
                "periodStart",
                "period-from-bill-from"));
        }

        var open = (ContractRules.Billing(contract.Code, reads)?.Periods ?? []).FirstOrDefault(p => p.PeriodStart == period.Start && p.CreditMemoNo is null);
        if (open is not null)
        {
            return Decision.Refuse(AlreadyInvoiced(contract.Code, period, open.InvoiceNo));
        }

        var company = reads.Context.Company;
        var salesCommandId = DerivedIds.For(reads.Context.Tenant, PeriodStepKind, company.Value.ToString("D"), c.CommandId.ToString("D"));
        return Decision.Emit(ContractStreamsInternal.Request(company, salesCommandId), Request(contract, period, salesCommandId, c.BillingDate, reads));
    }

    /// <summary>The billing run fold.</summary>
    public static ContractBillingRunsState? ApplyRuns(ContractBillingRunsState? state, Event e) => e switch
    {
        ContractBillingRunCompleted run => new ContractBillingRunsState([.. state?.Runs ?? [], run]),
        _ => state,
    };

    /// <summary>The billing request fold.</summary>
    public static ContractBillingRequestState? ApplyRequest(ContractBillingRequestState? state, Event e) => e switch
    {
        ContractBillingRequested request => new ContractBillingRequestState(request),
        _ => state,
    };

    /// <summary>
    /// The billing ledger fold. An open refusal (spec §9 decision 7) opens with <see cref="ContractBillingRefused"/>; a later
    /// refusal of the same period keeps it open with the earliest and the largest billing date and the latest errors; the
    /// period's invoice or <see cref="ContractBillingRefusalCleared"/> closes it.
    /// </summary>
    public static ContractBillingState? ApplyBilling(ContractBillingState? state, Event e) => e switch
    {
        ContractPeriodInvoiced invoiced => new ContractBillingState(
            invoiced.Code,
            [.. state?.Periods ?? [], new ContractBilledPeriod(invoiced.PeriodStart, invoiced.PeriodEnd, invoiced.InvoiceNo, invoiced.Net)],
            state?.Refusal is { } open && open.PeriodStart == invoiced.PeriodStart ? null : state?.Refusal),
        ContractPeriodCredited credited when state is not null => state with
        {
            Periods = [.. state.Periods.Select(p => p.InvoiceNo == credited.InvoiceNo ? p with { CreditMemoNo = credited.CreditMemoNo } : p)],
        },
        ContractBillingRefused refused => (state ?? new ContractBillingState(refused.Code, [])) with
        {
            Refusal = state?.Refusal is { } open && open.PeriodStart == refused.PeriodStart
                ? open with
                {
                    FirstBillingDate = refused.BillingDate < open.FirstBillingDate ? refused.BillingDate : open.FirstBillingDate,
                    LatestBillingDate = refused.BillingDate > open.LatestBillingDate ? refused.BillingDate : open.LatestBillingDate,
                    Errors = refused.Errors,
                }
                : new ContractOpenRefusal(refused.PeriodStart, refused.PeriodEnd, refused.BillingDate, refused.BillingDate, refused.Errors),
        },
        ContractBillingRefusalCleared cleared when state?.Refusal is { } open && open.PeriodStart == cleared.PeriodStart => state with { Refusal = null },
        _ => state,
    };

    /// <summary>The invoice link fold.</summary>
    public static ContractInvoiceLink? ApplyInvoiceLink(ContractInvoiceLink? state, ContractPeriodInvoiced e) =>
        new(e.InvoiceNo, e.Code, e.PeriodStart);

    private static TypedError AlreadyInvoiced(string code, ContractPeriod period, string invoiceNo) => new(
        ContractErrors.PeriodAlreadyInvoiced,
        $"The period {ContractRules.Day(period.Start)} – {ContractRules.Day(period.End)} of contract {code} is already invoiced on {invoiceNo}.",
        "periodStart",
        "period-invoiced-once",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(PostSalesCreditMemo))!, $"Credit invoice {invoiceNo} first to bill the period again."));

    /// <summary>The invoice of one period (spec model): the contract's lines at the period's prices, with the period's dates.</summary>
    private static ContractBillingRequested Request(ContractState contract, ContractPeriod period, Guid salesCommandId, DateOnly billingDate, IReadContext reads)
    {
        // The currency was checked when the contract was saved; a currency removed since refuses the invoice step itself.
        var decimals = ContractRules.CurrencyDecimals(contract.Currency, reads) ?? 2;
        var dates = " (" + ContractRules.Day(period.Start) + Dash + ContractRules.Day(period.End) + ")";
        var lines = contract.Lines
            .Select(l => new SalesLine(
                l.Description + dates,
                l.Quantity,
                ContractPricing.UnitPrice(l.UnitPrice, contract.Indexations, period.Start, decimals),
                l.ProductGroup,
                l.TaxCategory,
                l.Dimensions is { Count: > 0 } d ? d : null))
            .ToArray();
        return new ContractBillingRequested(
            contract.Code,
            period.Start,
            period.End,
            salesCommandId,
            contract.CustomerId,
            billingDate,
            contract.Currency,
            contract.Reference ?? contract.Code,
            lines);
    }

    /// <summary>Runs each requested invoice as the <c>sales.post-invoice</c> step after the billing command.</summary>
    internal sealed class Reactor : ISyncReactor<ContractBillingRequested>
    {
        public IEnumerable<Command> React(ContractBillingRequested @event, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(@event);
            return
            [
                new PostSalesInvoice(
                    @event.SalesCommandId,
                    @event.CustomerId,
                    @event.BillingDate,
                    @event.Lines,
                    DocumentDate: null,
                    SupplyDate: @event.PeriodEnd <= @event.BillingDate ? @event.PeriodEnd : null,
                    DueDate: null,
                    Currency: @event.Currency,
                    Reference: @event.Reference),
            ];
        }
    }

    /// <summary>Records the period a contract's <c>sales.post-invoice</c> step billed as invoiced, with the drawn number, in the same step.</summary>
    internal sealed class InvoiceContributor : IContributor<PostSalesInvoice>
    {
        public Contribution Contribute(PostSalesInvoice command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            var company = reads.Context.Company;
            if (!DerivedIds.IsReserved(command.CommandId)
                || decision.Events.Select(e => e.Event).OfType<SalesInvoicePosted>().FirstOrDefault() is not { } posted
                || reads.Get<ContractBillingRequestState>(ContractStreamsInternal.Request(company, command.CommandId)) is not { } state)
            {
                return Contribution.None;
            }

            var request = state.Request;
            var open = (ContractRules.Billing(request.Code, reads)?.Periods ?? []).FirstOrDefault(p => p.PeriodStart == request.PeriodStart && p.CreditMemoNo is null);
            if (open is not null)
            {
                // Never billed twice, also when two requests for one period end up in one plan.
                return new Contribution([], [], [AlreadyInvoiced(request.Code, new ContractPeriod(request.PeriodStart, request.PeriodEnd), open.InvoiceNo)]);
            }

            return new Contribution(
                [new EmittedEvent(
                    ContractStreams.Billing(company, request.Code),
                    new ContractPeriodInvoiced(request.Code, request.PeriodStart, request.PeriodEnd, posted.No, posted.Net, posted.Currency))],
                [],
                []);
        }
    }

    /// <summary>Records a credited contract invoice's period as credited, in the credit memo's step.</summary>
    internal sealed class CreditContributor : IContributor<PostSalesCreditMemo>
    {
        public Contribution Contribute(PostSalesCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            var company = reads.Context.Company;
            if (decision.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>().FirstOrDefault() is not { InvoiceNo: { } invoiceNo } memo
                || reads.Get<ContractInvoiceLink>(ContractStreamsInternal.InvoiceLink(company, invoiceNo)) is not { } link)
            {
                return Contribution.None;
            }

            // A partial credit memo (docs/specs/orders.md S4) is refused: the billing link is credited whole.
            if (command.Lines is { Count: > 0 })
            {
                return new Contribution([], [], [new TypedError(ContractErrors.PartialCreditNotAllowed, $"Invoice {invoiceNo} is a contract invoice; it is credited whole.", "lines", "credit-whole")]);
            }

            return new Contribution(
                [new EmittedEvent(ContractStreams.Billing(company, link.Code), new ContractPeriodCredited(link.Code, link.PeriodStart, link.InvoiceNo, memo.No))],
                [],
                []);
        }
    }
}
