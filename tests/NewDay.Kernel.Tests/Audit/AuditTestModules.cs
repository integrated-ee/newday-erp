using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NewDay.Kernel.Tests.Audit;

// Small sales-like and tax-like modules for the audit, explain and history tests (issue #33).
// The real sales module and tax engine are built in parallel; these model just enough of them:
// customers with versioned cards, invoices and credit memos with document numbers from a series,
// customer parties on the receivables line, and a dated tax rate table read as a value.
//
// Accounts: 1000 bank, 1200 receivables, 2300 customer prepayments, 2410 tax payable, 3000 revenue.

[ContractName("sales.create-customer")]
public sealed record CreateCustomer(Guid CommandId, string CustomerId, string Name, string? Street, string City, int PaymentDays) : Command(CommandId);

/// <summary>Sets the whole card; the handler emits one event per part that actually changed.</summary>
[ContractName("sales.update-customer")]
public sealed record UpdateCustomer(Guid CommandId, string CustomerId, string Name, string? Street, string City, int PaymentDays) : Command(CommandId);

/// <summary>Posts an invoice of one net amount; a defaulter fills the tax category.</summary>
[ContractName("sales.post-invoice")]
public sealed record PostInvoice(Guid CommandId, string CustomerId, DateOnly PostingDate, decimal Net, string? TaxCategory = null) : Command(CommandId);

/// <summary>Credits an invoice: in full when <see cref="Net"/> is null, otherwise that net amount.</summary>
[ContractName("sales.post-credit-memo")]
public sealed record PostCreditMemo(Guid CommandId, string InvoiceNo, DateOnly PostingDate, decimal? Net = null) : Command(CommandId);

/// <summary>Books a prepayment: bank debit, customer prepayments credit with the customer as party, no document number.</summary>
[ContractName("sales.receive-prepayment")]
public sealed record ReceivePrepayment(Guid CommandId, string CustomerId, DateOnly PostingDate, decimal Amount) : Command(CommandId);

/// <summary>
/// Posts an adjustment whose entry has two primary lines (receivables debit for the customer, revenue
/// credit) and a balanced pair in the parallel ledger: receivables debit for the same customer and a
/// credit on 3900, an account only the parallel ledger uses. Lines in that order (0..3).
/// </summary>
[ContractName("sales.post-adjustment")]
public sealed record PostAdjustment(Guid CommandId, string CustomerId, string DocumentNo, DateOnly PostingDate, decimal Amount, decimal ParallelAmount) : Command(CommandId);

[ContractName("sales.adjustment-posted")]
public sealed record AdjustmentPosted(string DocumentNo, string CustomerId, decimal Amount, decimal ParallelAmount) : Event;

public sealed record SalesAdjustment(string DocumentNo, string CustomerId, decimal Amount, decimal ParallelAmount);

[ContractName("sales.customer-created")]
public sealed record CustomerCreated(string CustomerId, string Name, string? Street, string City, int PaymentDays) : Event;

[ContractName("sales.customer-renamed")]
public sealed record CustomerRenamed(string CustomerId, string Name) : Event;

[ContractName("sales.customer-moved")]
public sealed record CustomerMoved(string CustomerId, string? Street, string City) : Event;

[ContractName("sales.customer-payment-terms-changed")]
public sealed record CustomerPaymentTermsChanged(string CustomerId, int PaymentDays) : Event;

[ContractName("sales.invoice-posted")]
public sealed record InvoicePosted(string InvoiceNo, string CustomerId, DateOnly PostingDate, decimal Net, decimal Tax, string TaxCategory, decimal TaxRate) : Event;

[ContractName("sales.invoice-credited")]
public sealed record InvoiceCredited(string InvoiceNo, string CreditMemoNo, decimal Net) : Event;

[ContractName("sales.credit-memo-posted")]
public sealed record CreditMemoPosted(string CreditMemoNo, string InvoiceNo, string CustomerId, DateOnly PostingDate, decimal Net, decimal Tax) : Event;

