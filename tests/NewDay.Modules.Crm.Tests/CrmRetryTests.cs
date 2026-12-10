using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec R51: idempotent retries (CLAUDE.md "invoice numbers are gapless and unique under concurrency and
/// retries"). A caller that does not know whether its command committed sends it again with the same
/// command id; the kernel returns the stored result. The CRM handlers and hooks must not break that: a
/// retried issue draws no second SQ number, a retried invoice from a quote draws no second SI number and
/// does not trip the quote's own "already invoiced" check, and a retried CRM command adds no event or
/// record version.
/// </summary>
public sealed class CrmRetryTests
{
    private static readonly StreamId Q = CrmStreams.Quote(Company, QuoteQ);
    private static readonly StreamId O = CrmStreams.Opportunity(Company, OpportunityO);

    private static ExecutionResult Retry(InMemoryKernel kernel, Command command) =>
        kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

    [Fact]
    public void R51_a_retried_issue_returns_the_same_number_and_draws_none()
    {
        var issue = Issue();
        var kernel = NewKernel(NewQuote(), issue);

        var again = Retry(kernel, issue);

        Assert.True(again.Committed && again.Duplicate, Json(again.Errors));
        Assert.Equal(new[] { "SQ-1" }, again.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal(1L, kernel.NumberSeries()[CrmNumberSeries.Quote]);
        Assert.Single(EventsOf(kernel, Q).OfType<SalesQuoteIssued>());

        // The next quote still gets the next number: the retry left no gap.
        Run(kernel, NewQuote(QuoteQ2));
        Run(kernel, Issue(QuoteQ2));
        Assert.Equal("SQ-2", State<SalesQuoteState>(kernel, CrmStreams.Quote(Company, QuoteQ2))!.No);
    }

    [Fact]
    public void R51_a_retried_invoice_from_a_quote_is_the_stored_result_not_a_refusal()
    {
        // Without idempotency the retry would meet quote.already-invoiced (R39) or post SI-2.
        var invoice = InvoiceFromQuote();
        var kernel = NewKernel(NewQuote(), Issue(), Accept(Nov5), invoice);

        var again = Retry(kernel, invoice);

        Assert.True(again.Committed && again.Duplicate, Json(again.Errors));
        Assert.Empty(again.Errors);
        Assert.Equal(new[] { "SI-1" }, again.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal(1L, kernel.NumberSeries()[SalesNumberSeries.Invoice]);
        Assert.Single(kernel.Journal);
        Assert.Single(EventsOf(kernel, Q).OfType<SalesQuoteInvoiced>());
        Assert.Equal("SI-1", State<SalesQuoteState>(kernel, Q)!.InvoiceNo);
    }

    [Fact]
    public void R51_an_accept_and_invoice_plan_retried_whole_or_step_by_step_commits_once()
    {
        var accept = Accept(Nov5);
        var invoice = InvoiceFromQuote();
        var plan = new CommandPlan(Id(), [accept, invoice]);
        var kernel = NewKernel(NewQuote(), Issue());
        var first = kernel.Execute(TestContexts.Default, plan);
        Assert.True(first.Committed && !first.Duplicate, Json(first.Errors));

        var wholePlan = kernel.Execute(TestContexts.Default, plan);
        var invoiceAlone = Retry(kernel, invoice);

        Assert.True(wholePlan.Committed && wholePlan.Duplicate, Json(wholePlan.Errors));
        Assert.True(invoiceAlone.Committed && invoiceAlone.Duplicate, Json(invoiceAlone.Errors));
        Assert.Equal(new[] { "SI-1" }, invoiceAlone.Numbers.Select(n => n.Value).ToArray());
        Assert.Single(kernel.Journal);
        Assert.Single(EventsOf(kernel, Q).OfType<SalesQuoteAccepted>());
        Assert.Single(EventsOf(kernel, Q).OfType<SalesQuoteInvoiced>());
    }

    [Fact]
    public void R51_retried_opportunity_and_interaction_commands_add_no_events()
    {
        var create = NewOpportunity();
        var move = new MoveOpportunity(Id(), OpportunityO, "PROPOSAL");
        var interaction = Id();
        var log = new LogInteraction(Id(), interaction, InteractionKind.Call, "Intro call", At("2026-11-05T09:30:00Z"), PersonP, OpportunityO);
        var kernel = NewKernel(NewCompanyContact(), NewPerson(), create, move, log);
        var logBefore = kernel.Log.Count;

        foreach (var command in new Command[] { create, move, log })
        {
            var again = Retry(kernel, command);
            Assert.True(again.Committed && again.Duplicate, $"{ContractNameAttribute.Of(command.GetType())}: {Json(again.Errors)}");
        }

        Assert.Equal(logBefore, kernel.Log.Count);
        Assert.Equal(2, EventsOf(kernel, O).Length);
        Assert.Equal("PROPOSAL", State<OpportunityState>(kernel, O)!.Stage);
        Assert.Single(EventsOf(kernel, CrmStreams.Interaction(Company, interaction)));
    }

    [Fact]
    public void R51_retried_contact_and_pipeline_changes_save_no_new_version()
    {
        var update = new UpdateContact(Id(), ContactK, Phone: Optional.Of("+372 611 1111"));
        var link = new LinkContactParty(Id(), ContactK, CrmPartyKinds.Customer, CustomerC);
        var define = new DefinePipeline(Id(), [new("LEAD", "Lead", 5), new("PROPOSAL", "Proposal", 50)]);
        var kernel = NewKernel(NewCompanyContact(), update, link, define);

        foreach (var command in new Command[] { update, link, define })
        {
            var again = Retry(kernel, command);
            Assert.True(again.Committed && again.Duplicate, $"{ContractNameAttribute.Of(command.GetType())}: {Json(again.Errors)}");
        }

        Assert.Equal(3, Versions(kernel, CrmStreams.Contact(Company, ContactK)).Length);
        Assert.Single(Versions(kernel, CrmStreams.Pipeline(Company)));
    }
}
