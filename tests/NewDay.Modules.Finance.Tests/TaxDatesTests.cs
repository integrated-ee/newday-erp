using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>TaxDates.Determine: the country-neutral tax point rules. Pure, no kernel.</summary>
public sealed class TaxDatesTests
{
    private static DateOnly? Opt(string? iso) => iso is null ? null : Day(iso);

    private static DateOnly Determine(TaxPointBasis basis, string document, string? supply = null, string? payment = null, string? billingEnd = null, int? day = null) =>
        TaxDates.Determine(new TaxPointRule(basis, day), new TaxPointFacts(Day(document), Opt(supply), Opt(payment), Opt(billingEnd)));

    [Fact]
    public void The_document_date_rule_ignores_every_other_date() =>
        Assert.Equal(Day("2026-11-12"), Determine(TaxPointBasis.DocumentDate, "2026-11-12", supply: "2026-11-10", payment: "2026-11-02", billingEnd: "2026-10-31"));

    [Theory]
    [InlineData("2026-11-10", "2026-11-10")]
    [InlineData(null, "2026-11-12")]
    public void The_supply_date_rule_falls_back_to_the_document_date(string? supply, string expected) =>
        Assert.Equal(Day(expected), Determine(TaxPointBasis.SupplyDate, "2026-11-12", supply: supply));

    [Theory]
    [InlineData("2026-11-10", "2026-11-02", "2026-11-02")] // prepayment before the supply: payment decides
    [InlineData("2026-11-10", null, "2026-11-10")] // no payment yet: the supply decides
    [InlineData(null, "2026-11-20", "2026-11-12")] // no supply date: the document date stands in for it
    [InlineData("2026-11-10", "2026-11-25", "2026-11-10")] // paid after the supply: the supply decides
    [InlineData(null, null, "2026-11-12")]
    public void The_earliest_of_supply_and_payment_rule_takes_the_earlier_known_date(string? supply, string? payment, string expected) =>
        Assert.Equal(Day(expected), Determine(TaxPointBasis.EarliestOfSupplyAndPayment, "2026-11-12", supply: supply, payment: payment));

    [Theory]
    [InlineData("2026-10-31", "2026-10-15", "2026-10-31")]
    [InlineData(null, "2026-10-15", "2026-10-15")]
    [InlineData(null, null, "2026-11-12")]
    public void The_billing_period_end_rule_falls_back_to_supply_then_document_date(string? billingEnd, string? supply, string expected) =>
        Assert.Equal(Day(expected), Determine(TaxPointBasis.BillingPeriodEnd, "2026-11-12", supply: supply, billingEnd: billingEnd));

    [Theory]
    [InlineData("2026-12-03", "2026-12-03")]
    [InlineData(null, "2026-11-12")]
    public void The_payment_date_rule_falls_back_to_the_document_date_while_unpaid(string? payment, string expected) =>
        Assert.Equal(Day(expected), Determine(TaxPointBasis.PaymentDate, "2026-11-12", supply: "2026-11-01", payment: payment));

    [Theory]
    [InlineData("2026-03-10", "2026-04-20", "2026-04-15")] // invoiced late: the 15th of the following month
    [InlineData("2026-03-10", "2026-03-31", "2026-03-31")] // invoiced before the 15th of next month: the invoice date
    [InlineData("2026-12-05", "2027-01-30", "2027-01-15")] // across the year end
    [InlineData(null, "2026-03-10", "2026-03-10")] // no supply date: the following month is after the document date
    public void The_day_of_following_month_rule_takes_that_day_or_the_earlier_document_date(string? supply, string document, string expected) =>
        Assert.Equal(Day(expected), Determine(TaxPointBasis.DayOfFollowingMonthOrDocumentDate, document, supply: supply, day: 15));
}