[ContractName("sales.prepayment-received")]
public sealed record PrepaymentReceived(string CustomerId, DateOnly PostingDate, decimal Amount) : Event;

public sealed record CustomerAddress(string? Street, string City);

/// <summary>The customer card. Property order (customerId, name, address.street, address.city, paymentDays) is the field order of a history change.</summary>
public sealed record CustomerCard(string CustomerId, string Name, CustomerAddress Address, int PaymentDays);

public sealed record SalesInvoice(string InvoiceNo, string CustomerId, DateOnly PostingDate, decimal Net, decimal Tax, string TaxCategory, decimal TaxRate, decimal CreditedNet);

public sealed record SalesCreditMemo(string CreditMemoNo, string InvoiceNo, decimal Net, decimal Tax);

public sealed record PrepaymentLog(string CustomerId, decimal Total);

public sealed class SalesTestModule : IModule
{
    public const string InvoiceSeries = "SI";
    public const string CreditMemoSeries = "SC";
    public const string StandardCategory = "STANDARD";

    public const string Bank = "1000";
    public const string Receivables = "1200";
    public const string Prepayments = "2300";
    public const string TaxPayable = "2410";
    public const string Revenue = "3000";
    public const string ParallelOnly = "3900";
    public const string ParallelLedger = "parallel";

    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "sales";

    public static StreamId Customer(string id) => StreamId.For("sales.customer", id);

    public static StreamId Invoice(string no) => StreamId.For("sales.invoice", no);

    public static StreamId CreditMemo(string no) => StreamId.For("sales.credit-memo", no);

    public static StreamId Prepayment(string customerId) => StreamId.For("sales.prepayment", customerId);

    public static PartyRef Party(string customerId) => new("customer", customerId);

    public void Register(IModuleBuilder builder) => builder
        .Event<CustomerCreated>()
        .Event<CustomerRenamed>()
        .Event<CustomerMoved>()
        .Event<CustomerPaymentTermsChanged>()
        .Event<InvoicePosted>()
        .Event<InvoiceCredited>()
        .Event<CreditMemoPosted>()
        .Event<PrepaymentReceived>()
        .Event<AdjustmentPosted>()
        .Projection<SalesAdjustment>("sales.adjustment", (state, e) => e is AdjustmentPosted x
            ? new SalesAdjustment(x.DocumentNo, x.CustomerId, x.Amount, x.ParallelAmount)
            : state)
        .Projection<CustomerCard>("sales.customer", (state, e) => e switch
        {
            CustomerCreated x => new CustomerCard(x.CustomerId, x.Name, new CustomerAddress(x.Street, x.City), x.PaymentDays),
            CustomerRenamed x => state! with { Name = x.Name },
            CustomerMoved x => state! with { Address = new CustomerAddress(x.Street, x.City) },
            CustomerPaymentTermsChanged x => state! with { PaymentDays = x.PaymentDays },
            _ => state,
        })
        .Projection<SalesInvoice>("sales.invoice", (state, e) => e switch
        {
            InvoicePosted x => new SalesInvoice(x.InvoiceNo, x.CustomerId, x.PostingDate, x.Net, x.Tax, x.TaxCategory, x.TaxRate, 0m),
            InvoiceCredited x => state! with { CreditedNet = state.CreditedNet + x.Net },
            _ => state,
        })
        .Projection<SalesCreditMemo>("sales.credit-memo", (state, e) => e is CreditMemoPosted x
            ? new SalesCreditMemo(x.CreditMemoNo, x.InvoiceNo, x.Net, x.Tax)
            : state)
        .Projection<PrepaymentLog>("sales.prepayment", (state, e) => e is PrepaymentReceived x
            ? new PrepaymentLog(x.CustomerId, (state?.Total ?? 0m) + x.Amount)
            : state)
        .Default(new DefaultTaxCategory())
        .Handle<CreateCustomer>(Create)
        .Handle<UpdateCustomer>(Update)
        .Handle<PostInvoice>(PostSalesInvoice)
        .Handle<PostCreditMemo>(PostSalesCreditMemo)
        .Handle<ReceivePrepayment>(Receive)
        .Handle<PostAdjustment>(Adjust);

