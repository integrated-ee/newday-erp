using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Contracts;

/// <summary>
/// A contract was created (stream <see cref="ContractStreamsInternal.Directory"/> of its company): the company's
/// directory of contracts, which a billing run for every contract reads. Versioned records publish no events
/// (ADR 0006 item 4), so the module emits this one from the same handler (ADR 0021).
/// </summary>
/// <param name="Code">The contract code.</param>
/// <param name="CustomerId">The customer.</param>
[ContractName("contract.created")]
[Label("en", "Contract created")]
[Label("et", "Leping loodud")]
public sealed record ContractCreated(string Code, Guid CustomerId) : Event;

/// <summary>
/// A billing run or <c>contract.bill-period</c> decided to invoice one period (stream
/// <see cref="ContractStreamsInternal.Request"/>, keyed by the sales step's command id). A sync reactor turns it into the
/// <c>sales.post-invoice</c> step right after; the module's contributor to that step records
/// <see cref="ContractPeriodInvoiced"/> with the drawn number. The lines are the invoice lines as the contract priced them.
/// </summary>
/// <param name="Code">The contract.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="PeriodEnd">The period's last day; the invoice's supply date only when the period has ended by the billing date (else none).</param>
/// <param name="SalesCommandId">The command id of the <c>sales.post-invoice</c> step (derived from the billing command's id).</param>
/// <param name="CustomerId">The contract's customer.</param>
/// <param name="BillingDate">The invoice's posting date.</param>
/// <param name="Currency">The contract's currency.</param>
/// <param name="Reference">The invoice's reference: the contract's reference, else its code.</param>
/// <param name="Lines">The invoice lines, in contract line order.</param>
[ContractName("contract.billing-requested")]
[Label("en", "Contract period billing requested")]
[Label("et", "Lepingu perioodi arveldamine taotletud")]
public sealed record ContractBillingRequested(
    string Code,
    DateOnly PeriodStart,
    DateOnly PeriodEnd,
    Guid SalesCommandId,
    Guid CustomerId,
    DateOnly BillingDate,
    string Currency,
    string Reference,
    IReadOnlyList<SalesLine> Lines) : Event;

/// <summary>The contracts of a company (stream <see cref="ContractStreamsInternal.Directory"/>), in creation order.</summary>
/// <param name="Codes">The contract codes.</param>
public sealed record ContractDirectoryState(IReadOnlyList<string> Codes);

/// <summary>A billing request (stream <see cref="ContractStreamsInternal.Request"/>).</summary>
/// <param name="Request">What was requested.</param>
public sealed record ContractBillingRequestState(ContractBillingRequested Request);

/// <summary>The billing runs of one billing date (stream <see cref="ContractStreams.Run"/>), in order.</summary>
/// <param name="Runs">The runs that billed something.</param>
public sealed record ContractBillingRunsState(IReadOnlyList<ContractBillingRunCompleted> Runs);

/// <summary>A contract invoice by number (synchronous projection <see cref="ContractStreamsInternal.InvoiceLink"/>): what its credit memo marks credited.</summary>
/// <param name="InvoiceNo">The sales invoice.</param>
/// <param name="Code">The contract it billed.</param>
/// <param name="PeriodStart">The period it billed.</param>
public sealed record ContractInvoiceLink(string InvoiceNo, string Code, DateOnly PeriodStart);

/// <summary>The module's own streams besides the public ones in <see cref="ContractStreams"/>.</summary>
public static class ContractStreamsInternal
{
    /// <summary>Category of the company directories of contracts (event-sourced).</summary>
    public const string DirectoryCategory = "contracts.directory";

    /// <summary>Category of billing requests (event-sourced, one per invoice step).</summary>
    public const string RequestCategory = "contracts.request";

    /// <summary>Category of contract invoices by number (synchronous projection).</summary>
    public const string InvoiceLinkCategory = "contracts.invoice";

    /// <summary>The company's directory of contracts.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Directory(CompanyId company) => StreamId.For(DirectoryCategory, company.Value.ToString("D"));

    /// <summary>The billing request of one <c>sales.post-invoice</c> step.</summary>
    /// <param name="company">The company.</param>
    /// <param name="salesCommandId">The step's command id.</param>
    public static StreamId Request(CompanyId company, Guid salesCommandId) =>
        StreamId.For(RequestCategory, company.Value.ToString("D") + ":" + salesCommandId.ToString("D"));

    /// <summary>A contract invoice by number.</summary>
    /// <param name="company">The company.</param>
    /// <param name="invoiceNo">The invoice number.</param>
    public static StreamId InvoiceLink(CompanyId company, string invoiceNo) =>
        StreamId.For(InvoiceLinkCategory, company.Value.ToString("D") + ":" + Uri.EscapeDataString(invoiceNo));

    /// <summary>The company part of a company-scoped stream key (<c>{company}:{rest}</c>).</summary>
    /// <param name="stream">The stream.</param>
    internal static string CompanyPart(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : stream.Key;
    }
}
