using System.Text.Json.Serialization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Contracts;

/// <summary>How often a contract bills (spec docs/specs/slice-4/contracts.md, model).</summary>
public enum BillingInterval
{
    /// <summary>Every month: periods of one month.</summary>
    Monthly,

    /// <summary>Every quarter: periods of three months.</summary>
    Quarterly,

    /// <summary>Every year: periods of twelve months.</summary>
    Yearly,
}

/// <summary>When a billing period is due.</summary>
public enum BillingTiming
{
    /// <summary>On the period's first day.</summary>
    InAdvance,

    /// <summary>On the period's last day.</summary>
    InArrears,
}

/// <summary>One line of a contract: what is billed every period. The fields of a sales invoice line.</summary>
/// <param name="Description">What is billed; required. The invoice line adds the period's dates.</param>
/// <param name="Quantity">How many each period; greater than 0, at most 6 decimals.</param>
/// <param name="UnitPrice">Price of one unit, without tax, in the contract's currency, before indexation; 0 or more, at most 6 decimals.</param>
/// <param name="ProductGroup">The product posting group, e.g. <c>SERVICES</c>.</param>
/// <param name="TaxCategory">The tax category, e.g. <c>STANDARD</c>; left out, the sales defaulter decides it on each invoice.</param>
/// <param name="Dimensions">Dimension values copied onto the invoice line; null or empty for none.</param>
[Label("en", "Contract line")]
[Label("et", "Lepingu rida")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ContractLine(
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Scale(6)] decimal UnitPrice,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string ProductGroup,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string? TaxCategory = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null);

/// <summary>A price indexation of a contract: from a period start on, every unit price is raised (or lowered) by a percent.</summary>
/// <param name="EffectiveFrom">The first period start the indexation applies to.</param>
/// <param name="Percent">The change in percent, e.g. 3.5.</param>
public sealed record ContractIndexation(DateOnly EffectiveFrom, decimal Percent);