    private static Decision Adjust(PostAdjustment c, IReadContext reads)
    {
        if (reads.Get<CustomerCard>(Customer(c.CustomerId)) is null)
        {
            return Decision.Refuse(CustomerNotFound(c.CustomerId));
        }

        if (c.Amount <= 0 || c.ParallelAmount <= 0)
        {
            return Decision.Refuse(new TypedError("sales.amount-not-positive", "Adjust by a positive amount.", "amount", "amount-positive"));
        }

        var party = Party(c.CustomerId);
        return Decision.Emit(StreamId.For("sales.adjustment", c.DocumentNo), new AdjustmentPosted(c.DocumentNo, c.CustomerId, c.Amount, c.ParallelAmount))
            .AndPost(new JournalEntryBuilder(c.PostingDate, Eur)
                .DocumentNo(c.DocumentNo)
                .Description("Adjustment " + c.DocumentNo)
                .Debit(Receivables, c.Amount, party: party)
                .Credit(Revenue, c.Amount)
                .Line(new JournalLine(Receivables, new Money(c.ParallelAmount, Eur), Dimensions.None, Ledger: ParallelLedger, Party: party))
                .Line(new JournalLine(ParallelOnly, new Money(-c.ParallelAmount, Eur), Dimensions.None, Ledger: ParallelLedger))
                .Build());
    }

    private static TypedError CustomerNotFound(string id) =>
        new("sales.customer-not-found", "Customer " + id + " does not exist.", "customerId", "customer-exists",
            new SuggestedCommand("sales.create-customer", "Create the customer first."));

    private static Decision Create(CreateCustomer c, IReadContext reads)
    {
        if (string.IsNullOrWhiteSpace(c.Name))
        {
            return Decision.Refuse(new TypedError("sales.name-required", "A customer needs a name.", "name", "name-required"));
        }

        return reads.Get<CustomerCard>(Customer(c.CustomerId)) is not null
            ? Decision.Refuse(new TypedError("sales.customer-exists", "Customer " + c.CustomerId + " already exists.", "customerId", "customer-unique"))
            : Decision.Emit(Customer(c.CustomerId), new CustomerCreated(c.CustomerId, c.Name, c.Street, c.City, c.PaymentDays));
    }

    private static Decision Update(UpdateCustomer c, IReadContext reads)
    {
        var card = reads.Get<CustomerCard>(Customer(c.CustomerId));
        if (card is null)
        {
            return Decision.Refuse(CustomerNotFound(c.CustomerId));
        }

        var stream = Customer(c.CustomerId);
        var decision = Decision.None;
        if (!string.Equals(card.Name, c.Name, StringComparison.Ordinal))
        {
            decision = decision.AndEmit(stream, new CustomerRenamed(c.CustomerId, c.Name));
        }

        if (card.Address != new CustomerAddress(c.Street, c.City))
        {
            decision = decision.AndEmit(stream, new CustomerMoved(c.CustomerId, c.Street, c.City));
        }

        if (card.PaymentDays != c.PaymentDays)
        {
            decision = decision.AndEmit(stream, new CustomerPaymentTermsChanged(c.CustomerId, c.PaymentDays));
        }

        return decision.Events.Count == 0
            ? Decision.Refuse(new TypedError("sales.customer-unchanged", "Nothing to change.", null, "change-required"))
            : decision;
    }

