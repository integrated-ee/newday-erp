using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;
using static NewDay.Modules.Sales.Tests.VatFromItemTests;

namespace NewDay.Modules.Sales.Tests;

/// <summary>Test setup only: saves customer C's record as one stored before VAT treatments existed (no treatment).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer to rewrite.</param>
[ContractName("testlegacy-sales.strip-treatment")]
public sealed record StripCustomerTreatment(Guid CommandId, Guid CustomerId) : Command(CommandId);

/// <summary>
/// Stands in for a database written before <c>vat-from-item</c>: the only way to get a customer without a treatment
/// in effect apart from an agent's create. Never shipped; a test module, like the Estonian tests' <c>LegacyPartyModule</c>.
/// </summary>
public sealed class LegacyCustomerModule : IModule
{
    public string Name => "testlegacy-sales";

    public void Register(IModuleBuilder builder) => builder.Handle<StripCustomerTreatment>((c, reads) =>
    {
        var stream = SalesStreams.Customer(reads.Context.Company, c.CustomerId);
        var state = reads.Get<CustomerState>(stream)!;
        return Decision.Save(stream, state with { VatTreatment = null, Version = state.Version + 1 });
    });
}

/// <summary>
/// Spec <c>docs/specs/vat-treatment-person-only.md</c> (#273, #194 item 60 option b), customers: the VAT treatment a
/// customer has in effect changes only by a signed-in person. An agent (also on a person's behalf), a plugin or the
/// system - which is how document-sourced commands run - may only propose; its create is a proposal, its update or
/// restore that would change the treatment is refused naming the proposal command, and only a person accepts. Every
/// command here is simulated first and must agree with the execution (design rule 3).
/// </summary>
public sealed class VatTreatmentPersonOnlyTests
{
    public const string PersonRequired = "person-required";

    /// <summary>Customer Q: a business outside the EU with no VAT number yet.</summary>
    public static readonly Guid CustomerQ = new("00000000-0000-4000-8000-00000000c0b1");

    private static readonly StreamId C = SalesStreams.Customer(Company, CustomerC);

    private static readonly StreamId N = SalesStreams.Customer(Company, CustomerN);

    private static readonly StreamId Q = SalesStreams.Customer(Company, CustomerQ);

    /// <summary>The actors that are not a person, by name for theory data.</summary>
    public static readonly TheoryData<string> NonPersons = new("agent", "agent-for-user", "plugin", "system");

    public static CommandContext Actor(string name) => name switch
    {
        "person" => TestContexts.Default,
        "agent" => As(ActorKind.Agent),
        "agent-for-user" => TestContexts.AgentForUser,
        "plugin" => As(ActorKind.Plugin),
        "system" => As(ActorKind.System),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown actor."),
    };

    public static CommandContext As(ActorKind kind) =>
        TestContexts.Default with { Actor = new Actor("test-" + kind.ToString().ToLowerInvariant(), kind), OnBehalfOf = null };

    public static CreateCustomer NewCustomerQ() =>
        new(Id(), CustomerQ, "Quill Ltd", EstonianPostingGroups.Foreign, 30, "Q-1001", null, "1 Harbour Rd, Auckland", VatTreatment: PartyVatTreatment.NonEu);

