using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;
using static NewDay.Modules.Sales.Tests.VatFromItemTests;
using static NewDay.Modules.Sales.Tests.VatTreatmentPersonOnlyTests;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Review of #273, written by the implementer (spec <c>vat-treatment-person-only.md</c> decisions 4-6): a line refused
/// for a customer whose treatment is only proposed suggests the acceptance (an agent cannot use the update), and a
/// proposal that saves nothing is never refused, not even by the Estonian pack, while the acceptance still checks it.
/// </summary>
public sealed class VatTreatmentReviewTests
{
    private static readonly StreamId Q = SalesStreams.Customer(Company, CustomerQ);

    private static ExecutionResult Run(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var plan = CommandPlan.Of(command);
        var simulated = kernel.Simulate(context, plan);
        var executed = kernel.Execute(context, plan);
        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        return executed;
    }

    [Fact]
    public void A_line_for_a_customer_with_only_a_proposal_suggests_the_acceptance()
    {
        var kernel = NewKernel(null);
        Given(kernel, TestContexts.AgentForUser, NewCustomer());

        var refused = Run(kernel, TestContexts.AgentForUser, Invoice(Defaulted(1m, 100.00m)));

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors);
        Assert.Equal(
            (SalesErrors.CustomerVatTreatmentRequired, "lines[0].taxCategory", "customer.accept-vat-treatment"),
            (error.Code, error.Field, error.Suggestion?.Command));
    }

    [Fact]
    public void A_line_for_a_customer_without_a_treatment_or_a_proposal_still_suggests_the_update()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new LegacyCustomerModule()]));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack(), NewCustomer(), new StripCustomerTreatment(Id(), CustomerC));

        var error = Assert.Single(Run(kernel, TestContexts.Default, Invoice(Defaulted(1m, 100.00m))).Errors);

        Assert.Equal(("lines[0].taxCategory", "customer.update"), (error.Field, error.Suggestion?.Command));
    }

    [Fact]
    public void Proposing_the_pending_treatment_again_is_not_refused_but_accepting_it_is_checked()
    {
        // Q gets a foreign VAT number, an agent proposes eu, then a person gives Q an Estonian VAT number (allowed: eu is
        // not in effect). Proposing eu again saves nothing and is not refused; a person's acceptance is refused by the
        // Estonian pack, with no field.
        var kernel = NewKernel(null, NewCustomerQ(), new UpdateCustomer(Id(), CustomerQ, VatNumber: Optional.Of("SE556677889901")));
        Given(kernel, TestContexts.AgentForUser, new ProposeCustomerVatTreatment(Id(), CustomerQ, PartyVatTreatment.Eu)); // v3
        Given(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerQ, VatNumber: Optional.Of("EE100000009")));    // v4

        var again = Run(kernel, TestContexts.AgentForUser, new ProposeCustomerVatTreatment(Id(), CustomerQ, PartyVatTreatment.Eu));
        Assert.True(again.Committed && again.Succeeded, Json(again.Errors));
        Assert.Empty(again.Records);

        var accept = Run(kernel, TestContexts.Default, new AcceptCustomerVatTreatment(Id(), CustomerQ, 4));
        var error = Assert.Single(accept.Errors);
        Assert.Equal((EstonianPartyVatNumbers.EuPartyEstonianVatNumber, (string?)null), (error.Code, error.Field));

        var q = kernel.State<CustomerState>(Q)!;
        Assert.Equal((4L, (PartyVatTreatment?)PartyVatTreatment.NonEu, (PartyVatTreatment?)PartyVatTreatment.Eu), (q.Version, q.VatTreatment, q.PendingVatTreatment));
    }
}