    private static Decision PostSalesInvoice(PostInvoice c, IReadContext reads)
    {
        if (reads.Get<CustomerCard>(Customer(c.CustomerId)) is null)
        {
            return Decision.Refuse(CustomerNotFound(c.CustomerId));
        }

        if (c.Net <= 0)
        {
            return Decision.Refuse(new TypedError("sales.amount-not-positive", "Invoice a positive amount.", "net", "amount-positive"));
        }

        var category = c.TaxCategory ?? StandardCategory;
        var rate = reads.Use<TaxRateTable, TaxRateUsed?>(TaxTestModule.RateTable(category), t => TaxTestModule.RateOn(t, c.PostingDate));
        if (rate is null)
        {
            return Decision.Refuse(new TypedError("sales.tax-rate-missing", "No tax rate is valid on the posting date.", "postingDate", "tax-rate-valid"));
        }

        var tax = decimal.Round(c.Net * rate.Rate / 100m, 2, MidpointRounding.AwayFromZero);
        return Decision.WithNumber(InvoiceSeries, no =>
            Decision.Emit(Invoice(no.Value), new InvoicePosted(no.Value, c.CustomerId, c.PostingDate, c.Net, tax, category, rate.Rate))
                .AndPost(new JournalEntryBuilder(c.PostingDate, Eur)
                    .DocumentNo(no.Value)
                    .Description("Sales invoice " + no.Value)
                    .Credit(Revenue, c.Net)
                    .Credit(TaxPayable, tax)
                    .BalanceTo(Receivables, party: Party(c.CustomerId))
                    .Build()));
    }

    private static Decision PostSalesCreditMemo(PostCreditMemo c, IReadContext reads)
    {
        var invoice = reads.Get<SalesInvoice>(Invoice(c.InvoiceNo));
        if (invoice is null)
        {
            return Decision.Refuse(new TypedError("sales.invoice-not-found", "Invoice " + c.InvoiceNo + " does not exist.", "invoiceNo", "invoice-exists"));
        }

        var remaining = invoice.Net - invoice.CreditedNet;
        var net = c.Net ?? remaining;
        if (net <= 0 || net > remaining)
        {
            return Decision.Refuse(new TypedError("sales.credit-exceeds-invoice", "Credit at most what is left of the invoice.", "net", "credit-within-invoice"));
        }

        var tax = decimal.Round(net * invoice.TaxRate / 100m, 2, MidpointRounding.AwayFromZero);
        return Decision.WithNumber(CreditMemoSeries, no =>
            Decision.Emit(CreditMemo(no.Value), new CreditMemoPosted(no.Value, c.InvoiceNo, invoice.CustomerId, c.PostingDate, net, tax))
                .AndEmit(Invoice(c.InvoiceNo), new InvoiceCredited(c.InvoiceNo, no.Value, net))
                .AndPost(new JournalEntryBuilder(c.PostingDate, Eur)
                    .DocumentNo(no.Value)
                    .Description("Credit memo " + no.Value + " for " + c.InvoiceNo)
                    .Debit(Revenue, net)
                    .Debit(TaxPayable, tax)
                    .BalanceTo(Receivables, party: Party(invoice.CustomerId))
                    .Build()));
    }

    private static Decision Receive(ReceivePrepayment c, IReadContext reads)
    {
        if (reads.Get<CustomerCard>(Customer(c.CustomerId)) is null)
        {
            return Decision.Refuse(CustomerNotFound(c.CustomerId));
        }

        if (c.Amount <= 0)
        {
            return Decision.Refuse(new TypedError("sales.amount-not-positive", "Receive a positive amount.", "amount", "amount-positive"));
        }

        return Decision.Emit(Prepayment(c.CustomerId), new PrepaymentReceived(c.CustomerId, c.PostingDate, c.Amount))
            .AndPost(new JournalEntryBuilder(c.PostingDate, Eur)
                .Description("Prepayment from " + c.CustomerId)
                .Debit(Bank, c.Amount)
                .Credit(Prepayments, c.Amount, party: Party(c.CustomerId))
                .Build());
    }