    /// <summary>Customer C as <see cref="NewCustomer"/> creates it, at this version, treatment and proposal.</summary>
    public static CustomerState StateC(long version, PartyVatTreatment? treatment, PartyVatTreatment? pending, string name = CustomerName) =>
        new(CustomerC, name, EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", version, treatment, pending, Number: "C-0001"); // Number: spec slice-4/parties P1 (#248)

    private static InMemoryKernel Kernel(params Command[] givenByPerson)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new LegacyCustomerModule()]));
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), .. givenByPerson]);
        return kernel;
    }

    private static CustomerState? StateOf(InMemoryKernel kernel, StreamId stream) => kernel.State<CustomerState>(stream);

    private static void AssertState(CustomerState expected, InMemoryKernel kernel, StreamId? stream = null) =>
        Assert.Equal(Json(expected), Json(StateOf(kernel, stream ?? C)));

    private static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Count,
        Journal = kernel.Journal.Count,
        Versions = kernel.RecordVersions.Count,
        Audit = kernel.Audit.Count,
        States = kernel.Streams().Where(s => s.Key.Category == SalesStreams.CustomerCategory).OrderBy(s => s.Key.Key, StringComparer.Ordinal).Select(s => s.Value.State).ToArray(),
    });

    private static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events,
        journal = s.JournalEntries,
        numbers = s.Numbers,
        records = s.Records,
        errors = s.Errors,
    }).ToArray());

    /// <summary>Simulates the plan (which must change nothing), executes it, and asserts both results agree.</summary>
    public static ExecutionResult SimulateThenExecute(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(context, plan);
        Assert.Equal(before, Snapshot(kernel));
        var executed = kernel.Execute(context, plan);
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    private static ExecutionResult Ok(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var result = SimulateThenExecute(kernel, context, commands);
        Assert.True(result.Committed && result.Succeeded, $"Must commit, but got {Json(result.Errors)}");
        return result;
    }

    /// <summary>Asserts the plan was refused with exactly one error of this code and changed nothing; returns the error.</summary>
    private static TypedError Refused(InMemoryKernel kernel, CommandContext context, string code, params Command[] commands)
    {
        var before = Snapshot(kernel);
        var result = SimulateThenExecute(kernel, context, commands);
        Assert.False(result.Committed, $"Expected {code}, but the plan committed.");
        Assert.False(result.Succeeded);
        Assert.Equal(before, Snapshot(kernel));
        return Assert.Single(result.Errors, e => e.Code == code);
    }

    private static PostSalesInvoice V1Defaulted() =>
        new(Id(), CustomerC, Nov5, [Defaulted(3m, 100.00m, description: "Consulting"), Defaulted(1m, 50.00m, description: "Travel")]);

    private static SalesInvoicePosted Posted(ExecutionResult result) => Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());

    private static ProposeCustomerVatTreatment Propose(Guid customer, PartyVatTreatment? treatment, long? expectedVersion = null) => new(Id(), customer, treatment, expectedVersion);

    private static AcceptCustomerVatTreatment Accept(Guid customer, long expectedVersion) => new(Id(), customer, expectedVersion);

    private static RejectCustomerVatTreatment Reject(Guid customer, long? expectedVersion = null) => new(Id(), customer, expectedVersion);

    // --- T50: a person sets the treatment directly ---------------------------------------------------------------

    [Fact]
    public void T50_a_customer_created_by_a_person_has_the_treatment_in_effect_and_nothing_pending()
    {
        // [SCENARIO] T50: unchanged behaviour for a person.
        var kernel = Kernel();

        Ok(kernel, TestContexts.Default, NewCustomer());
        Ok(kernel, TestContexts.Default, NewCustomerN());

        AssertState(StateC(1, PartyVatTreatment.Domestic, null), kernel);
        var n = StateOf(kernel, N)!;
        Assert.Equal((PartyVatTreatment.Eu, (PartyVatTreatment?)null), (n.VatTreatment!.Value, n.PendingVatTreatment));
    }

    // --- T51, T52: an agent's create is a proposal --------------------------------------------------------------

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void T51_a_customer_created_by_anything_but_a_person_has_no_treatment_in_effect_and_the_stated_one_pending(string actor)
    {
        // [SCENARIO] T51, decision 4 (open question 1): an agent that read an e-invoice may create the customer, but the
        // treatment it states does not take effect by itself.
        var kernel = Kernel();

        var created = Ok(kernel, Actor(actor), NewCustomer());
        Ok(kernel, Actor(actor), NewCustomerN());

        AssertState(StateC(1, null, PartyVatTreatment.Domestic), kernel);
        Assert.Equal(Json(new[] { new SavedRecord(C, 1, StateC(1, null, PartyVatTreatment.Domestic)) }), Json(created.Records));
        var n = StateOf(kernel, N)!;
        Assert.Equal(((PartyVatTreatment?)null, (PartyVatTreatment?)PartyVatTreatment.Eu, 1L), (n.VatTreatment, n.PendingVatTreatment, n.Version));
    }

    [Fact]
    public void T51_until_a_person_accepts_a_line_without_a_category_is_refused_and_a_line_naming_one_posts()
    {
        // [SCENARIO] T51 with vat-from-item decision 11: no treatment in effect, so nothing is guessed - not even the
        // proposal. A line that names its category is never mapped and posts as before.
        var kernel = Kernel();
        Ok(kernel, TestContexts.AgentForUser, NewCustomer());

        // vat-from-item decision 11 refuses each defaulted line on its own field.
        var before = Snapshot(kernel);
        var refused = SimulateThenExecute(kernel, TestContexts.Default, V1Defaulted());
        Assert.False(refused.Committed);
        Assert.Equal(before, Snapshot(kernel));
        var errors = refused.Errors.Where(e => e.Code == SalesErrors.CustomerVatTreatmentRequired).ToArray();
        Assert.Equal(
            new[] { ("lines[0].taxCategory", "vat-treatment-required"), ("lines[1].taxCategory", "vat-treatment-required") },
            errors.Select(e => (e.Field!, e.Rule!)).ToArray());
        // Only a proposal is pending, so the next step is a person's acceptance, not customer.update (an agent can't use it).
        Assert.All(errors, e => Assert.Equal("customer.accept-vat-treatment", e.Suggestion?.Command));
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));

        var named = Posted(Ok(kernel, TestContexts.AgentForUser, V1Invoice()));
        Assert.Equal(("SI-1", 84.00m), (named.No, named.Tax));
        Assert.All(named.Lines, l => Assert.Null(l.TaxDefault));
    }

    [Fact]
    public void T52_an_agents_create_is_validated_like_any_create_so_a_proposal_that_could_never_be_accepted_is_refused()
    {
        // [SCENARIO] T52: the treatment must still be stated, eu needs a VAT number, and the Estonian pack's foreign
        // VAT number rule applies; nothing is saved.
        var kernel = Kernel();

        var noNumber = Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerVatNumberRequired, NewCustomerN(vatNumber: null));
        Assert.Equal("vatNumber", noNumber.Field);

        var none = Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerVatTreatmentRequired, NewCustomer() with { VatTreatment = null });
        Assert.Equal("vatTreatment", none.Field);

        var estonian = Refused(kernel, TestContexts.AgentForUser, EstonianPartyVatNumbers.EuPartyEstonianVatNumber, NewCustomerN(vatNumber: "EE100000009"));
        Assert.Equal("vatTreatment", estonian.Field);

        Assert.Null(StateOf(kernel, C));
        Assert.Null(StateOf(kernel, N));
    }

    // --- T53-T56: a change by anything but a person is refused, naming the proposal ----------------------------

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void T53_an_update_that_changes_the_treatment_by_anything_but_a_person_is_refused_suggesting_the_proposal(string actor)
    {
        // [SCENARIO] T53, decision 3: the #268 review's concern - an agent switching a customer to non-eu would zero-rate
        // every future line without a category.
        var kernel = Kernel(NewCustomer());

        var error = Refused(kernel, Actor(actor), SalesErrors.CustomerVatTreatmentNeedsPerson, new UpdateCustomer(Id(), CustomerC, VatTreatment: PartyVatTreatment.NonEu));

        Assert.Equal(("vatTreatment", PersonRequired, "customer.propose-vat-treatment"), (error.Field, error.Rule, error.Suggestion?.Command));
        AssertState(StateC(1, PartyVatTreatment.Domestic, null), kernel);
    }

    [Fact]
    public void T53_the_whole_update_is_refused_so_a_rename_sent_with_the_treatment_is_not_saved_either()
    {
        var kernel = Kernel(NewCustomer());

        Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerVatTreatmentNeedsPerson,
            new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ", VatTreatment: PartyVatTreatment.NonEu));

        AssertState(StateC(1, PartyVatTreatment.Domestic, null), kernel);
    }

    [Fact]
    public void T54_an_agents_update_that_keeps_the_treatment_is_accepted_and_a_person_changes_it_directly()
    {
        // [SCENARIO] T54: the rule is about changing the treatment, not about agents editing customers.
        var kernel = Kernel(NewCustomer());

        Ok(kernel, TestContexts.AgentForUser, new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ", VatTreatment: PartyVatTreatment.Domestic));
        AssertState(StateC(2, PartyVatTreatment.Domestic, null, "Acme Group OÜ"), kernel);

        Ok(kernel, TestContexts.AgentForUser, new UpdateCustomer(Id(), CustomerC, Name: "Acme Holding OÜ"));
        AssertState(StateC(3, PartyVatTreatment.Domestic, null, "Acme Holding OÜ"), kernel);

        Ok(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerC, VatTreatment: PartyVatTreatment.NonEu));
        AssertState(StateC(4, PartyVatTreatment.NonEu, null, "Acme Holding OÜ"), kernel);
    }

    [Fact]
    public void T55_a_restore_by_an_agent_that_would_bring_back_another_treatment_is_refused_on_the_version()
    {
        // [SCENARIO] T55, decision 3: restore-version is a change of the treatment too.
        var kernel = Kernel(
            NewCustomer(),
            new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"),
            new UpdateCustomer(Id(), CustomerC, VatTreatment: PartyVatTreatment.NonEu));

        var error = Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerVatTreatmentNeedsPerson, new RestoreCustomerVersion(Id(), CustomerC, 1));
        Assert.Equal(("version", PersonRequired, "customer.propose-vat-treatment"), (error.Field, error.Rule, error.Suggestion?.Command));
        Refused(kernel, As(ActorKind.System), SalesErrors.CustomerVatTreatmentNeedsPerson, new RestoreCustomerVersion(Id(), CustomerC, 2));
        AssertState(StateC(3, PartyVatTreatment.NonEu, null, "Acme Group OÜ"), kernel);

        // A restore that keeps the treatment in effect is not a change.
        Ok(kernel, TestContexts.AgentForUser, new UpdateCustomer(Id(), CustomerC, Name: "Acme Holding OÜ")); // v4
        Ok(kernel, TestContexts.AgentForUser, new RestoreCustomerVersion(Id(), CustomerC, 3));
        AssertState(StateC(5, PartyVatTreatment.NonEu, null, "Acme Group OÜ"), kernel);

        // A person may restore the old treatment.
        Ok(kernel, TestContexts.Default, new RestoreCustomerVersion(Id(), CustomerC, 1));
        AssertState(StateC(6, PartyVatTreatment.Domestic, null), kernel);
    }

    [Fact]
    public void T56_setting_a_first_treatment_on_a_customer_stored_before_treatments_is_a_change_too()
    {
        // [SCENARIO] T56: for a customer without a treatment, any treatment is a change; an agent proposes it.
        var kernel = Kernel(NewCustomer(), new StripCustomerTreatment(Id(), CustomerC));
        AssertState(StateC(2, null, null), kernel);

        var error = Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerVatTreatmentNeedsPerson, new UpdateCustomer(Id(), CustomerC, VatTreatment: PartyVatTreatment.Domestic));
        Assert.Equal("vatTreatment", error.Field);

        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerC, PartyVatTreatment.Domestic));
        AssertState(StateC(3, null, PartyVatTreatment.Domestic), kernel);
    }

    // --- T57-T62: propose, accept, reject ------------------------------------------------------------------------

    [Fact]
    public void T57_a_proposal_leaves_the_treatment_in_effect_and_lines_still_default_from_it()
    {
        // [SCENARIO] T57, decisions 5 and 9: the proposal is pending and never used for posting.
        var kernel = Kernel(NewCustomer());

        var proposed = Ok(kernel, TestContexts.AgentForUser, Propose(CustomerC, PartyVatTreatment.NonEu));

        AssertState(StateC(2, PartyVatTreatment.Domestic, PartyVatTreatment.NonEu), kernel);
        Assert.Equal(Json(new[] { new SavedRecord(C, 2, StateC(2, PartyVatTreatment.Domestic, PartyVatTreatment.NonEu)) }), Json(proposed.Records));
        Assert.Empty(proposed.Events);

        var invoice = Posted(Ok(kernel, TestContexts.Default, V1Defaulted()));
        Assert.Equal((350.00m, 84.00m, 434.00m), (invoice.Net, invoice.Tax, invoice.Total));
        Assert.All(invoice.Lines, l => Assert.Equal(
            (EstonianTaxCategories.Standard, (TaxCategoryDefault?)new TaxCategoryDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PartyVatTreatment.Domestic)),
            (l.TaxCategory, l.TaxDefault)));
    }

    [Fact]
    public void T58_a_person_accepting_the_proposal_puts_it_in_effect_and_lines_then_default_from_it()
    {
        // [SCENARIO] T58, decision 6.
        var kernel = Kernel(NewCustomer());
        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerC, PartyVatTreatment.NonEu));

        var accepted = Ok(kernel, TestContexts.Default, Accept(CustomerC, 2));

        AssertState(StateC(3, PartyVatTreatment.NonEu, null), kernel);
        Assert.Equal(Json(new[] { new SavedRecord(C, 3, StateC(3, PartyVatTreatment.NonEu, null)) }), Json(accepted.Records));

        var export = Posted(Ok(kernel, TestContexts.Default, new PostSalesInvoice(Id(), CustomerC, Nov5, [Defaulted(1m, 1000.00m, EstonianPostingGroups.Goods, "Machine")])));
        var line = Assert.Single(export.Lines);
        Assert.Equal(
            (EstonianTaxCategories.Export, (TaxCategoryDefault?)new TaxCategoryDefault(EstonianPostingGroups.Goods, EstonianTaxCategories.Standard, PartyVatTreatment.NonEu)),
            (line.TaxCategory, line.TaxDefault));
        Assert.Equal((1000.00m, 0.00m, 1000.00m), (export.Net, export.Tax, export.Total));
    }

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void T59_an_acceptance_by_anything_but_a_person_is_refused_and_saves_nothing(string actor)
    {
        // [SCENARIO] T59: acting on a person's behalf does not make the agent that person.
        var kernel = Kernel(NewCustomer());
        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerC, PartyVatTreatment.NonEu));

        var error = Refused(kernel, Actor(actor), SalesErrors.CustomerVatTreatmentNeedsPerson, Accept(CustomerC, 2));

        Assert.Equal(((string?)null, PersonRequired), (error.Field, error.Rule));
        AssertState(StateC(2, PartyVatTreatment.Domestic, PartyVatTreatment.NonEu), kernel);
    }

    [Fact]
    public void T59_an_agent_cannot_smuggle_the_acceptance_into_the_plan_of_its_proposal()
    {
        var kernel = Kernel(NewCustomer());

        Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerVatTreatmentNeedsPerson, Propose(CustomerC, PartyVatTreatment.NonEu), Accept(CustomerC, 2));

        AssertState(StateC(1, PartyVatTreatment.Domestic, null), kernel);
    }

    [Fact]
    public void T60_accepting_or_rejecting_with_nothing_pending_is_refused()
    {
        var kernel = Kernel(NewCustomer());

        Assert.Equal("customerId", Refused(kernel, TestContexts.Default, SalesErrors.CustomerNoPendingVatTreatment, Accept(CustomerC, 1)).Field);
        Assert.Equal("customerId", Refused(kernel, TestContexts.Default, SalesErrors.CustomerNoPendingVatTreatment, Reject(CustomerC)).Field);
        AssertState(StateC(1, PartyVatTreatment.Domestic, null), kernel);
    }

    [Fact]
    public void T61_a_person_accepts_exactly_the_proposal_they_looked_at()
    {
        // [SCENARIO] T61: proposed (v2), rejected (v3), proposed again (v4): the acceptance of v2 does not take v4.
        var kernel = Kernel(NewCustomer());
        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerC, PartyVatTreatment.NonEu));
        Ok(kernel, TestContexts.Default, Reject(CustomerC));
        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerC, PartyVatTreatment.NonEu));

        var error = Refused(kernel, TestContexts.Default, SalesErrors.CustomerVersionConflict, Accept(CustomerC, 2));
        Assert.Equal("expectedVersion", error.Field);
        AssertState(StateC(4, PartyVatTreatment.Domestic, PartyVatTreatment.NonEu), kernel);

        Ok(kernel, TestContexts.Default, Accept(CustomerC, 4));
        AssertState(StateC(5, PartyVatTreatment.NonEu, null), kernel);
    }

    [Theory]
    [InlineData("agent-for-user")]
    [InlineData("system")]
    [InlineData("person")]
    public void T62_anyone_may_reject_a_proposal_and_the_treatment_in_effect_stays(string actor)
    {
        // [SCENARIO] T62, decision 7: rejecting is always safe.
        var kernel = Kernel(NewCustomer());
        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerC, PartyVatTreatment.NonEu));

        Ok(kernel, Actor(actor), Reject(CustomerC));

        AssertState(StateC(3, PartyVatTreatment.Domestic, null), kernel);
    }

    [Fact]
    public void T63_one_proposal_at_a_time_and_a_proposal_that_changes_nothing_saves_nothing()
    {
        // [SCENARIO] T63, decision 5 (open question 3).
        var kernel = Kernel(NewCustomerN());

        var same = Ok(kernel, TestContexts.AgentForUser, Propose(CustomerN, PartyVatTreatment.Eu));
        Assert.Empty(same.Records);
        Assert.Equal((1L, (PartyVatTreatment?)null), (StateOf(kernel, N)!.Version, StateOf(kernel, N)!.PendingVatTreatment));

        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerN, PartyVatTreatment.NonEu));
        var again = Ok(kernel, TestContexts.AgentForUser, Propose(CustomerN, PartyVatTreatment.NonEu));
        Assert.Empty(again.Records);
        Assert.Equal((2L, (PartyVatTreatment?)PartyVatTreatment.NonEu), (StateOf(kernel, N)!.Version, StateOf(kernel, N)!.PendingVatTreatment));

        var pending = Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerVatTreatmentProposalPending, Propose(CustomerN, PartyVatTreatment.Domestic));
        Assert.Equal(("customerId", "customer.reject-vat-treatment"), (pending.Field, pending.Suggestion?.Command));
        Assert.Equal(PartyVatTreatment.Eu, StateOf(kernel, N)!.VatTreatment);
    }

    [Fact]
    public void T64_a_proposal_is_validated_as_an_update_to_that_treatment_would_be()
    {
        // [SCENARIO] T64: C's VAT number is Estonian, so eu is refused by the Estonian pack (vat-from-item decision 15).
        var kernel = Kernel(NewCustomer());

        Assert.Equal("vatTreatment", Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerVatTreatmentRequired, Propose(CustomerC, null)).Field);
        var estonian = Refused(kernel, TestContexts.AgentForUser, EstonianPartyVatNumbers.EuPartyEstonianVatNumber, Propose(CustomerC, PartyVatTreatment.Eu));
        Assert.Equal(("vatTreatment", EstonianPartyVatNumbers.Rule), (estonian.Field, estonian.Rule));
        Assert.Equal("customerId", Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerNotFound, Propose(CustomerD, PartyVatTreatment.NonEu)).Field);
        Assert.Equal("expectedVersion", Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerVersionConflict, Propose(CustomerC, PartyVatTreatment.NonEu, expectedVersion: 7)).Field);

        AssertState(StateC(1, PartyVatTreatment.Domestic, null), kernel);
    }

    [Fact]
    public void T65_an_eu_proposal_needs_a_vat_number_and_the_acceptance_checks_again()
    {
        // [SCENARIO] T65, decision 6: the party may have changed since the proposal; accepting eu for a customer whose
        // VAT number a person has since cleared is refused, so no eu customer without a VAT number ever exists.
        var kernel = Kernel(NewCustomerQ());

        Assert.Equal("vatNumber", Refused(kernel, TestContexts.AgentForUser, SalesErrors.CustomerVatNumberRequired, Propose(CustomerQ, PartyVatTreatment.Eu)).Field);

        Ok(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerQ, VatNumber: Optional.Of("SE556677889901"))); // v2
        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerQ, PartyVatTreatment.Eu));                                       // v3
        Ok(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerQ, VatNumber: Optional.Clear<string?>()));            // v4

        var error = Refused(kernel, TestContexts.Default, SalesErrors.CustomerVatNumberRequired, Accept(CustomerQ, 4));

        Assert.Null(error.Field);
        var q = StateOf(kernel, Q)!;
        Assert.Equal((4L, (PartyVatTreatment?)PartyVatTreatment.NonEu, (PartyVatTreatment?)PartyVatTreatment.Eu, (string?)null), (q.Version, q.VatTreatment, q.PendingVatTreatment, q.VatNumber));
    }

    [Fact]
    public void T66_a_persons_update_and_a_restore_keep_the_pending_proposal()
    {
        // [SCENARIO] T66, decision 8 (open question 2): neither drops a proposal nor brings an old one back.
        var kernel = Kernel(NewCustomerN());
        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerN, PartyVatTreatment.NonEu)); // v2

        Ok(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerN, VatTreatment: PartyVatTreatment.Domestic));
        var updated = StateOf(kernel, N)!;
        Assert.Equal((3L, (PartyVatTreatment?)PartyVatTreatment.Domestic, (PartyVatTreatment?)PartyVatTreatment.NonEu), (updated.Version, updated.VatTreatment, updated.PendingVatTreatment));

        Ok(kernel, TestContexts.Default, new RestoreCustomerVersion(Id(), CustomerN, 1));
        var restored = StateOf(kernel, N)!;
        Assert.Equal((4L, (PartyVatTreatment?)PartyVatTreatment.Eu, (PartyVatTreatment?)PartyVatTreatment.NonEu), (restored.Version, restored.VatTreatment, restored.PendingVatTreatment));
    }

    [Fact]
    public void T66_a_restore_never_brings_back_an_old_proposal()
    {
        var kernel = Kernel(NewCustomer());
        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerC, PartyVatTreatment.NonEu)); // v2 pending
        Ok(kernel, TestContexts.Default, Reject(CustomerC));                                // v3 nothing pending

        Ok(kernel, TestContexts.Default, new RestoreCustomerVersion(Id(), CustomerC, 2));

        // Version 2 equals version 3 apart from the proposal, so there is nothing to restore.
        AssertState(StateC(3, PartyVatTreatment.Domestic, null), kernel);
    }

    // --- T68: retries --------------------------------------------------------------------------------------------

    private static ExecutionResult[] Retry(InMemoryKernel kernel, CommandContext context, Command command) =>
    [
        kernel.Execute(context, CommandPlan.Of(command)),
        kernel.Execute(context, new CommandPlan(Guid.NewGuid(), [command])),
    ];

    private static void AssertDuplicate(InMemoryKernel kernel, CommandContext context, Command command, ExecutionResult first)
    {
        var before = Snapshot(kernel);
        foreach (var retry in Retry(kernel, context, command))
        {
            Assert.True(retry.Committed && retry.Succeeded, $"The retry must succeed, but got {Json(retry.Errors)}");
            Assert.True(retry.Duplicate, "The retry must be reported as a duplicate.");
            Assert.Equal(Json(first.Records), Json(retry.Records));
        }

        Assert.Equal(before, Snapshot(kernel));
    }

    [Fact]
    public void T68_retrying_an_agents_create_a_proposal_an_acceptance_and_a_rejection_returns_the_first_result()
    {
        // [SCENARIO] T68: a retried acceptance is not refused as "nothing pending" (it was this command that cleared it)
        // and saves no version 4; a retried proposal is not refused as "a proposal is pending".
        var kernel = Kernel();
        var create = NewCustomer();
        AssertDuplicate(kernel, TestContexts.AgentForUser, create, Ok(kernel, TestContexts.AgentForUser, create));

        var propose = Propose(CustomerC, PartyVatTreatment.NonEu);
        Ok(kernel, TestContexts.Default, Accept(CustomerC, 1)); // the create's domestic proposal: v2 domestic
        AssertDuplicate(kernel, TestContexts.AgentForUser, propose, Ok(kernel, TestContexts.AgentForUser, propose)); // v3

        var accept = Accept(CustomerC, 3);
        AssertDuplicate(kernel, TestContexts.Default, accept, Ok(kernel, TestContexts.Default, accept)); // v4
        AssertState(StateC(4, PartyVatTreatment.NonEu, null), kernel);

        Ok(kernel, TestContexts.AgentForUser, Propose(CustomerC, PartyVatTreatment.Domestic)); // v5
        var reject = Reject(CustomerC);
        AssertDuplicate(kernel, TestContexts.AgentForUser, reject, Ok(kernel, TestContexts.AgentForUser, reject)); // v6
        AssertState(StateC(6, PartyVatTreatment.NonEu, null), kernel);
    }
}
