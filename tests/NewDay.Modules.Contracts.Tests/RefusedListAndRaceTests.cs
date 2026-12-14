using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Contracts.Tests.ContractTestData;
using static NewDay.Modules.Contracts.Tests.RefusalData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Spec contracts §9.4, C60–C67 (#304): only the scheduler fills <c>refused</c>; races between the pre-check and the
/// commit; runs that stay atomic; the billing date's period is checked once, by the run, before anything else.
/// </summary>
public sealed class RefusedListAndRaceTests
{
    private const string RuleFromScheduler = "refused-list-from-scheduler";
    private const string RuleInvalid = "refused-list-invalid";

    private static InMemoryKernel C50Kernel(params Command[] more) => NewKernel([CustomerECommand(), Ct1Contract(), Ct8Contract(), Block(CustomerE), .. more]);

    /// <summary>Executes <paramref name="command"/>, asserts it is refused with exactly one error of the code on <c>refused</c> with the rule, and that nothing was written.</summary>
    private static void AssertRefusedList(InMemoryKernel kernel, RunContractBilling command, string rule)
    {
        var before = Snapshot(kernel);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        var error = Refused(result, ContractErrors.RefusedListSchedulerOnly, "refused");
        Assert.Equal(rule, error.Rule);
        Assert.Equal(before, Snapshot(kernel));
    }

    // ---- C60 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void C60a_the_generated_contracts_have_no_refused_member()
    {
        // [SCENARIO] C60 (a): refused is server-filled, so it is in no generated contract; the shipped command is unchanged.
        var contracts = ContractSet.Generate(ModuleCatalog.Build(AllModules()));
        var run = contracts.FindCommand("contract.run-billing")!;

        Assert.Equal(["billingDate", "contractCode"], run.Fields.Select(f => f.Path).Order(StringComparer.Ordinal).ToArray());
        Assert.False(((JsonObject)run.Schema()["properties"]!).ContainsKey("refused"));
        Assert.DoesNotContain("refused", run.ToolInputSchema().ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var tool = contracts.ToMcpTools()["tools"]!.AsArray().Single(t => t!["name"]!.GetValue<string>() == run.ToolName)!;
        Assert.DoesNotContain("refused", tool["inputSchema"]!.ToJsonString(), StringComparison.OrdinalIgnoreCase);
        var path = contracts.ToOpenApi()["paths"]!["/commands/contract.run-billing"]!.ToJsonString();
        Assert.DoesNotContain("\"refused\"", path, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""[{"code":"CT-1","errors":[{"code":"customer.blocked","field":"customerId","rule":"customer-not-blocked","args":null,"suggestedCommand":"customer.update"}]}]""")]
    public void C60a_a_payload_that_names_refused_is_refused_as_server_filled_even_as_null(string refused)
    {
        var run = ContractSet.Generate(ModuleCatalog.Build(AllModules())).FindCommand("contract.run-billing")!;
        var payload = new JsonObject { ["commandId"] = Guid.NewGuid(), ["billingDate"] = "2026-11-01", ["refused"] = JsonNode.Parse(refused) };

        var read = CommandReader.Read(run, JsonSerializer.SerializeToElement(payload));

        Assert.Null(read.Command);
        var error = Assert.Single(read.Errors);
        Assert.Equal((ContractErrorCodes.InvalidPayload, "refused", ServerFilledAttribute.Rule), (error.Code, error.Field, error.Rule));
    }

    [Fact]
    public void C60b_a_non_empty_list_on_a_client_id_is_refused_scheduler_only()
    {
        // [SCENARIO] C60 (b): a version 4 id, as every client surface sends.
        var kernel = C50Kernel();

        AssertRefusedList(kernel, new RunContractBilling(Guid.NewGuid(), Nov(1), null, [Refusal(Ct1, CustomerBlocked)]), RuleFromScheduler);
        Assert.Equal(0L, LastInvoiceNo(kernel));
    }

    [Fact]
    public void C60c_a_list_together_with_a_contract_code_is_refused_even_on_a_derived_id()
    {
        // [SCENARIO] C60 (c)
        var kernel = C50Kernel();

        AssertRefusedList(kernel, SchedulerRun(Nov(1), [Refusal(Ct8, CustomerBlocked)], contractCode: Ct8), RuleFromScheduler);
    }

    [Fact]
    public void C60d_two_entries_for_one_code_an_entry_without_errors_or_51_entries_are_an_invalid_list()
    {
        // [SCENARIO] C60 (d)
        var kernel = C50Kernel();

        AssertRefusedList(kernel, SchedulerRun(Nov(1), [Refusal(Ct8, CustomerBlocked), Refusal(Ct8, CustomerBlocked)]), RuleInvalid);
        AssertRefusedList(kernel, SchedulerRun(Nov(1), [Refusal(Ct8)]), RuleInvalid);
        AssertRefusedList(kernel, SchedulerRun(Nov(1), [.. Enumerable.Range(1, 51).Select(n => Refusal(Code2("CT-E", n), CustomerBlocked))]), RuleInvalid);
    }

    [Fact]
    public void C60d_exactly_50_entries_are_a_valid_list()
    {
        // The bound is "more than 50" (decision 4); 50 listed codes that are not contracts are ignored (decision 2).
        var kernel = NewKernel(Ct1Contract());

        var result = Try(kernel, SchedulerRun(Nov(1), [.. Enumerable.Range(1, 50).Select(n => Refusal(Code2("CT-E", n), CustomerBlocked))]));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Empty(EventsOf<ContractBillingRefused>(result));
    }

    [Fact]
    public void C60e_a_client_run_without_refused_is_atomic_as_today()
    {
        // [SCENARIO] C60 (e)
        var kernel = C50Kernel();
        var before = Snapshot(kernel);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(Run(Nov(1))));

        Refused(result, SalesErrors.CustomerBlocked, "customerId");
        Assert.Equal(before, Snapshot(kernel));
        Assert.Empty(Refusals(kernel));
    }

    private const string BogusList = """[{"code":"CT-1","errors":[{"code":"x.bogus","field":null,"rule":null,"args":null,"suggestedCommand":null}]}]""";

    [Fact]
    public async Task C60f_a_schedule_whose_arguments_name_refused_is_saved_and_the_input_overwrites_the_list_with_its_own()
    {
        // [SCENARIO] C60 (f), first schedule: {"refused":[CT-1 …]} is saved; at the occurrence the pre-check's list replaces
        // it, so CT-1 is billed and CT-8 is the one listed.
        var kit = RefusalKit.StartWith("{\"refused\":" + BogusList + "}", Ct1Contract(), Ct8Contract(), Block(CustomerE));
        Assert.Contains("refused", kit.Kernel.State<ScheduleState>(Schedules.Record(Company, Schedule))!.Steps[0].Arguments.GetRawText(), StringComparison.Ordinal);

        var report = await kit.TickAsync(Nov(1));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        var listed = Assert.Single(kit.RunOf(Nov(1)).Refused!);
        Assert.Equal(Ct8, listed.Code);
        AssertErrors([CustomerBlocked], listed.Errors);
        Assert.Equal([(Ct1, Nov(1), "SI-1")], Invoiced(kit.Kernel));
        Assert.Equal(Ct8, Assert.Single(Refusals(kit.Kernel)).Code);
    }

    [Fact]
    public async Task C60f_a_schedule_for_one_contract_naming_refused_runs_with_refused_null_and_is_atomic()
    {
        // [SCENARIO] C60 (f), second schedule: {"contractCode":"CT-8","refused":[…]}: the input sets refused to null.
        var kit = RefusalKit.StartWith("{\"contractCode\":\"CT-8\",\"refused\":" + BogusList + "}", Ct1Contract(), Ct8Contract(), Block(CustomerE));

        var report = await kit.TickAsync(Nov(1));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == SalesErrors.CustomerBlocked && e.Field == "customerId");
        Assert.DoesNotContain(report.Errors, e => e.Code == ContractErrors.RefusedListSchedulerOnly);
        Assert.Empty(kit.Spy.Simulated);
        Assert.Empty(Refusals(kit.Kernel));
        Assert.Equal(0L, LastInvoiceNo(kit.Kernel));
    }

    [Fact]
    public async Task C60f_the_input_sets_refused_to_null_for_a_run_for_one_contract()
    {
        var kit = RefusalKit.StartWith(null, Ct1Contract(), Ct8Contract(), Block(CustomerE));
        var step = new RunContractBilling(DerivedId(), default, Ct8, [Refusal(Ct1, CustomerBlocked)]);

        var result = await kit.PrepareAsync(Nov(1), step);

        var command = Assert.IsType<RunContractBilling>(result.Command);
        Assert.Equal((step.CommandId, Nov(1), (string?)Ct8), (command.CommandId, command.BillingDate, command.ContractCode));
        Assert.Null(command.Refused);
        Assert.Empty(kit.Spy.Simulated);
    }

    // ---- C61 ----------------------------------------------------------------------------------------------------------

    /// <summary>The shape of <c>contract.run-billing</c> before #304, for its canonical JSON (the fingerprint).</summary>
    private sealed record RunBillingBefore304(Guid CommandId, DateOnly BillingDate, string? ContractCode = null) : Command(CommandId);

    /// <summary>The shape of <c>contract.billing-run-completed</c> before #304.</summary>
    private sealed record RunCompletedBefore304(DateOnly BillingDate, string? ContractCode, int Invoiced, int Remaining) : Event;

    [Fact]
    public async Task C61_with_nobody_refused_the_command_and_the_run_event_read_exactly_as_before()
    {
        // [SCENARIO] C61
        var kit = RefusalKit.Start(Ct1Contract());

        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(1))).Outcome);

        var run = kit.RunOf(Nov(1));
        Assert.Null(run.Refused);
        Assert.DoesNotContain("refused", Json(run), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Json(new RunBillingBefore304(run.CommandId, run.BillingDate, run.ContractCode)), Json(run));
        Assert.Equal(["contract.run-billing", "sales.post-invoice", "schedule.record-run"], kit.Audited(Nov(1)).Select(a => a.CommandName).ToArray());

        var completed = Assert.Single(LoggedEvents<ContractBillingRunCompleted>(kit.Kernel));
        Assert.Null(completed.Refused);
        Assert.Equal(Json(new RunCompletedBefore304(Nov(1), null, 1, 0)), Json(completed));
        Assert.Empty(kit.RunAuditOf(Nov(1)).Warnings);
    }

    [Fact]
    public void C61_a_client_command_without_refused_keeps_its_fingerprint()
    {
        var id = Guid.NewGuid();

        Assert.Equal(Json(new RunBillingBefore304(id, Nov(1), Ct1)), Json(new RunContractBilling(id, Nov(1), Ct1)));
        Assert.Equal(Json(new RunBillingBefore304(id, Nov(1))), Json(new RunContractBilling(id, Nov(1))));
    }

    // ---- C62, C63 -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task C62_a_contract_fixed_between_pre_check_and_commit_is_not_billed_that_day_and_its_refusal_is_recorded_as_listed()
    {
        // [SCENARIO] C62
        var kit = RefusalKit.Start(Ct1Contract(), Ct8Contract(), Block(CustomerE));
        var input = new ChangingAfterPrepare(kit.Input(), () => kit.Do(Unblock(CustomerE)));

        var report = await kit.TickAsync(Nov(1), input);

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal([(Ct1, Nov(1), "SI-1")], Invoiced(kit.Kernel));
        var refused = Assert.Single(Refusals(kit.Kernel));
        Assert.Equal((Ct8, Nov(1), Nov(1)), (refused.Code, refused.PeriodStart, refused.BillingDate));
        AssertErrors([CustomerBlocked], refused.Errors);
        Assert.NotNull(Billing(kit.Kernel, Ct8)!.Refusal);

        Assert.Equal(ScheduleRunOutcome.Succeeded, (await kit.TickAsync(Nov(2))).Outcome);

        Assert.Equal((Ct8, Nov(1), "SI-2"), Invoiced(kit.Kernel)[^1]);
        Assert.Null(Billing(kit.Kernel, Ct8)!.Refusal);
        AssertGapless(kit.Kernel, 2);
    }

    [Fact]
    public async Task C63_a_contract_broken_between_pre_check_and_commit_refuses_the_occurrence_whole_and_the_next_day_lists_it()
    {
        // [SCENARIO] C63
        var kit = RefusalKit.Start(Ct1Contract(), Ct8Contract());
        var input = new ChangingAfterPrepare(kit.Input(), () => kit.Do(Block(CustomerE)));

        var report = await kit.TickAsync(Nov(1), input);

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == SalesErrors.CustomerBlocked && e.Field == "customerId");
        Assert.Equal([Ct1, Ct8], kit.Spy.SimulatedCodes().Order(StringComparer.Ordinal).ToArray());
        AssertGapless(kit.Kernel, 0);
        Assert.Null(Billing(kit.Kernel, Ct1));
        Assert.Empty(Refusals(kit.Kernel));

        var next = await kit.TickAsync(Nov(2));

        Assert.Equal(ScheduleRunOutcome.Succeeded, next.Outcome);
        Assert.Equal(Ct8, Assert.Single(kit.RunOf(Nov(2)).Refused!).Code);
        Assert.Equal([(Ct1, Nov(1), "SI-1")], Invoiced(kit.Kernel));
        Assert.Equal(Nov(2), Invoice(kit.Kernel, "SI-1").PostingDate);
        var refused = Assert.Single(Refusals(kit.Kernel));
        Assert.Equal((Ct8, Nov(1), Nov(2)), (refused.Code, refused.PeriodStart, refused.BillingDate));
    }

    // ---- C66 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void C66_a_run_for_ct_8_only_and_bill_period_stay_atomic_and_record_nothing()
    {
        // [SCENARIO] C66 (a person)
        var kernel = C50Kernel();
        var before = Snapshot(kernel);

        Refused(kernel.Execute(TestContexts.Default, CommandPlan.Of(Run(Nov(1), Ct8))), SalesErrors.CustomerBlocked, "customerId");
        Refused(kernel.Execute(TestContexts.Default, CommandPlan.Of(BillPeriod(Ct8, Nov(1), Nov(1)))), SalesErrors.CustomerBlocked, "customerId");

        Assert.Equal(before, Snapshot(kernel));
        Assert.Empty(Refusals(kernel));
    }

    [Fact]
    public async Task C66_a_schedule_for_ct_8_only_is_not_pre_checked_and_its_occurrence_is_refused()
    {
        var kit = RefusalKit.StartWith("""{"contractCode":"CT-8"}""", Ct1Contract(), Ct8Contract(), Block(CustomerE));

        var report = await kit.TickAsync(Nov(1));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == SalesErrors.CustomerBlocked && e.Field == "customerId");
        Assert.Empty(kit.Spy.Simulated);
        Assert.Empty(Refusals(kit.Kernel));
        Assert.Null(Billing(kit.Kernel, Ct8));
    }

    // ---- C67 ----------------------------------------------------------------------------------------------------------

    /// <summary>The refusal <c>sales.post-invoice</c> gets on <paramref name="date"/> in this state: what the run's own check must give, on <c>billingDate</c>.</summary>
    private static TypedError SalesPeriodRefusal(InMemoryKernel kernel, DateOnly date, string code)
    {
        var invoice = new PostSalesInvoice(Id(), CustomerC, date, [new SalesLine("Probe", 1m, 1m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]);
        return Assert.Single(kernel.Simulate(TestContexts.Default, CommandPlan.Of(invoice)).Errors, e => e.Code == code);
    }

    private static void AssertSameRefusal(TypedError expected, TypedError actual)
    {
        Assert.Equal((expected.Code, "billingDate", expected.Rule, expected.Suggestion?.Command), (actual.Code, actual.Field, actual.Rule, actual.Suggestion?.Command));
        Assert.Equal(ArgsOf(expected.Args), ArgsOf(actual.Args));
        Assert.Contains("date=2026-11-01", ArgsOf(actual.Args));
        Assert.Contains("from=2026-11-01", ArgsOf(actual.Args));
        Assert.Contains("to=2026-11-30", ArgsOf(actual.Args));
    }

    [Fact]
    public async Task C67_with_november_closed_the_input_simulates_nothing_and_the_run_refuses_from_its_own_check_on_billing_date()
    {
        // [SCENARIO] C67, closed.
        var kit = RefusalKit.Start(Ct1Contract(), Ct8Contract(), Block(CustomerE), new ClosePeriod(Id(), Nov(1)));
        var expected = SalesPeriodRefusal(kit.Kernel, Nov(1), PeriodErrorCodes.Closed);
        var input = new CapturingInput(kit.Input());

        var report = await kit.TickAsync(Nov(1), input);

        Assert.Empty(kit.Spy.Simulated);
        var prepared = Assert.IsType<RunContractBilling>(Assert.Single(input.Results).Command);
        Assert.Null(prepared.Refused);
        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        AssertSameRefusal(expected, Assert.Single(report.Errors));
        Assert.Empty(Refusals(kit.Kernel));
        AssertGapless(kit.Kernel, 0);
    }

    [Fact]
    public void C67_a_derived_run_with_a_list_into_a_closed_period_records_no_refusal()
    {
        // Decision 6: the period check comes before anything else, so no contract is recorded as refused.
        var kernel = C50Kernel(new ClosePeriod(Id(), Nov(1)));
        var expected = SalesPeriodRefusal(kernel, Nov(1), PeriodErrorCodes.Closed);
        var before = Snapshot(kernel);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(SchedulerRun(Nov(1), [Refusal(Ct8, CustomerBlocked)])));

        AssertSameRefusal(expected, Refused(result, PeriodErrorCodes.Closed, "billingDate"));
        Assert.Single(result.Errors);
        Assert.DoesNotContain(result.Steps, s => s.Command is PostSalesInvoice);
        Assert.Equal(before, Snapshot(kernel));
    }

    [Fact]
    public async Task C67_soft_closed_allowing_sales_post_invoice_runs_as_c50()
    {
        // [SCENARIO] C67, soft-closed.
        var kit = RefusalKit.Start(Ct1Contract(), Ct8Contract(), Block(CustomerE), new SoftClosePeriod(Id(), Nov(1), ["sales.post-invoice"]));

        var report = await kit.TickAsync(Nov(1));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal([Ct1, Ct8], kit.Spy.SimulatedCodes().Order(StringComparer.Ordinal).ToArray());
        Assert.Equal([(Ct1, Nov(1), "SI-1")], Invoiced(kit.Kernel));
        Assert.Equal(Ct8, Assert.Single(Refusals(kit.Kernel)).Code);
        JsonEqual(new ContractBillingRunCompleted(Nov(1), null, 1, 0, 1), Assert.Single(LoggedEvents<ContractBillingRunCompleted>(kit.Kernel)));
    }

    [Fact]
    public void C67_soft_closed_not_allowing_sales_post_invoice_refuses_on_billing_date_with_soft_closed()
    {
        var kernel = C50Kernel(new SoftClosePeriod(Id(), Nov(1), ["finance.post-journal"]));
        var expected = SalesPeriodRefusal(kernel, Nov(1), PeriodErrorCodes.SoftClosed);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(SchedulerRun(Nov(1), [Refusal(Ct8, CustomerBlocked)])));

        AssertSameRefusal(expected, Refused(result, PeriodErrorCodes.SoftClosed, "billingDate"));
        Assert.Empty(Refusals(kernel));
    }

    [Fact]
    public async Task C67_with_nothing_due_a_closed_period_does_not_matter_and_the_run_is_accepted_with_no_event()
    {
        // [SCENARIO] C67, nothing due: CT-1 billed for November, CT-8 bills from 1 Dec, then November closed; run 2 Nov.
        var kit = RefusalKit.Start(Ct1Contract(), Ct8Contract(), Block(CustomerE));
        kit.Do(Run(Nov(1), Ct1), new UpdateContract(Id(), Ct8, BillFrom: Optional.Of((DateOnly?)Dec(1))), new ClosePeriod(Id(), Nov(1)));
        var contractEvents = kit.Kernel.Log.Count(e => e.Stream.Category.StartsWith("contracts.", StringComparison.Ordinal));

        var report = await kit.TickAsync(Nov(2));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Empty(report.Errors);
        Assert.Equal(contractEvents, kit.Kernel.Log.Count(e => e.Stream.Category.StartsWith("contracts.", StringComparison.Ordinal)));
        Assert.Empty(Refusals(kit.Kernel));
        AssertGapless(kit.Kernel, 1);
    }

    [Fact]
    public void C67_period_not_open_refuses_on_billing_date_too()
    {
        // Decision 6 lists period.not-open: a billing date in a year that has no periods (2027 is not open).
        var kernel = NewKernel(Ct1Contract());
        var expected = SalesPeriodRefusal(kernel, D(2027, 1, 1), PeriodErrorCodes.NotOpen);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(Run(D(2027, 1, 1))));

        var error = Refused(result, PeriodErrorCodes.NotOpen, "billingDate");
        Assert.Equal((expected.Rule, expected.Suggestion?.Command), (error.Rule, error.Suggestion?.Command));
        Assert.Equal(ArgsOf(expected.Args), ArgsOf(error.Args));
        Assert.DoesNotContain(result.Steps, s => s.Command is PostSalesInvoice);
    }
}

/// <summary>Spec contracts C65 on PostgreSQL (needs Docker): two schedule workers run the same occurrence at the same moment.</summary>
public sealed class RefusedContractPostgresTests(ContractsPostgres postgres) : IClassFixture<ContractsPostgres>
{
    [Fact]
    public async Task C65_two_workers_running_the_1_november_occurrence_commit_one_plan_and_record_one_refusal()
    {
        // [SCENARIO] C65
        var clock = new ManualClock(Created);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), ScheduledModules(), new PostgresKernelOptions { Time = clock }, Ct);
        Command[] givens = [NewCompany(), ApplyPack(), CustomerCCommand(), CustomerDCommand(), CustomerECommand(), Ct1Contract(), Ct8Contract(), Block(CustomerE), BillingSchedule()];
        foreach (var command in givens)
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, Json(given.Errors));
        }

        ScheduleRunner Worker() => new(pg, pg.Catalog, pg, pg, new AllowingPrincipals(), clock, [new ContractBillingInput(() => pg)]);
        var workers = new[] { Worker(), Worker() };
        clock.Now = At0600(Nov(1)).AddSeconds(30);
        using var start = new Barrier(2);

        var reports = await Task.WhenAll(workers.Select(w => Task.Run(
            async () =>
            {
                start.SignalAndWait(Ct);
                return await w.RunDueAsync(Tenant, Ct);
            },
            Ct)));

        // Either way the other worker writes and records nothing: one SI-1, one contract.billing-refused.
        Assert.Equal(1L, await pg.LastSequenceAsync(Company, SalesNumberSeries.Invoice, Ct));
        Assert.Single(await pg.ReadJournalAsync(Ct));
        var ct8 = await pg.ReadStreamAsync(Tenant, ContractStreams.Billing(Company, Ct8), Ct);
        Assert.Single(ct8, e => e.Event is ContractBillingRefused);
        var ct1 = await pg.ReadStreamAsync(Tenant, ContractStreams.Billing(Company, Ct1), Ct);
        Assert.Single(ct1, e => e.Event is ContractPeriodInvoiced);
        Assert.Single(await pg.ReadStreamAsync(Tenant, ContractStreams.Run(Company, Nov(1)), Ct), e => e.Event is ContractBillingRunCompleted);
        var all = reports.SelectMany(r => r).ToArray();
        Assert.Contains(all, r => r.Outcome == ScheduleRunOutcome.Succeeded);
        Assert.All(all, r => Assert.True(
            r.Outcome == ScheduleRunOutcome.Succeeded || r.Errors.Any(e => e.Code == KernelErrorCodes.CommandIdReused),
            $"The other worker must find the stored result or be refused {KernelErrorCodes.CommandIdReused}; got {r.Outcome} {Json(r.Errors)}"));
        var open = await pg.StateAsync<ContractBillingState>(ContractStreams.Billing(Company, Ct8), Ct);
        Assert.Equal((Nov(1), Nov(1)), (open!.Refusal!.FirstBillingDate, open.Refusal.LatestBillingDate));
    }
}