    private sealed class DefaultTaxCategory : ICommandDefaulter<PostInvoice>
    {
        public PostInvoice Default(PostInvoice command, IReadContext reads) =>
            command.TaxCategory is null ? command with { TaxCategory = StandardCategory } : command;
    }
}

[ContractName("tax.rate-set")]
public sealed record TaxRateSet(string Category, decimal Rate, DateOnly ValidFrom) : Event;

public sealed record TaxRateRow(decimal Rate, DateOnly ValidFrom);

/// <summary>A dated rate table of one tax category.</summary>
public sealed record TaxRateTable(string Category, IReadOnlyList<TaxRateRow> Rates);

/// <summary>The value a posting reads from the rate table: the rate valid on its date. Value equality, as <see cref="IReadContext.Use{TState, TValue}"/> needs.</summary>
public sealed record TaxRateUsed(string Category, decimal Rate, DateOnly ValidFrom);

/// <summary>
/// Models the tax engine: a dated rate table per category and a line explainer that explains a tax
/// line by its category, the rate and its valid-from date (from the value read in the audit record)
/// and the base (from the invoice event the command appended).
/// </summary>
public sealed class TaxTestModule : IModule
{
    public const string RateCategory = "tax.rate-table";

    public string Name => "tax";

    public static StreamId RateTable(string category) => StreamId.For(RateCategory, category);

    public static TaxRateUsed? RateOn(TaxRateTable? table, DateOnly date)
    {
        var row = table?.Rates.Where(r => r.ValidFrom <= date).MaxBy(r => r.ValidFrom);
        return table is null || row is null ? null : new TaxRateUsed(table.Category, row.Rate, row.ValidFrom);
    }

    public void Register(IModuleBuilder builder) => builder
        .Event<TaxRateSet>()
        .Projection<TaxRateTable>(RateCategory, (state, e) => e is TaxRateSet s
            ? new TaxRateTable(s.Category, [.. state?.Rates ?? [], new TaxRateRow(s.Rate, s.ValidFrom)])
            : state)
        .Explain(new TaxLineExplainer());

    private sealed class TaxLineExplainer : ILineExplainer
    {
        public IEnumerable<ExplainFact> Explain(LineExplainContext context)
        {
            if (!string.Equals(context.Line.Account, SalesTestModule.TaxPayable, StringComparison.Ordinal))
            {
                return [];
            }

            var read = context.Audit.Reads.FirstOrDefault(r => r.Kind == AuditReadKind.Value && r.Stream.Category == RateCategory);
            var posted = context.Events.FirstOrDefault(e => e.Event is InvoicePosted);
            if (read?.Value is null || posted is null)
            {
                return [];
            }

            using var json = JsonDocument.Parse(read.Value);
            var root = json.RootElement;
            var invoice = (InvoicePosted)posted.Event;
            return
            [
                new ExplainFact("tax.category", "Tax category", root.GetProperty("category").GetString()!, read.Stream),
                new ExplainFact("tax.rate", "Tax rate (%)", root.GetProperty("rate").GetDecimal().ToString(CultureInfo.InvariantCulture), read.Stream),
                new ExplainFact("tax.valid-from", "Rate valid from", root.GetProperty("validFrom").GetString()!, read.Stream),
                new ExplainFact("tax.base", "Tax base", invoice.Net.ToString("0.00", CultureInfo.InvariantCulture), posted.Stream),
            ];
        }
    }
}

/// <summary>A second module with an explainer for tax lines, to prove explainers run in module registration order.</summary>
public sealed class TaxReviewModule : IModule
{
    public static readonly ExplainFact NotReviewed = new("tax-review.status", "Review status", "not reviewed");

    public string Name => "tax-review";

    public void Register(IModuleBuilder builder) => builder.Explain(new ReviewExplainer());

