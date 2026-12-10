using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec Y70–Y72: an invoice's open amount explains to its settlements (the open item lists them, and its history
/// names each command, actor and time); an exchange-difference line explains to the settlement and its items;
/// a customer's balance explains to the invoice and payment entries.
/// </summary>
public sealed class PaymentExplainTests
{
    private static readonly CommandContext User = TestContexts.Default;
    private static readonly CommandContext Agent = TestContexts.AgentForUser;

    [Fact]
    public async Task Y70_SI_1s_open_amount_explains_to_the_two_payments_that_settled_it_with_who_applied_them()
    {
        // [SCENARIO] Y70: 434.00 - 200.00 (PR-1, recorded and applied by an agent for the user on 10 Nov) - 234.00
        // (PR-2, recorded unapplied and applied by the user on 12 Nov) = 0.00.
        var kernel = NewKernel(NewCustomer());
        var invoice = V1Invoice();
        var byAgent = ReceiveFor(200.00m, Apply("SI-1"));
        var apply = ApplyPaymentTo("PR-2", Nov12, Apply("SI-1"));
        Run(kernel, User, invoice);
        Run(kernel, Agent, byAgent);
        Run(kernel, User, Receive(234.00m));
        Run(kernel, User, apply);

        var item = Item(kernel, "SI-1");
        Assert.Equal((434.00m, 0m), (item.Item.Amount, item.Remaining));
        Assert.Equal(
            Json(new[]
            {
                new ItemSettlement(byAgent.CommandId, Nov10, 200.00m, 200.00m, ["PR-1"], null),
                new ItemSettlement(apply.CommandId, Nov12, 234.00m, 234.00m, ["PR-2"], null),
            }),
            Json(item.Settlements));
        Assert.Equal(item.Item.Amount - item.Settlements.Where(s => s.UnappliedOn is null).Sum(s => s.Amount), item.Remaining);

        var history = await kernel.Explainer().GetHistoryAsync(User, new HistoryRequest(PaymentStreams.OpenItem(Company, "SI-1")), Ct);

        Assert.Equal(
            new[] { "sales.post-invoice", "payment.record-received", "settlement.apply-payment" },
            history.Changes.Select(c => c.CommandName).ToArray());
        Assert.Equal(new[] { invoice.CommandId, byAgent.CommandId, apply.CommandId }, history.Changes.Select(c => c.CommandId).ToArray());
        Assert.Equal(new[] { User.Actor, Agent.Actor, User.Actor }, history.Changes.Select(c => c.Actor).ToArray());
        Assert.Equal(new[] { null, User.Actor, null }, history.Changes.Select(c => c.OnBehalfOf).ToArray());
        Assert.Equal(new[] { "payments.item-opened" }, history.Changes[0].Events);
        Assert.Equal(new[] { "payments.item-settled" }, history.Changes[1].Events);
        Assert.Contains(history.Changes[2].Fields, f => f.Field == "remaining" && f.Before == "234" && f.After == "0");
    }

    [Fact]
    public async Task Y70_an_unapplied_settlement_shows_in_the_history_and_gives_the_amount_back()
    {
        var kernel = NewKernel(NewCustomer(), V1Invoice());
        var record = ReceiveFor(434.00m, Apply("SI-1"));
        Run(kernel, record);
        Run(kernel, Unapply(record.CommandId, Nov12));

        var history = await kernel.Explainer().GetHistoryAsync(User, new HistoryRequest(PaymentStreams.OpenItem(Company, "SI-1")), Ct);

        Assert.Equal(new[] { "sales.post-invoice", "payment.record-received", "settlement.unapply" }, history.Changes.Select(c => c.CommandName).ToArray());
        Assert.Contains(history.Changes[2].Fields, f => f.Field == "remaining" && f.Before == "0" && f.After == "434");
        Assert.Equal(Nov12, Assert.Single(Item(kernel, "SI-1").Settlements).UnappliedOn);
    }

