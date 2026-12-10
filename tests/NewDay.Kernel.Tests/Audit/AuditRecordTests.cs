using static NewDay.Kernel.Tests.Audit.Books;
using static NewDay.Kernel.Tests.Audit.SalesTestModule;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Spec M3 (slice 1, section 7) and the audit invariants: every committed command, and only a committed
/// command, has one audit record saying who issued it, for whom, when, why, from which inputs, what its
/// decision read and which numbers it drew. Agents do the routine work and people supervise, so
/// "which agent did this, for whom, and on what basis" must always be answerable.
/// </summary>
public sealed class AuditRecordTests
{
    private static readonly Actor User = new("test-user", ActorKind.Person);
    private static readonly Actor AgentActor = new("test-agent", ActorKind.Agent);
    private static readonly StreamId InvoiceNumbers = StreamId.For(NumberRead.Category, InvoiceSeries);
    private static readonly StreamId StandardRates = TaxTestModule.RateTable(StandardCategory);

    [Fact]
    public void M3_an_agent_acting_for_a_user_is_audited_with_both_and_with_what_the_decision_read()
    {
        var books = Books.With();
        books.Kernel.DefineNumberSeries(new NumberSeriesDefinition(InvoiceSeries, "SI-", 0), lastSequence: 41);
        books.Run(At(9), Person, NewCustomer("C"));
        var planId = Guid.NewGuid();
        var correlation = Guid.NewGuid();
        var chat = new SourceReference("chat", "conversation-5/message-9", Label: "Invoice C for 2 hours of consulting");
        var context = Agent with
        {
            CorrelationId = correlation,
            Provenance = new Provenance("The accountant asked for the invoice in chat", [chat]),
        };
        var command = new PostInvoice(Guid.NewGuid(), "C", new DateOnly(2026, 11, 5), 160.00m);

        books.Clock.Now = At(14);
        var result = books.Kernel.Execute(context, new CommandPlan(planId, [command]));

        Assert.True(result.Committed);
        Assert.Equal(2, books.Kernel.Audit.Count);
        var audit = books.Kernel.Audit[1];
        Assert.Equal(planId, audit.PlanId);
        Assert.Equal(0, audit.Step);
        Assert.Equal(command.CommandId, audit.CommandId);
        Assert.Equal("sales.post-invoice", audit.CommandName);
        Assert.Equal(command with { TaxCategory = StandardCategory }, audit.Command); // as decided, after the defaulter
        Assert.Equal(context.Tenant, audit.Tenant);
        Assert.Equal(context.Company, audit.Company);
        Assert.Equal(AgentActor, audit.Actor);
        Assert.Equal(User, audit.OnBehalfOf);
        Assert.Equal(correlation, audit.CorrelationId);
        Assert.Equal(At(14), audit.CommittedAt);
        Assert.Equal("The accountant asked for the invoice in chat", audit.Provenance.Reason);
        Assert.Equal(new[] { chat }, audit.Provenance.Sources);
        Assert.Empty(audit.PolicyDecisions);

        Assert.Contains(new AuditRead(AuditReadKind.Version, Customer("C"), 1), audit.Reads);
        Assert.Contains(new AuditRead(AuditReadKind.Number, InvoiceNumbers, 41), audit.Reads);
        Assert.Contains(
            new AuditRead(AuditReadKind.Value, StandardRates, null, KernelJson.Canonical(new TaxRateUsed(StandardCategory, 24m, NewRateFrom))),
            audit.Reads);
        Assert.All(audit.Reads, r => Assert.Equal(r.Kind == AuditReadKind.Value, r.Value is not null && r.Version is null));
        Assert.Equal(new[] { new DrawnNumber(InvoiceSeries, 42, "SI-42") }, audit.Numbers);
    }

    [Fact]
    public void A_person_acting_alone_without_provenance_has_no_on_behalf_of_and_empty_provenance()
    {
        var books = Books.With();
        var create = NewCustomer("C");

        books.Run(At(9), Person, create);

        var audit = Assert.Single(books.Kernel.Audit);
        Assert.Equal(create.CommandId, audit.CommandId);
        Assert.Equal(create.CommandId, audit.PlanId);
        Assert.Equal("sales.create-customer", audit.CommandName);
        Assert.Equal(create, audit.Command);
        Assert.Equal(User, audit.Actor);
        Assert.Null(audit.OnBehalfOf);
        Assert.Null(audit.CorrelationId);
        Assert.NotNull(audit.Provenance);
        Assert.Null(audit.Provenance.Reason);
        Assert.Empty(audit.Provenance.Sources);
        Assert.Empty(audit.Numbers);
        Assert.NotEmpty(audit.Reads);
        Assert.All(audit.Reads.Where(r => r.Stream != CompanyArchive.RecordOf(audit.Company)), r => Assert.Equal(new AuditRead(AuditReadKind.Version, Customer("C"), 0), r));
    }