    private sealed class ReviewExplainer : ILineExplainer
    {
        public IEnumerable<ExplainFact> Explain(LineExplainContext context) =>
            string.Equals(context.Line.Account, SalesTestModule.TaxPayable, StringComparison.Ordinal) ? [NotReviewed] : [];
    }
}

[ContractName("crm.open-contact-log")]
public sealed record OpenContactLog(Guid CommandId, string CustomerId) : Command(CommandId);

[ContractName("crm.contact-log-opened")]
public sealed record ContactLogOpened(string CustomerId) : Event;

public sealed record ContactLog(string CustomerId);

/// <summary>A sync reactor: every new customer gets a contact log, as a follow-up command in the same plan.</summary>
public sealed class CrmTestModule : IModule
{
    public string Name => "crm";

    public static StreamId Log(string customerId) => StreamId.For("crm.contact-log", customerId);

    /// <summary>The follow-up command's id, derived from the event.</summary>
    public static Guid LogCommandId(string customerId) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("crm/contact-log/" + customerId)).AsSpan(0, 16));

    public void Register(IModuleBuilder builder) => builder
        .Event<ContactLogOpened>()
        .Projection<ContactLog>("crm.contact-log", (state, e) => e is ContactLogOpened o ? new ContactLog(o.CustomerId) : state)
        .Handle<OpenContactLog>((c, reads) => reads.Get<ContactLog>(Log(c.CustomerId)) is not null
            ? Decision.Refuse(new TypedError("crm.contact-log-exists", "The contact log exists.", "customerId", "log-unique"))
            : Decision.Emit(Log(c.CustomerId), new ContactLogOpened(c.CustomerId)))
        .React(new OpenLogForNewCustomer());

    private sealed class OpenLogForNewCustomer : ISyncReactor<CustomerCreated>
    {
        public IEnumerable<Command> React(CustomerCreated @event, IReadContext reads) =>
            [new OpenContactLog(LogCommandId(@event.CustomerId), @event.CustomerId)];
    }
}

[ContractName("pricing.set-price")]
public sealed record SetPrice(Guid CommandId, string Item, decimal Price, string Unit) : Command(CommandId);

[ContractName("pricing.price-set")]
public sealed record PriceSet(string Item, decimal Price, string Unit) : Event;

public sealed record PriceCard(string Item, decimal Price, string Unit);

/// <summary>A price list: every set-price command appends an event, even when only the decimal's scale differs.</summary>
public sealed class PricingTestModule : IModule
{
    public string Name => "pricing";

    public static StreamId Price(string item) => StreamId.For("pricing.price", item);

    public void Register(IModuleBuilder builder) => builder
        .Event<PriceSet>()
        .Projection<PriceCard>("pricing.price", (state, e) => e is PriceSet p ? new PriceCard(p.Item, p.Price, p.Unit) : state)
        .Handle<SetPrice>((c, _) => Decision.Emit(Price(c.Item), new PriceSet(c.Item, c.Price, c.Unit)));
}

/// <summary>An explainer that fails, to prove explain names the culprit instead of failing anonymously.</summary>
public sealed class ThrowingLineExplainer : ILineExplainer
{
    public static readonly FormatException Failure = new("The explainer could not read the line.");

    public IEnumerable<ExplainFact> Explain(LineExplainContext context) => throw Failure;
}

public sealed class FaultyExplainerModule : IModule
{
    public string Name => "faulty";

    public void Register(IModuleBuilder builder) => builder.Explain(new ThrowingLineExplainer());
}

/// <summary>
/// A clock for <see cref="InMemoryKernel"/>: returns <see cref="Now"/>, then advances it by
/// <see cref="Tick"/>. With a zero tick a test sets the commit time of each plan; with a non-zero
/// tick every read of the clock gives a new time, which exposes a kernel that stamps steps separately.
/// </summary>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public TimeSpan Tick { get; set; } = TimeSpan.Zero;

    public override DateTimeOffset GetUtcNow()
    {
        var now = Now;
        Now += Tick;
        return now;
    }
}