    [Fact]
    public async Task Y71_the_realised_gain_line_explains_to_its_settlement_and_both_items_in_both_currencies()
    {
        // [SCENARIO] Y71: the facts a person or an agent needs to check 3.72: which settlement, each item's part in
        // USD and EUR, and the difference.
        var kernel = NewKernel(NewCustomer(), CreateUsd(), UsdRate(Nov1, 0.92m), UsdRate(Nov20, 0.95m), Invoice124(currency: Usd));
        var record = Receive(124.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]);
        Run(kernel, record);
        var exchange = Assert.Single(Entries(kernel, "PR-1"), e => e.Entry.Lines.Any(l => l.Account == Gains));
        var gainLine = exchange.Entry.Lines.ToList().FindIndex(l => l.Account == Gains);

        var explanation = await kernel.Explainer().ExplainAsync(User, new ExplainRequest(new JournalLineTarget(exchange.Sequence, gainLine)), Ct);

        Assert.NotNull(explanation);
        Assert.Equal(-3.72m, explanation.Amount);
        var line = Assert.Single(Assert.Single(explanation.Entries).Lines);
        Assert.Equal("payment.record-received", Assert.Single(explanation.Entries).Command.CommandName);
        var id = Assert.Single(line.Facts, f => f.Code == SettlementFacts.Id);
        Assert.Equal(record.CommandId.ToString("D"), id.Value);
        Assert.Equal(PaymentStreams.Settlement(Company, record.CommandId), id.Source);
        var items = line.Facts.Where(f => f.Code == SettlementFacts.Item).ToArray();
        Assert.Equal(new[] { "PR-1: -124.00 USD, -117.80 EUR", "SI-1: 124.00 USD, 114.08 EUR" }, items.Select(f => f.Value).ToArray());
        Assert.Equal(new StreamId?[] { PaymentStreams.OpenItem(Company, "PR-1"), PaymentStreams.OpenItem(Company, "SI-1") }, items.Select(f => f.Source).ToArray());
        Assert.Equal("3.72", Assert.Single(line.Facts, f => f.Code == SettlementFacts.Realized).Value);
        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label), $"Fact {f.Code} needs a label."));
    }

    [Fact]
    public async Task Y71_lines_of_other_entries_get_no_settlement_facts()
    {
        var kernel = NewKernel(NewCustomer(), V1Invoice(), ReceiveFor(434.00m, Apply("SI-1")));

        var explanation = await kernel.Explainer().ExplainAsync(User, new ExplainRequest(new DocumentTarget("PR-1")), Ct);

        Assert.NotNull(explanation);
        Assert.All(explanation.Entries.SelectMany(e => e.Lines), l => Assert.DoesNotContain(l.Facts, f => f.Code.StartsWith("settlement.", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Y72_the_customers_receivables_balance_after_payment_is_zero_from_the_invoice_and_the_payment()
    {
        // [SCENARIO] Y72: explain keeps working across modules: the payment's receivables line names the customer.
        var kernel = NewKernel(NewCustomer(), V1Invoice());
        var record = ReceiveFor(434.00m, Apply("SI-1"));
        Run(kernel, Agent, record);

        var explanation = await kernel.Explainer().ExplainAsync(User, new ExplainRequest(new BalanceTarget(Receivables, C)), Ct);

        Assert.NotNull(explanation);
        Assert.Equal(0m, explanation.Amount);
        Assert.Equal(new[] { "SI-1", "PR-1" }, explanation.Entries.Select(e => e.DocumentNo).ToArray());
        Assert.Equal(new[] { 434.00m, -434.00m }, explanation.Entries.Select(e => e.Amount).ToArray());
        var payment = explanation.Entries[1].Command;
        Assert.Equal(("payment.record-received", record.CommandId), (payment.CommandName, payment.CommandId));
        Assert.Equal((Agent.Actor, User.Actor), (payment.Actor, payment.OnBehalfOf));
    }
}