/// <summary>
/// Creates a recurring contract with a customer (spec C1–C2): version 1 of its record
/// <see cref="ContractStreams.Contract"/>. Customer, start date, interval, timing and currency are fixed once created.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The contract code: 1–20 of <c>A–Z 0–9 . - _</c>, unique in the company.</param>
/// <param name="CustomerId">The customer billed; must exist.</param>
/// <param name="Description">What the contract is; required.</param>
/// <param name="StartDate">The first day of the first billing period; periods are anchored on it.</param>
/// <param name="Interval">How long a billing period is.</param>
/// <param name="Timing">Whether a period is billed on its first day (in advance) or its last day (in arrears).</param>
/// <param name="Lines">What is billed every period; at least one.</param>
/// <param name="EndDate">The last day of the contract; null for open-ended. Must be the end of a billing period.</param>
/// <param name="Currency">ISO 4217 code of the invoices; null means the company's base currency.</param>
/// <param name="Reference">The customer's reference (e.g. their order number) printed on every invoice; null prints the contract code.</param>
/// <param name="BillFrom">
/// The first period to bill (a period start), for a contract already billed elsewhere until then; null means the start
/// date. No period ending before it is ever billed (spec C41–C44).
/// </param>
[ContractName("contract.create")]
[Keywords("en", "subscription", "recurring invoice", "recurring billing", "new contract")]
[Keywords("et", "leping", "püsiarve", "kordarve", "uus leping", "tellimus")]
[Label("en", "Create contract")]
[Label("et", "Loo leping")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateContract(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly StartDate,
    [Label("en", "Billing interval"), Label("et", "Arveldusperiood")] BillingInterval Interval,
    [Label("en", "Billing timing"), Label("et", "Arveldamise aeg")] BillingTiming Timing,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<ContractLine> Lines,
    [Label("en", "End date"), Label("et", "Lõppkuupäev")] DateOnly? EndDate = null,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference = null,
    [Label("en", "Bill from"), Label("et", "Arvelda alates"), Hint("en", "Left empty, billing starts with the first period. Set it for a contract already billed elsewhere until then."), Hint("et", "Tühjaks jättes algab arveldus esimesest perioodist. Määra see lepingule, mida on seni mujal arveldatud.")] DateOnly? BillFrom = null) : Command(CommandId);

/// <summary>
/// Changes a contract (spec C4–C5): its description, lines, reference and end date. A member left out keeps its value;
/// the reference or end date given as null clears it. The changes apply to periods not yet invoiced. An update that
/// changes nothing saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The contract.</param>
/// <param name="Description">The new description, or null to keep it.</param>
/// <param name="Lines">The new lines (base prices before indexation), or null to keep them.</param>
/// <param name="EndDate">The new end date (a period end, not before an invoiced period's end); null for open-ended; left out to keep it.</param>
/// <param name="Reference">The new reference; null to clear it; left out to keep it.</param>
/// <param name="ExpectedVersion">The version the caller edited; when given and not the current one, the command is refused.</param>
/// <param name="BillFrom">
/// The new first period to bill (a period start); null for the start date; left out to keep it. Checked (C42–C44) only when
/// it differs from the stored one: sent back as stored it is not checked again (ADR 0061).
/// </param>
[ContractName("contract.update")]
[Keywords("en", "terminate contract", "end contract", "cancel subscription")]
[Keywords("et", "lõpeta leping", "lepingu lõpetamine", "tühista tellimus")]
[Label("en", "Change contract")]
[Label("et", "Muuda lepingut")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateContract(
    Guid CommandId,
    [Label("en", "Contract"), Label("et", "Leping"), Reference(ContractReadNames.Contract)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<ContractLine>? Lines = null,
    [Label("en", "End date"), Label("et", "Lõppkuupäev")] Optional<DateOnly?>? EndDate = null,
    [Label("en", "Reference"), Label("et", "Viide")] Optional<string?>? Reference = null,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null,
    [Label("en", "Bill from"), Label("et", "Arvelda alates")] Optional<DateOnly?>? BillFrom = null) : Command(CommandId);

/// <summary>
/// Raises (or lowers) every unit price of a contract by a percent from a period start on (spec C19–C22): a new version
/// of the record with the indexation added. Each indexation is rounded to the currency's precision
/// (<see cref="ContractPricing.UnitPrice"/>).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The contract.</param>
/// <param name="Percent">The change in percent: more than −100, at most 100, not 0, at most 4 decimals.</param>
/// <param name="EffectiveFrom">A period start of the contract; no period from it on may be invoiced.</param>
[ContractName("contract.index-prices")]
[Keywords("en", "indexation", "price increase", "raise prices")]
[Keywords("et", "indekseerimine", "hinnatõus", "hindade tõstmine")]
[Label("en", "Index contract prices")]
[Label("et", "Indekseeri lepingu hinnad")]
public sealed record IndexContractPrices(
    Guid CommandId,
    [Label("en", "Contract"), Label("et", "Leping"), Reference(ContractReadNames.Contract)] string Code,
    [Label("en", "Percent"), Label("et", "Protsent"), Scale(4)] decimal Percent,
    [Label("en", "Effective from"), Label("et", "Kehtib alates")] DateOnly EffectiveFrom) : Command(CommandId);

/// <summary>
/// Bills every contract period due on or before the billing date that was never invoiced (spec C6–C18): one
/// <c>sales.post-invoice</c> per period, as follow-up steps of the same plan, at most 50 per run, taken round by round
/// (every contract's oldest due period first, spec §9 decision 5). With nothing due it is accepted and changes nothing.
/// Runs on a schedule with the billing date set to the occurrence's date; there the input pre-checks a run over all
/// contracts and lists the refused ones in <paramref name="Refused"/>, which the run leaves out and records (spec §9).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="BillingDate">The date the invoices post on; periods due on or before it are billed.</param>
/// <param name="ContractCode">Bill only this contract; null for every contract of the company.</param>
/// <param name="Refused">
/// The contracts the scheduled input's pre-check found refused (spec §9, #304): the run leaves them out and records each
/// with <c>contract.billing-refused</c>. Server-filled: in no generated contract, and accepted only on a kernel-derived
/// command id without a contract code. Left out of the canonical JSON while null, so a command without it keeps its
/// fingerprint.
/// </param>
[ContractName("contract.run-billing")]
[Keywords("en", "billing run", "invoice contracts", "bill subscriptions")]
[Keywords("et", "arveldus", "lepingute arveldamine", "püsiarvete koostamine")]
[Label("en", "Run contract billing")]
[Label("et", "Arvelda lepingud")]
public sealed record RunContractBilling(
    Guid CommandId,
    [Label("en", "Billing date"), Label("et", "Arvelduskuupäev")] DateOnly BillingDate,
    [Label("en", "Contract"), Label("et", "Leping"), Reference(ContractReadNames.Contract)] string? ContractCode = null,
    [ServerFilled, Label("en", "Refused contracts"), Label("et", "Keeldutud lepingud")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<ContractRefusal>? Refused = null) : Command(CommandId);

/// <summary>
/// Bills one period of a contract now (spec C24–C26): a period not invoiced yet, also before it is due, or a period
/// whose invoice was credited. The only way a credited period is billed again.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The contract.</param>
/// <param name="PeriodStart">The first day of the period; a period start of the contract within its end date.</param>
/// <param name="BillingDate">The date the invoice posts on.</param>
[ContractName("contract.bill-period")]
[Keywords("en", "bill again", "rebill", "bill early")]
[Keywords("et", "arvelda uuesti", "arvelda periood")]
[Label("en", "Bill contract period")]
[Label("et", "Arvelda lepingu periood")]
public sealed record BillContractPeriod(
    Guid CommandId,
    [Label("en", "Contract"), Label("et", "Leping"), Reference(ContractReadNames.Contract)] string Code,
    [Label("en", "Period start"), Label("et", "Perioodi algus")] DateOnly PeriodStart,
    [Label("en", "Billing date"), Label("et", "Arvelduskuupäev")] DateOnly BillingDate) : Command(CommandId);

/// <summary>A billing period of a contract was invoiced (stream <see cref="ContractStreams.Billing"/>; emitted with the invoice's posting).</summary>
/// <param name="Code">The contract.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="PeriodEnd">The period's last day (the invoice's supply date when the period had ended by the billing date).</param>
/// <param name="InvoiceNo">The sales invoice, e.g. <c>SI-1</c>.</param>
/// <param name="Net">The invoice's net, in its currency.</param>
/// <param name="Currency">The invoice's currency.</param>
[ContractName("contract.period-invoiced")]
[Label("en", "Contract period invoiced")]
[Label("et", "Lepingu periood arveldatud")]
public sealed record ContractPeriodInvoiced(string Code, DateOnly PeriodStart, DateOnly PeriodEnd, string InvoiceNo, decimal Net, string Currency) : Event;

/// <summary>The invoice of a contract period was credited (stream <see cref="ContractStreams.Billing"/>; emitted with the credit memo's posting).</summary>
/// <param name="Code">The contract.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="InvoiceNo">The credited invoice.</param>
/// <param name="CreditMemoNo">The credit memo.</param>
[ContractName("contract.period-credited")]
[Label("en", "Contract period credited")]
[Label("et", "Lepingu perioodile kreeditarve tehtud")]
public sealed record ContractPeriodCredited(string Code, DateOnly PeriodStart, string InvoiceNo, string CreditMemoNo) : Event;

/// <summary>A billing run billed or refused something (stream <see cref="ContractStreams.Run"/> of its billing date).</summary>
/// <param name="BillingDate">The run's billing date.</param>
/// <param name="ContractCode">The one contract the run was for, or null for all.</param>
/// <param name="Invoiced">How many periods it invoiced.</param>
/// <param name="Remaining">How many due periods of contracts it did not refuse it left for the next run (more than 50 were due).</param>
/// <param name="Refused">How many refusals of contracts it recorded (spec §9, #304); null when none, and then left out of the JSON.</param>
[ContractName("contract.billing-run-completed")]
[Label("en", "Contract billing run completed")]
[Label("et", "Lepingute arveldus tehtud")]
public sealed record ContractBillingRunCompleted(
    DateOnly BillingDate,
    string? ContractCode,
    int Invoiced,
    int Remaining,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Refused = null) : Event;

/// <summary>A contract as saved (the record's state; <paramref name="Version"/> is the record version).</summary>
/// <param name="Code">The contract code.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="Description">The description.</param>
/// <param name="StartDate">The first day of the first period.</param>
/// <param name="EndDate">The last day, or null.</param>
/// <param name="Interval">The billing interval.</param>
/// <param name="Timing">The billing timing.</param>
/// <param name="Currency">The currency code, resolved to the base currency when not given.</param>
/// <param name="Reference">The customer's reference, or null.</param>
/// <param name="Lines">The lines, with base prices.</param>
/// <param name="Indexations">The indexations, ordered by effective-from date.</param>
/// <param name="Version">The record version.</param>
/// <param name="BillFrom">The first period to bill as given, or null for the start date.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ContractState(
    string Code,
    Guid CustomerId,
    string Description,
    DateOnly StartDate,
    DateOnly? EndDate,
    BillingInterval Interval,
    BillingTiming Timing,
    string Currency,
    string? Reference,
    IReadOnlyList<ContractLine> Lines,
    IReadOnlyList<ContractIndexation> Indexations,
    long Version,
    DateOnly? BillFrom = null);

/// <summary>One invoice of a contract period in the billing ledger.</summary>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="PeriodEnd">The period's last day.</param>
/// <param name="InvoiceNo">The invoice.</param>
/// <param name="Net">The invoice's net, in its currency.</param>
/// <param name="CreditMemoNo">The credit memo that credited it, or null.</param>
public sealed record ContractBilledPeriod(DateOnly PeriodStart, DateOnly PeriodEnd, string InvoiceNo, decimal Net, string? CreditMemoNo = null);

/// <summary>The billing ledger of a contract (stream <see cref="ContractStreams.Billing"/>): every period invoice, in the order invoiced.</summary>
/// <param name="Code">The contract.</param>
/// <param name="Periods">The invoices of periods, oldest first; a period billed again after a credit appears twice.</param>
/// <param name="Refusal">The open refusal of the contract's billing (spec §9, #304), or null.</param>
public sealed record ContractBillingState(string Code, IReadOnlyList<ContractBilledPeriod> Periods, ContractOpenRefusal? Refusal = null);

/// <summary>A billing period: its first and last day.</summary>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
public sealed record ContractPeriod(DateOnly Start, DateOnly End);

/// <summary>The records and streams of the contracts module; every key starts with the company id.</summary>
public static class ContractStreams
{
    /// <summary>Record category of contracts (versioned master data).</summary>
    public const string ContractCategory = "contracts.contract";

    /// <summary>Category of the contracts' billing ledgers (event-sourced).</summary>
    public const string BillingCategory = "contracts.billing";

    /// <summary>Category of billing run streams, one per billing date (event-sourced).</summary>
    public const string RunCategory = "contracts.run";

    /// <summary>A contract's record.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The contract code.</param>
    public static StreamId Contract(CompanyId company, string code) => StreamId.For(ContractCategory, Key(company, code));

    /// <summary>A contract's billing ledger.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The contract code.</param>
    public static StreamId Billing(CompanyId company, string code) => StreamId.For(BillingCategory, Key(company, code));

    /// <summary>The billing runs of one billing date.</summary>
    /// <param name="company">The company.</param>
    /// <param name="billingDate">The billing date.</param>
    public static StreamId Run(CompanyId company, DateOnly billingDate) =>
        StreamId.For(RunCategory, Key(company, billingDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));

    private static string Key(CompanyId company, string key) => company.Value.ToString("D") + ":" + key;
}

/// <summary>Names of the contracts module's read surface (spec C39).</summary>
public static class ContractReadNames
{
    /// <summary>The contract record (<c>/records/contract/{code}</c>) and lookup.</summary>
    public const string Contract = "contract";

    /// <summary>The company's contracts; filter <c>customerId</c>.</summary>
    public const string ContractList = "contract.list";
}
