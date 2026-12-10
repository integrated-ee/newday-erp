using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> E14 (#241), property-tested with CsCheck over random sequences of
/// sales invoices (random product groups, tax categories and departments, EUR and USD), credit memos, purchase invoices, payments
/// received and made, applications, unapplications and reversals: every line of every entry has at least one fact,
/// every fact has a source, and on an EUR document's revenue or expense line the cited source-line amounts sum to the
/// line. <see cref="KernelProperties.Check"/> also proves simulate equals execute, balance and replay for every sequence.
/// </summary>
public sealed class ExplainCoveragePropertyTests
{
    private static readonly Guid[] Customers = [CustomerC, CustomerD];
    private static readonly string?[] Currencies = [null, Usd];
    private static readonly string[] Invoices = ["SI-1", "SI-2", "SI-3", "SI-4"];
    private static readonly string[] Bills = ["PI-1", "PI-2"];
    private static readonly string[] Payments = ["PR-1", "PR-2", "PR-3", "PM-1", "PM-2"];
    private static readonly Guid[] SettlementIds = [.. Enumerable.Range(1, 8).Select(i => new Guid($"e4910000-0000-4000-8000-{i:D12}"))];
    private static readonly string[] ProductGroups = [EstonianPostingGroups.Services, EstonianPostingGroups.Goods];
    private static readonly string[] TaxCategories = [EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Zero];
    private const string Department = "DEPT";
    private static readonly string[] Departments = ["SALES", "ADMIN"];

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => new DateOnly(2026, 11, d));

    private static readonly Gen<decimal> Cents = Gen.Int[1, 60_000].Select(c => c / 100m);

    /// <summary>No dimensions, or a department: lines of one product group with different departments post to one revenue account in several lines (review of #272).</summary>
    private static readonly Gen<IReadOnlyList<DimensionValueRef>?> DimensionsGen =
        Gen.Int[0, Departments.Length].Select(i => i == Departments.Length ? null : (IReadOnlyList<DimensionValueRef>?)[new DimensionValueRef(Department, Departments[i])]);

    private static readonly Gen<SalesLine> SalesLineGen =
        Gen.Select(Gen.Int[1, 5], Cents, Gen.OneOf(ProductGroups), Gen.OneOf(TaxCategories), DimensionsGen, (qty, price, group, tax, dimensions) =>
            new SalesLine("Line", qty, price, group, tax, dimensions));

    private static Gen<PaymentApplication[]> Applications(string[] items) =>
        Gen.OneOf(items).Select(no => new PaymentApplication(no)).Array[0, 2];

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Day(1, 15), SalesLineGen.Array[1, 4], Gen.OneOf(Currencies), (id, customer, day, lines, currency) =>
            (Command)new PostSalesInvoice(id, customer, day, lines, Currency: currency));

    private static readonly Gen<Command> CreditMemoGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Invoices), Day(16, 30), (id, invoice, day) => (Command)new PostSalesCreditMemo(id, invoice, day));

    private static readonly Gen<Command> BillGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Bills), Day(1, 15), Cents, Gen.OneOf(Currencies), (id, no, day, amount, currency) =>
            PurchasesGiven.Invoice(no, VendorV, amount, day, currency, commandId: id));

    private static readonly Gen<Command> ReceiveGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Customers), Day(1, 30), Cents, Gen.OneOf(Currencies), Applications(Invoices), (id, customer, day, amount, currency, apps) =>
            (Command)new RecordReceivedPayment(id, customer, day, Bank, amount, currency, null, apps.Length == 0 ? null : apps));

    private static readonly Gen<Command> PayGen =
        Gen.Select(Gen.OneOf(SettlementIds), Day(1, 30), Cents, Gen.OneOf(Currencies), Applications(Bills), (id, day, amount, currency, apps) =>
            (Command)new RecordMadePayment(id, VendorV, day, Bank, amount, currency, null, apps.Length == 0 ? null : apps));

    private static readonly Gen<Command> UnapplyGen =
        Gen.Select(Gen.Guid, Gen.OneOf(SettlementIds), Day(1, 30), (id, settlement, day) => (Command)new UnapplySettlement(id, settlement, day));

    private static readonly Gen<Command> ReverseGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Payments), Day(1, 30), (id, payment, day) => (Command)new ReversePayment(id, payment, day));

    private static readonly Gen<Command> Commands = Gen.OneOf(
        InvoiceGen, InvoiceGen, InvoiceGen, CreditMemoGen, BillGen, ReceiveGen, ReceiveGen, PayGen, UnapplyGen, ReverseGen);

    private static InMemoryKernel NewCoverageKernel() => NewKernel(
        NewCustomer(),
        NewCustomer(CustomerD, CustomerDName),
        NewVendor(),
        CreateUsd(),
        UsdRate(Nov1, 0.92m),
        UsdRate(new DateOnly(2026, 11, 15), 0.9137m),
        UsdRate(new DateOnly(2026, 11, 25), 0.95m),
        new CreateDimension(Guid.NewGuid(), Department, "Department"),
        new CreateDimensionValue(Guid.NewGuid(), Department, Departments[0], "Sales"),
        new CreateDimensionValue(Guid.NewGuid(), Department, Departments[1], "Administration"));

    [Fact]
    public void E14_every_line_of_every_posting_is_explained_with_sourced_facts() =>
        KernelProperties.Check(NewCoverageKernel, Commands, EveryLineExplained, iterations: 40, maxLength: 12);

    private static void EveryLineExplained(InMemoryKernel kernel)
    {
        var explainer = kernel.Explainer();
        foreach (var posted in kernel.Journal)
        {
            var explanation = explainer.ExplainAsync(TestContexts.Default, new ExplainRequest(new EntryTarget(posted.Sequence)), CancellationToken.None).GetAwaiter().GetResult();
            Assert.NotNull(explanation);
            var entry = Assert.Single(explanation.Entries);
            foreach (var line in entry.Lines)
            {
                var where = $"{entry.Command.CommandName} {posted.Entry.DocumentNo} line {line.Index} ({line.Line.Account})";
                Assert.True(line.Facts.Count > 0, $"{where} explains nothing.");
                Assert.All(line.Facts, f => Assert.True(f.Source is not null, $"{where}: fact {f.Code} has no source."));

                var sourceLines = line.Facts.Where(f => f.Code == PostingLineFacts.SourceLine).ToArray();
                var isEurDocument = !line.Facts.Any(f => f.Code == PostingLineFacts.Currency);
                if (sourceLines.Length > 0 && isEurDocument)
                {
                    var cited = sourceLines.Sum(f => decimal.Parse(f.Value, NumberStyles.Number, CultureInfo.InvariantCulture));
                    Assert.True(Math.Abs(line.Line.Amount.Amount) == cited, $"{where}: source lines sum to {cited}, the line is {line.Line.Amount.Amount}.");
                }
            }

            // A revenue line of a sales document cites the setup row of every product group posted into it.
            if (entry.Command.CommandName is "sales.post-invoice" or "sales.post-credit-memo")
            {
                var revenue = entry.Lines.Where(l => l.Line.Account == EstonianAccounts.Revenue).ToArray();
                Assert.All(revenue, l => Assert.Contains(l.Facts, f => f.Code == PostingLineFacts.Setup));
            }
        }
    }
}