    [Fact]
    public async Task Simulating_writes_no_audit_record()
    {
        var books = Books.With();
        books.Kernel.Seed(Customer("C"), new CustomerCreated("C", "Acme", null, "Tallinn", 14));
        var plan = CommandPlan.Of(NewInvoice("C", 100.00m));

        var simulated = books.Kernel.Simulate(Agent, plan);
        var simulatedAsync = await books.Kernel.SimulateAsync(Agent, plan, TestContext.Current.CancellationToken);

        Assert.True(simulated.Succeeded);
        Assert.True(simulatedAsync.Succeeded);
        Assert.Empty(books.Kernel.Audit);

        books.Kernel.Execute(Agent, plan);
        Assert.Single(books.Kernel.Audit);
    }

    [Fact]
    public void A_refused_plan_writes_no_audit_record_not_even_for_its_accepted_steps()
    {
        var books = Books.With();
        var refusedAlone = books.Kernel.Execute(Person, CommandPlan.Of(NewInvoice("NOBODY", 100.00m)));
        var refusedSecondStep = books.Kernel.Execute(Person, CommandPlan.Of(NewCustomer("C"), NewInvoice("NOBODY", 100.00m)));

        Assert.False(refusedAlone.Committed);
        Assert.False(refusedSecondStep.Committed);
        Assert.Empty(books.Kernel.Audit);
    }

    [Fact]
    public async Task Retrying_a_committed_plan_or_one_of_its_commands_adds_no_audit_record()
    {
        var books = Books.With();
        var create = NewCustomer("C");
        var invoice = NewInvoice("C", 100.00m);
        var plan = CommandPlan.Of(create, invoice);
        books.Run(Person, create, invoice);

        var retry = await books.Kernel.ExecuteAsync(Person, plan, TestContext.Current.CancellationToken);
        var retryOne = await books.Kernel.ExecuteAsync(Person, CommandPlan.Of(invoice), TestContext.Current.CancellationToken);

        Assert.True(retry.Duplicate);
        Assert.True(retryOne.Duplicate);
        Assert.Equal(new[] { create.CommandId, invoice.CommandId }, books.Kernel.Audit.Select(a => a.CommandId));
    }

    [Fact]
    public void Every_step_of_a_plan_has_its_own_record_with_the_plan_id_and_one_commit_time()
    {
        // A ticking clock: a kernel that read the clock per step would stamp the steps differently.
        var books = Books.With();
        books.Clock.Tick = TimeSpan.FromMilliseconds(1);
        var planId = Guid.NewGuid();
        Command[] commands =
        [
            NewCustomer("C"),
            NewInvoice("C", 100.00m),
            new ReceivePrepayment(Guid.NewGuid(), "C", new DateOnly(2026, 11, 5), 50.00m),
        ];

        var result = books.Kernel.Execute(Person, new CommandPlan(planId, commands));

        Assert.True(result.Committed);
        var audit = books.Kernel.Audit;
        Assert.Equal(commands.Select(c => c.CommandId), audit.Select(a => a.CommandId));
        Assert.Equal(new[] { 0, 1, 2 }, audit.Select(a => a.Step));
        Assert.All(audit, a => Assert.Equal(planId, a.PlanId));
        Assert.Equal(new[] { "sales.create-customer", "sales.post-invoice", "sales.receive-prepayment" }, audit.Select(a => a.CommandName));
        var committedAt = audit[0].CommittedAt;
        Assert.All(audit, a => Assert.Equal(committedAt, a.CommittedAt));
        Assert.Equal(TimeSpan.Zero, committedAt.Offset);
        Assert.All(books.Kernel.Log.Where(e => e.CommandId != Guid.Empty), e => Assert.Equal(committedAt, e.CommittedAt));
        Assert.Equal(new[] { 0, 1, 0 }, audit.Select(a => a.Numbers.Count));
    }

