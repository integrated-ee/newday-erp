using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// A stand-in for the sales module: posts a sales invoice the way the slice's posting rule will,
/// using only the finance lookups (receivables, sales account, tax engine). One tax category for all lines.
/// </summary>
[ContractName("testinvoice.post")]
public sealed record PostTestInvoice(
    Guid CommandId,
    string CustomerGroup,
    string ProductGroup,
    string TaxCategory,
    DateOnly Date,
    IReadOnlyList<decimal> Lines) : Command(CommandId);

[ContractName("testinvoice.posted")]
public sealed record TestInvoicePosted(IReadOnlyList<decimal> TaxAmounts) : Event;

public sealed record TestInvoiceState(IReadOnlyList<decimal> TaxAmounts);

public sealed class TestInvoiceModule : IModule
{
    public const string DocCategory = "testinvoice.doc";

    public string Name => "testinvoice";

    public void Register(IModuleBuilder builder) => builder
        .Event<TestInvoicePosted>()
        .Projection<TestInvoiceState>(DocCategory, (state, e) => e is TestInvoicePosted p ? new TestInvoiceState(p.TaxAmounts) : state)
        .Handle<PostTestInvoice>(Post);

    private static Decision Post(PostTestInvoice c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var currency = (reads.Get<CompanyState>(FinanceStreams.Company(company))
            ?? throw new InvalidOperationException("The test invoice needs the company.")).AccountingCurrency();
        var receivables = PostingSetup.ReceivablesAccount(company, c.CustomerGroup, "customerGroup", reads);
        var sales = PostingSetup.SalesAccount(company, c.CustomerGroup, c.ProductGroup, "productGroup", reads);
        var taxes = c.Lines
            .Select((amount, i) => TaxEngine.Calculate(
                new TaxLineRequest(company, c.TaxCategory, TaxDirection.Sales, amount, currency, new TaxPointFacts(c.Date, c.Date), FormattableString.Invariant($"lines[{i}].taxCategory")),
                reads))
            .ToArray();
        var errors = new[] { receivables.Error, sales.Error }.OfType<TypedError>().Concat(taxes.SelectMany(t => t.Errors)).ToArray();
        if (errors.Length > 0)
        {
            return Decision.Refuse(errors);
        }

        var calculations = taxes.Select(t => t.Calculation!).ToArray();
        var entry = new JournalEntryBuilder(c.Date, currency)
            .Debit(receivables.Account!, c.Lines.Sum() + calculations.Sum(t => t.ChargedAmount));
        for (var i = 0; i < c.Lines.Count; i++)
        {
            entry.Credit(sales.Account!, c.Lines[i]);
            foreach (var posting in calculations[i].Postings)
            {
                entry.Line(new JournalLine(posting.Account, new Money(posting.Amount, currency), Dimensions.None));
            }
        }

        return Decision
            .Emit(StreamId.For(DocCategory, c.CommandId), new TestInvoicePosted(calculations.Select(t => t.TaxAmount).ToArray()))
            .AndPost(entry.Build());
    }
}
