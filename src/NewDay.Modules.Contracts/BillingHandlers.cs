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

    public static Decision RunBilling(RunContractBilling c, IReadContext reads)
    {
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

        var due = new List<(ContractState Contract, ContractPeriod Period, DateOnly Due)>();
        foreach (var code in codes)
        {
            if (ContractRules.Contract(code, reads) is not { } contract)
            {
                continue;
            }

            // Runs bill only periods never invoiced: a credited period waits for contract.bill-period (open question 9).
            var invoiced = ContractRules.EverInvoicedStarts(ContractRules.Billing(code, reads));
            foreach (var (_, period) in ContractPeriods.All(contract.StartDate, contract.Interval, contract.EndDate))
            {
                var dueOn = ContractPeriods.Due(period, contract.Timing);
                if (dueOn > c.BillingDate)
                {
                    break;
                }

                if (period.Start >= ContractRules.FirstBilled(contract) && !invoiced.Contains(period.Start))
                {
                    due.Add((contract, period, dueOn));
                }
            }
        }

        if (due.Count == 0)
        {
            return Decision.None;
        }

        var billed = due
            .OrderBy(d => d.Due)
            .ThenBy(d => d.Contract.Code, StringComparer.Ordinal)
            .ThenBy(d => d.Period.Start)
            .Take(ContractsModule.MaxPeriodsPerRun)
            .ToArray();
        var decision = Decision.None;
        foreach (var (contract, period, _) in billed)
        {
            var salesCommandId = DerivedIds.For(
                reads.Context.Tenant, RunStepKind, company.Value.ToString("D"), c.CommandId.ToString("D"), contract.Code, ContractRules.Day(period.Start));
            decision = decision.AndEmit(ContractStreamsInternal.Request(company, salesCommandId), Request(contract, period, salesCommandId, c.BillingDate, reads));
        }

        return decision.AndEmit(
            ContractStreams.Run(company, c.BillingDate),
            new ContractBillingRunCompleted(c.BillingDate, c.ContractCode, billed.Length, due.Count - billed.Length));
    }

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

    /// <summary>The billing ledger fold.</summary>
    public static ContractBillingState? ApplyBilling(ContractBillingState? state, Event e) => e switch
    {
        ContractPeriodInvoiced invoiced => new ContractBillingState(
            invoiced.Code,
            [.. state?.Periods ?? [], new ContractBilledPeriod(invoiced.PeriodStart, invoiced.PeriodEnd, invoiced.InvoiceNo, invoiced.Net)]),
        ContractPeriodCredited credited when state is not null => state with
        {
            Periods = [.. state.Periods.Select(p => p.InvoiceNo == credited.InvoiceNo ? p with { CreditMemoNo = credited.CreditMemoNo } : p)],
        },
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
