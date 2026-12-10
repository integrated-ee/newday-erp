using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>Asks the tax engine for one line with every member of <see cref="TaxLineRequest"/> given, incl. the posting date and the credit-memo flag.</summary>
[ContractName("testreport.calculate")]
public sealed record CalculateReportedTax(Guid CommandId, TaxDirection Direction, string Category, decimal Base, TaxPointFacts Facts, bool CreditMemo) : Command(CommandId);

[ContractName("testreport.calculated")]
public sealed record ReportedTaxCalculated(TaxCalculation Calculation) : Event;

public sealed record ReportedTaxState(int Count);

/// <summary>Calls <see cref="TaxEngine.Calculate"/> the way a posting handler does after spec slice-3/tax-returns.</summary>
public sealed class ReportedTaxModule : IModule
{
    public string Name => "testreport";

    public void Register(IModuleBuilder builder) => builder
        .Event<ReportedTaxCalculated>()
        .Projection<ReportedTaxState>("testreport.doc", (s, _) => new ReportedTaxState((s?.Count ?? 0) + 1))
        .Handle<CalculateReportedTax>((c, reads) =>
        {
            var result = TaxEngine.Calculate(new TaxLineRequest(reads.Context.Company, c.Category, c.Direction, c.Base, TestData.Eur, c.Facts, "lines[0].taxCategory", CreditMemo: c.CreditMemo), reads);
            return result.Succeeded
                ? Decision.Emit(StreamId.For("testreport.doc", c.CommandId), new ReportedTaxCalculated(result.Calculation!))
                : Decision.Refuse(result.Errors);
        });
}

/// <summary>
/// A localization-style reporting-date provider: a purchase line that is not a credit memo's and has a posting date
/// is reported on its posting date (the shape of the Estonian late-purchase rule, without the filed-period check).
/// </summary>
public sealed class PostingDateReportingModule : IModule
{
    public string Name => "testreport.posting-date";

    public void Register(IModuleBuilder builder) => builder.Provide(TaxSlots.ReportingDate, new ToPostingDate());

    private sealed class ToPostingDate : IChainedProvider<TaxReportingDateRequest, DateOnly>
    {
        public DateOnly Provide(TaxReportingDateRequest request, DateOnly previous, IReadContext reads) =>
            request.Direction == TaxDirection.Purchase && !request.CreditMemo && request.Facts.PostingDate is { } posted ? posted : previous;
    }
}

/// <summary>
/// Spec slice-3/tax-returns K32: the finance tax engine asks the new slot <see cref="TaxSlots.ReportingDate"/> for the
/// date that decides a line's period, after the tax point and the rate: the rate stays the tax point's. Without a
/// provider nothing changes.
/// </summary>
public sealed class TaxReportingDateTests
{
    private static readonly DateOnly From2024 = new(2024, 1, 1);

    private static readonly DateOnly RaisedOn = new(2026, 11, 1);

    // STD2: 20% from 2024, 25% from 1 Nov 2026, tax point by supply date, payable 2400, deductible 1400.
    private static Scenario With(params IModule[] more) => WithCompany([new ReportedTaxModule(), .. more])
        .GivenExecuted(
            NewAccount("1400"),
            NewAccount("2400", AccountCategory.Liability),
            new CreateTaxCategory(Id(), "STD2", "Standard", TaxTreatment.Normal, [new TaxRate(From2024, 20m), new TaxRate(RaisedOn, 25m)], new TaxPointRule(TaxPointBasis.SupplyDate), "2400", "1400"));

    private static readonly TaxPointFacts LateInvoice = new(new DateOnly(2026, 10, 25), new DateOnly(2026, 10, 25), PostingDate: new DateOnly(2026, 11, 10));

    private static TaxCalculation Calculated(ScenarioResult result) =>
        Assert.IsType<ReportedTaxCalculated>(Assert.Single(result.Executed.Events).Event).Calculation;

    [Fact]
    public void K32_the_reporting_date_moves_the_tax_date_and_the_rate_stays_the_tax_points()
    {
        // [SCENARIO] K32: tax point 25 Oct (20%), posting date 10 Nov (25% from 1 Nov): reported on 10 Nov at 20%.
        var calculation = Calculated(With(new PostingDateReportingModule()).When(new CalculateReportedTax(Id(), TaxDirection.Purchase, "STD2", 100.00m, LateInvoice, false)));

        Assert.Equal((new DateOnly(2026, 11, 10), 20m, From2024, 20.00m), (calculation.TaxDate, calculation.Rate, calculation.RateValidFrom, calculation.TaxAmount));
    }

    [Fact]
    public void K32_a_credit_memo_line_is_asked_with_its_flag()
    {
        // The provider leaves credit memo lines alone, which is only observable if the engine passes the flag through.
        var calculation = Calculated(With(new PostingDateReportingModule()).When(new CalculateReportedTax(Id(), TaxDirection.Purchase, "STD2", 100.00m, LateInvoice, true)));

        Assert.Equal((new DateOnly(2026, 10, 25), 20m), (calculation.TaxDate, calculation.Rate));
    }

    [Fact]
    public void K32_without_a_provider_the_tax_date_is_the_tax_point()
    {
        var calculation = Calculated(With().When(new CalculateReportedTax(Id(), TaxDirection.Purchase, "STD2", 100.00m, LateInvoice, false)));

        Assert.Equal((new DateOnly(2026, 10, 25), 20m), (calculation.TaxDate, calculation.Rate));
    }

    [Fact]
    public void The_slots_start_from_the_tax_point_and_from_no_party_treatment()
    {
        var request = new TaxReportingDateRequest(TestContexts.Default.Company, "STD2", TaxDirection.Sales, new DateOnly(2026, 10, 25), LateInvoice, false);

        Assert.Equal(new DateOnly(2026, 10, 25), TaxSlots.ReportingDate.Initial(request));
        Assert.Equal(("finance.tax-reporting-date", SlotMode.Chained), (TaxSlots.ReportingDate.Name, TaxSlots.ReportingDate.Mode));
        Assert.Null(TaxSlots.PartyTreatment.Initial(new PartyTreatmentRequest(TestContexts.Default.Company, "EE", "IE6388047V", null)));
        Assert.Equal(("finance.party-vat-treatment", SlotMode.Chained), (TaxSlots.PartyTreatment.Name, TaxSlots.PartyTreatment.Mode));
    }
}