    [Fact]
    public void A_sync_reactor_follow_up_command_is_audited_as_a_further_step_of_the_plan()
    {
        var books = Books.With(new CrmTestModule());
        var create = NewCustomer("C");

        var result = books.Run(At(9), Person, create);

        Assert.Equal(2, result.Steps.Count);
        Assert.Equal(result.Steps.Count, books.Kernel.Audit.Count);
        var followUp = books.Kernel.Audit[1];
        Assert.Equal(create.CommandId, followUp.PlanId);
        Assert.Equal(1, followUp.Step);
        Assert.Equal(CrmTestModule.LogCommandId("C"), followUp.CommandId);
        Assert.Equal("crm.open-contact-log", followUp.CommandName);
        Assert.Equal(new OpenContactLog(CrmTestModule.LogCommandId("C"), "C"), followUp.Command);
        Assert.Equal(At(9), followUp.CommittedAt);
        Assert.Equal(books.Kernel.Audit[0].CommittedAt, followUp.CommittedAt);
    }

    [Fact]
    public void Build_makes_one_record_per_step_from_the_context_plan_and_commit_time()
    {
        var books = Books.With();
        books.Kernel.DefineNumberSeries(new NumberSeriesDefinition(InvoiceSeries, "SI-", 0), lastSequence: 6);
        var create = NewCustomer("C");
        var invoice = NewInvoice("C", 100.00m);
        var steps = books.Kernel.Simulate(Person, CommandPlan.Of(create, invoice)).Steps;
        var planId = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        var context = Agent with { Provenance = new Provenance("Batch from the order inbox") };

        var records = AuditTrail.Build(context, planId, steps, at, books.Kernel.Catalog);

        Assert.Equal(2, records.Count);
        Assert.Equal(new[] { 0, 1 }, records.Select(r => r.Step));
        Assert.Equal(new[] { create.CommandId, invoice.CommandId }, records.Select(r => r.CommandId));
        Assert.Equal(new[] { "sales.create-customer", "sales.post-invoice" }, records.Select(r => r.CommandName));
        Assert.All(records, r =>
        {
            Assert.Equal(planId, r.PlanId);
            Assert.Equal(at, r.CommittedAt);
            Assert.Equal(AgentActor, r.Actor);
            Assert.Equal(User, r.OnBehalfOf);
            Assert.Equal(context.Tenant, r.Tenant);
            Assert.Equal(context.Company, r.Company);
            Assert.Equal("Batch from the order inbox", r.Provenance.Reason);
            Assert.Empty(r.PolicyDecisions);
        });
        Assert.Equal(steps[1].Command, records[1].Command);
        Assert.Equal(new[] { new DrawnNumber(InvoiceSeries, 7, "SI-7") }, records[1].Numbers);
        Assert.Contains(new AuditRead(AuditReadKind.Number, InvoiceNumbers, 6), records[1].Reads);
        Assert.Equal(steps[1].Reads.Select(AuditTrail.ToAuditRead), records[1].Reads);
    }

    [Fact]
    public void Build_refuses_a_refused_step()
    {
        var books = Books.With();
        var refused = books.Kernel.Simulate(Person, CommandPlan.Of(NewInvoice("NOBODY", 100.00m))).Steps;
        var accepted = books.Kernel.Simulate(Person, CommandPlan.Of(NewCustomer("C"))).Steps;
        Assert.False(refused[0].Succeeded);

        Assert.ThrowsAny<ArgumentException>(() => AuditTrail.Build(Person, Guid.NewGuid(), refused, At(9), books.Kernel.Catalog));
        Assert.ThrowsAny<ArgumentException>(() => AuditTrail.Build(Person, Guid.NewGuid(), [accepted[0], refused[0]], At(9), books.Kernel.Catalog));
    }

    [Fact]
    public void ToAuditRead_stores_versions_number_draws_and_values_as_canonical_json()
    {
        var customer = Customer("C");
        var rate = new TaxRateUsed(StandardCategory, 24.00m, NewRateFrom);

        Assert.Equal(new AuditRead(AuditReadKind.Version, customer, 3), AuditTrail.ToAuditRead(new VersionRead(customer, 3)));
        Assert.Equal(new AuditRead(AuditReadKind.Version, customer, 0), AuditTrail.ToAuditRead(new VersionRead(customer, 0)));
        Assert.Equal(new AuditRead(AuditReadKind.Number, InvoiceNumbers, 7), AuditTrail.ToAuditRead(new NumberRead(InvoiceSeries, 7)));
        Assert.Equal(
            new AuditRead(AuditReadKind.Value, StandardRates, null, KernelJson.Canonical(rate)),
            AuditTrail.ToAuditRead(new ValueRead(StandardRates, rate, _ => rate)));
        Assert.Equal(
            new AuditRead(AuditReadKind.Value, StandardRates, null, "24"),
            AuditTrail.ToAuditRead(new ValueRead(StandardRates, 24.00m, _ => 24.00m)));
    }
}
