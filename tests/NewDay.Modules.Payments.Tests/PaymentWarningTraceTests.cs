using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> CW48 (and the shipped-warnings rule of section 8 for
/// <c>payment.bank-rate-deviates</c>): a received payment whose bank amount implies a rate far from the table commits
/// with the warning; its audit record stores it, a retry returns it, and explaining the bank line shows it on the
/// command's trace. Rates as the kernel quotes them (account currency per unit, see the spec's errata): USD 1.0832 on
/// 5 Nov, 100.00 USD credited as 125.00 EUR implies 1.25.
/// </summary>
public sealed class PaymentWarningTraceTests
{
    private const string BankRateDeviates = "payment.bank-rate-deviates";

    private static InMemoryKernel Kernel() => NewKernel(NewCustomer(), CreateUsd(), UsdRate(Nov1, 1.0832m));

    private static RecordReceivedPayment Payment(Guid? commandId = null) =>
        new(commandId ?? Id(), CustomerC, Nov5, Bank, 100.00m, Usd, null, null, null, 125.00m);

    private static void AssertDeviates(TypedError warning)
    {
        Assert.Equal((BankRateDeviates, "bankAmount", "bank-amount-near-rate"), (warning.Code, warning.Field, warning.Rule));
        Assert.Equal(1.25m, decimal.Parse(warning.Args!["rate"], NumberStyles.Number, CultureInfo.InvariantCulture));
        Assert.Equal(1.0832m, decimal.Parse(warning.Args["tableRate"], NumberStyles.Number, CultureInfo.InvariantCulture));
        Assert.Equal(new[] { "rate", "tableRate" }, warning.Args.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Null(ShippedWarnings.Violation(warning, ShippedWarnings.All));
    }

    [Fact]
    public async Task CW48_the_bank_line_explains_to_a_command_trace_carrying_the_rate_warning()
    {
        // [SCENARIO] CW48
        var kernel = Kernel();
        var payment = Payment();

        var result = Run(kernel, payment);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        AssertDeviates(Assert.Single(result.Warnings));
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == payment.CommandId);
        Assert.Equal(Json(result.Warnings), Json(audit.Warnings));

        var posted = Assert.Single(Entries(kernel, "PR-1"), e => e.Entry.Lines.Any(l => l.Account == Bank));
        var bankLine = posted.Entry.Lines.ToList().FindIndex(l => l.Account == Bank);
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(posted.Sequence, bankLine)), Ct);

        Assert.NotNull(explanation);
        var trace = Assert.Single(explanation.Entries).Command;
        Assert.Equal("payment.record-received", trace.CommandName);
        Assert.Equal(Json(result.Warnings), Json(trace.Warnings));
    }

    [Fact]
    public void CW48_a_retry_of_the_payment_returns_the_stored_rate_warning()
    {
        // [SCENARIO] CW3 on a shipped warning: the duplicate returns what was stored, nothing is posted twice.
        var kernel = Kernel();
        var payment = Payment();
        var first = Run(kernel, payment);
        var journal = kernel.Journal.Count;

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(payment));

        Assert.True(again.Duplicate);
        Assert.Equal(Json(first.Warnings), Json(again.Warnings));
        AssertDeviates(Assert.Single(again.Warnings));
        Assert.Equal(journal, kernel.Journal.Count);
    }

    [Fact]
    public async Task A_payment_without_a_warning_explains_to_a_trace_with_an_empty_warnings_list()
    {
        // [SCENARIO] CW47's other half on payments: 108.32 EUR for 100.00 USD is the table rate, so no warning.
        var kernel = Kernel();
        var payment = new RecordReceivedPayment(Id(), CustomerC, Nov5, Bank, 100.00m, Usd, null, null, null, 108.32m);
        var result = Run(kernel, payment);
        Assert.True(result.Committed, Json(result.Errors));
        Assert.Empty(result.Warnings);

        var posted = Assert.Single(Entries(kernel, "PR-1"), e => e.Entry.Lines.Any(l => l.Account == Bank));
        var bankLine = posted.Entry.Lines.ToList().FindIndex(l => l.Account == Bank);
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(posted.Sequence, bankLine)), Ct);

        var trace = Assert.Single(explanation!.Entries).Command;
        Assert.NotNull(trace.Warnings);
        Assert.Empty(trace.Warnings);
    }
}
