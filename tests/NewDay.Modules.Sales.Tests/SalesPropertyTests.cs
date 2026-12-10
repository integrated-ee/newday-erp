using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// The CLAUDE.md invariants for sales, over random invoices and credit memos (CsCheck, in memory):
/// every entry balances and replay rebuilds identical state (checked by <see cref="KernelProperties.Check"/>),
/// the receivable line is the invoice's total in the base currency, each customer's receivables balance is
/// the total of its uncredited invoices, every credit memo is its invoice's entry negated line by line,
/// and invoice and credit memo numbers have no gaps.
/// </summary>
public sealed class SalesPropertyTests
{
    private static readonly Guid[] Customers = [CustomerC, CustomerD];

    private static readonly string[] Categories =
    [
        EstonianTaxCategories.Standard,
        EstonianTaxCategories.Accommodation,
        EstonianTaxCategories.Reduced9,
        EstonianTaxCategories.Zero,
        EstonianTaxCategories.Exempt,
    ];

    private static readonly string[] ProductGroups = [EstonianPostingGroups.Services, EstonianPostingGroups.Goods];

    private static readonly string?[] Currencies = [null, Eur, Usd];

    /// <summary>A line: quantity above 0 with up to 3 decimals, price with up to 4 decimals from <paramref name="minPrice"/> ten-thousandths.</summary>
    private static Gen<SalesLine> LineGen(int minPrice) =>
        Gen.Select(Gen.Int[1, 100_000], Gen.Int[minPrice, 10_000_000], Gen.OneOf(ProductGroups), Gen.OneOf(Categories), (q, p, group, category) =>
            new SalesLine("Line", q / 1000m, p / 10000m, group, category));

    /// <summary>1–5 lines, the first with a price that is not zero.</summary>
    private static readonly Gen<SalesLine[]> Lines =
        Gen.Select(LineGen(1), LineGen(0).Array[0, 4], (first, rest) => (SalesLine[])[first, .. rest]);

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Gen.Int[1, 30], Lines, Gen.OneOf(Currencies), (id, customer, day, lines, currency) =>
            (Command)new PostSalesInvoice(id, customer, new DateOnly(2026, 11, day), lines, Currency: currency));

    private static readonly Gen<Command> CreditMemoGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 8], Gen.Int[1, 30], (id, invoice, day) =>
            (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{invoice}"), new DateOnly(2026, 11, day)));

    private static readonly Gen<Command> Commands = Gen.OneOf(InvoiceGen, InvoiceGen, CreditMemoGen);

    /// <summary>Company EE with the pack, customers C (DOMESTIC) and D (FOREIGN), USD at 0.92 from 1 Jan and 0.9137 from 15 Nov.</summary>
    private static InMemoryKernel NewSalesKernel() => NewKernel(
        null,
        NewCustomer(),
        NewCustomer(CustomerD, EstonianPostingGroups.Foreign, 30, "Beta AS"),
        CreateUsd(),
        UsdRate(new DateOnly(2026, 1, 1), 0.92m),
        UsdRate(new DateOnly(2026, 11, 15), 0.9137m));

    [Fact]
    public void Random_invoices_and_credit_memos_keep_the_sales_ledger_invariants() =>
        KernelProperties.Check(NewSalesKernel, Commands, Invariants, iterations: 60, maxLength: 12);

    private static void Invariants(InMemoryKernel kernel)
    {
        var invoices = States<SalesInvoiceState>(kernel, SalesStreams.InvoiceCategory).Select(s => s.Invoice).ToArray();
        var credited = States<SalesInvoiceState>(kernel, SalesStreams.InvoiceCategory).Where(s => s.CreditMemoNo is not null).ToArray();
        var creditMemos = States<SalesCreditMemoState>(kernel, SalesStreams.CreditMemoCategory).Select(s => s.CreditMemo).ToArray();

        foreach (var invoice in invoices)
        {
            // The receivable is the first line, names the customer and is the invoice's total in EUR.
            var receivable = Entry(kernel, invoice.No).Entry.Lines[0];
            Assert.Equal(invoice.ReceivablesAccount, receivable.Account);
            Assert.Equal(invoice.TotalAccounting, receivable.Amount.Amount);
            Assert.Equal(SalesStreams.Party(invoice.CustomerId), receivable.Party);
            Assert.Equal(invoice.Net + invoice.Tax, invoice.Total);
            Assert.Equal(invoice.Net, invoice.Lines.Sum(l => l.Amount));
        }

        foreach (var customer in Customers)
        {
            // A customer's balance on 1200 is what its uncredited invoices still claim.
            var balance = kernel.Journal
                .SelectMany(e => e.Entry.Lines)
                .Where(l => l.Account == EstonianAccounts.Receivables && l.Party == SalesStreams.Party(customer))
                .Sum(l => l.Amount.Amount);
            var open = States<SalesInvoiceState>(kernel, SalesStreams.InvoiceCategory)
                .Where(s => s.CreditMemoNo is null && s.Invoice.CustomerId == customer)
                .Sum(s => s.Invoice.TotalAccounting);
            Assert.Equal(open, balance);
        }

        Assert.Equal(credited.Length, creditMemos.Length);
        foreach (var creditMemo in creditMemos)
        {
            // A credit memo is its invoice's entry negated line by line, at the invoice's rates.
            Assert.Equal(creditMemo.No, kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, creditMemo.InvoiceNo!))?.CreditMemoNo);
            var invoice = Entry(kernel, creditMemo.InvoiceNo!).Entry.Lines;
            var reversal = Entry(kernel, creditMemo.No).Entry.Lines;
            Assert.Equal(invoice.Count, reversal.Count);
            for (var i = 0; i < invoice.Count; i++)
            {
                Assert.Equal(invoice[i].Account, reversal[i].Account);
                Assert.Equal(-invoice[i].Amount.Amount, reversal[i].Amount.Amount);
                Assert.Equal(invoice[i].Party, reversal[i].Party);
            }
        }

        AssertGapless(kernel, "SI-", SalesNumberSeries.Invoice, invoices.Length);
        AssertGapless(kernel, "SC-", SalesNumberSeries.CreditMemo, creditMemos.Length);
    }

    private static void AssertGapless(InMemoryKernel kernel, string prefix, string series, int documents)
    {
        var numbers = kernel.Journal
            .Select(e => e.Entry.DocumentNo)
            .Where(n => n is not null && n.StartsWith(prefix, StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(Enumerable.Range(1, documents).Select(i => FormattableString.Invariant($"{prefix}{i}")).ToArray(), numbers);
        Assert.Equal((long)documents, kernel.LastSequence(Company, series));
    }

    private static TState[] States<TState>(InMemoryKernel kernel, string category)
        where TState : class =>
        [.. kernel.Streams().Where(s => s.Key.Category == category).Select(s => Assert.IsType<TState>(s.Value.State))];
}
