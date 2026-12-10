using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.Il;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md §2 and §5 (in memory): the line texts by effective value (IL13a–IL19c), the
/// billing request carrying ids and not texts (decision 6), role at build (IL25), refusal, retry and approval (IL31,
/// IL32, IL35), simulation (IL33) and stored history (IL40). Every billing command is simulated first and must agree
/// with execute (<see cref="Il.SimulateThenExecute"/>).
/// </summary>
public sealed class InvoiceLineTextTests
{
    private static readonly string[] PersonWords = ["Mari", "Maasikas", "Jaan", "Tamm", "Analüütik", "Arendaja"];

    private static PostedSalesLine[] InvoiceLines(InMemoryKernel kernel, string no = "SI-1") =>
        [.. (kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, no)) ?? throw new Xunit.Sdk.XunitException($"No invoice {no}.")).Invoice.Lines];

    // ==== IL13a–IL13c ====================================================================================================

    [Fact]
    public void IL13a_by_default_the_lines_name_the_role_and_the_request_holds_ids_not_texts()
    {
        // [SCENARIO] IL13a
        var kernel = Il.Kernel();

        var result = Bill(kernel, InvoiceWeb1());

        var invoice = Invoice(result);
        Assert.Equal("SI-1", invoice.No);
        Assert.Equal(RoleColumn, Texts(invoice.Lines));
        Assert.Equal((1529.65m, 367.12m, 1896.77m), (invoice.Net, invoice.Tax, invoice.Total));

        var request = Request(result);
        Assert.Equal(
            new[] { ("Requirements workshop", 6.5m, 80.00m), ("Taxi to client", 1m, 18.40m), ("Checkout page", 8m, 65.00m), ("Checkout page", 7.25m, 65.00m) },
            request.Lines.Select(l => (l.Description, l.Quantity, l.UnitPrice)));
        Assert.All(request.Lines, l => Assert.Null(l.PersonText));
        Assert.Equal(
            Json(new[]
            {
                new ProjectBillingLineRef(E1, ProjectEntryKind.Time, Nov2, R1),
                new ProjectBillingLineRef(X1, ProjectEntryKind.Expense, Nov2, R1),
                new ProjectBillingLineRef(E2, ProjectEntryKind.Time, Nov3, R2),
                new ProjectBillingLineRef(E3, ProjectEntryKind.Time, Nov4, R2),
            }),
            Json(request.LineRefs));
        var json = Json(request);
        Assert.All(PersonWords, w => Assert.DoesNotContain(w, json, StringComparison.OrdinalIgnoreCase));
        Assert.Contains("\"kind\":\"time\"", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"expense\"", json, StringComparison.Ordinal);

        Assert.Equal(Json(new ProjectInvoiced(Web1, "SI-1", Nov30, 1529.65m, [E1, X1, E2, E3], [])), Json(Assert.Single(Events<ProjectInvoiced>(result))));
        Assert.Equal(
            Json(new[] { E1, X1, E2, E3 }.Select(e => new ProjectEntryInvoiced(e, Web1, "SI-1", Nov30)).ToArray()),
            Json(Events<ProjectEntryInvoiced>(result).OrderBy(e => e.EntryId).ToArray()));
    }

    [Fact]
    public void IL13a_the_sales_step_carries_the_composed_lines_in_request_order()
    {
        // Decision 8: the reactor builds the sales.post-invoice step from the request; the step command's lines are the
        // composed texts (what the invoice posts), the request's lines are the entries' own descriptions.
        var result = Bill(Il.Kernel(), InvoiceWeb1());

        var post = Assert.IsType<PostSalesInvoice>(Step<PostSalesInvoice>(result).Command);
        Assert.Equal(RoleColumn, Texts(post.Lines));
        Assert.Equal(Request(result).Lines.Select(l => (l.Quantity, l.UnitPrice, l.ProductGroup, l.TaxCategory)), post.Lines.Select(l => (l.Quantity, l.UnitPrice, l.ProductGroup, l.TaxCategory)));
    }

    [Fact]
    public void IL13b_under_none_the_lines_name_nobody()
    {
        // [SCENARIO] IL13b
        var result = Bill(Il.Kernel(InvoiceLinePerson.None), InvoiceWeb1());

        Assert.Equal(NoneColumn, Texts(Invoice(result).Lines));
        Assert.All(Invoice(result).Lines, l => Assert.Null(l.PersonText));
    }

    [Fact]
    public async Task IL13c_under_name_the_name_is_in_person_text_and_the_record_shows_it()
    {
        // [SCENARIO] IL13c (in memory; the sealing at rest is in InvoiceLinePersonPostgresTests, the e-invoice in
        // NewDay.Modules.EInvoicing.Tests).
        var kernel = Il.Kernel(InvoiceLinePerson.Name);

        var result = Bill(kernel, InvoiceWeb1());

        var invoice = Invoice(result);
        Assert.Equal(NameColumn, Texts(invoice.Lines));
        AssertSubjects(invoice.Lines, NameSubjects);
        Assert.All(invoice.Lines, l => Assert.DoesNotContain("Mari", l.Description, StringComparison.Ordinal));
        Assert.All(invoice.Lines, l => Assert.DoesNotContain("Jaan", l.Description, StringComparison.Ordinal));
        var post = Assert.IsType<PostSalesInvoice>(Step<PostSalesInvoice>(result).Command);
        Assert.Equal(NameColumn, Texts(post.Lines));
        Assert.Equal(NameColumn, Texts(InvoiceLines(kernel)));

        // The request still holds no name: the reactor composed the texts.
        var json = Json(Request(result));
        Assert.All(PersonWords, w => Assert.DoesNotContain(w, json, StringComparison.OrdinalIgnoreCase));

        var view = await InvoiceLinePersonSettingsTests.View<SalesInvoiceView>(kernel, SalesReadNames.Invoice, "SI-1");
        Assert.Equal(NameDisplay, view.Lines.Select(l => l.Description));
    }

    [Fact]
    public void IL14_role_with_a_resource_without_a_role_is_date_and_description()
    {
        // [SCENARIO] IL14
        var result = Bill(Il.Kernel(InvoiceLinePerson.Role, r2Role: false), InvoiceWeb1());

        Assert.Equal(
            new (string, string?)[]
            {
                ("2026-11-02 Analüütik: Requirements workshop", null),
                ("2026-11-02 Taxi to client", null),
                ("2026-11-03 Checkout page", null),
                ("2026-11-04 Checkout page", null),
            },
            Texts(Invoice(result).Lines));
    }

    [Fact]
    public void IL15_name_with_a_resource_without_a_role_keeps_the_name_in_person_text()
    {
        // [SCENARIO] IL15
        var result = Bill(Il.Kernel(InvoiceLinePerson.Name, r2Role: false), InvoiceWeb1());

        var e2 = Invoice(result).Lines[2];
        Assert.Equal("2026-11-03 Checkout page", e2.Description);
        Assert.Equal(new LinePersonText(ProjectReadNames.Resource, R2, "2026-11-03 Jaan Tamm: Checkout page"), e2.PersonText);
    }

    [Fact]
    public void IL16_the_project_override_beats_the_company_setting_only_on_its_project()
    {
        // [SCENARIO] IL16
        var kernel = Il.Kernel(InvoiceLinePerson.Name, more: [.. App2WithE9(), Override(Web1, InvoiceLinePerson.None)]);

        var web1 = Bill(kernel, InvoiceWeb1());
        var app2 = Bill(kernel, InvoiceApp2());

        Assert.Equal("SI-1", Invoice(web1).No);
        Assert.Equal(NoneColumn, Texts(Invoice(web1).Lines));
        Assert.Equal("SI-2", Invoice(app2).No);
        var line = Assert.Single(Invoice(app2).Lines);
        Assert.Equal("2026-11-02 Arendaja: API design", line.Description);
        Assert.Equal(new LinePersonText(ProjectReadNames.Resource, R2, "2026-11-02 Jaan Tamm: API design"), line.PersonText);
    }

    [Fact]
    public void IL17_an_override_of_name_without_a_settings_record_names_only_that_project()
    {
        // [SCENARIO] IL17
        var kernel = Il.Kernel(more: [.. App2WithE9(), Override(Web1, InvoiceLinePerson.Name)]);

        var web1 = Bill(kernel, InvoiceWeb1());
        var app2 = Bill(kernel, InvoiceApp2());

        Assert.Equal(NameColumn, Texts(Invoice(web1).Lines));
        AssertSubjects(Invoice(web1).Lines, NameSubjects);
        Assert.Equal(new (string, string?)[] { ("2026-11-02 Arendaja: API design", null) }, Texts(Invoice(app2).Lines));
    }

    [Fact]
    public void IL18_a_billing_plan_line_keeps_its_description_and_has_no_line_refs()
    {
        // [SCENARIO] IL18 (the slot is not asked: InvoiceLineTextRuleTests)
        var kernel = Il.Kernel(InvoiceLinePerson.Name, more: [NewFix1()]);

        var result = Bill(kernel, InvoicePlan(Fix1, Nov30, "F1"));

        var line = Assert.Single(Invoice(result).Lines);
        Assert.Equal(("November instalment", (LinePersonText?)null), (line.Description, line.PersonText));
        var request = Request(result);
        Assert.NotNull(request.LineRefs);
        Assert.Empty(request.LineRefs);
        Assert.Equal("November instalment", Assert.Single(request.Lines).Description);
    }

    // ==== IL19: sales.post-invoice's person text checks ==================================================================

    private static SalesLine Consulting(LinePersonText? person) =>
        new("Consulting", 2m, 80.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PersonText: person);

    private static PostSalesInvoice Post(LinePersonText? person) => new(Id(), CustomerC, Nov30, [Consulting(person)]);

    [Fact]
    public async Task IL19_a_caller_typed_person_text_is_posted_as_given_and_shown()
    {
        // [SCENARIO] IL19, first case: posted, shown "Mari Maasikas, 2 h" (sealing at rest: InvoiceLinePersonPostgresTests).
        var kernel = Il.Kernel(InvoiceLinePerson.Role);
        var person = new LinePersonText(ProjectReadNames.Resource, R1, "Mari Maasikas, 2 h");

        var result = Bill(kernel, Post(person), TestContexts.Default);

        var line = Assert.Single(Invoice(result).Lines);
        Assert.Equal(("Consulting", person), (line.Description, line.PersonText));
        var view = await InvoiceLinePersonSettingsTests.View<SalesInvoiceView>(kernel, SalesReadNames.Invoice, "SI-1");
        Assert.Equal("Mari Maasikas, 2 h", Assert.Single(view.Lines).Description);
    }

    public static TheoryData<string, string, string, string> BadPersonTexts() => new()
    {
        { "Resource!", "r1", "x", "lines[0].personText.subjectKind|person-kind-valid" },
        { "resource", "empty", "x", "lines[0].personText.subjectId|person-subject-set" },
        { "resource", "unknown", "X", "lines[0].personText.subjectId|person-subject-known" },
        { "resource", "r1", "  ", "lines[0].personText.text|person-text-set" },
    };

    [Theory]
    [MemberData(nameof(BadPersonTexts))]
    public void IL19_a_bad_person_text_is_refused_and_nothing_is_written(string kind, string subject, string text, string fieldAndRule)
    {
        // [SCENARIO] IL19, the refusals.
        var kernel = Il.Kernel(InvoiceLinePerson.Role);
        var id = subject switch { "r1" => R1, "empty" => Guid.Empty, _ => new Guid("00000000-0000-4000-8000-00000000dead") };
        var before = Everything(kernel);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(Post(new LinePersonText(kind, id, text))));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((SalesErrors.PersonTextInvalid, fieldAndRule), (error.Code, error.Field + "|" + error.Rule));
        Assert.Equal(before, Everything(kernel));
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    [Fact]
    public void IL19_the_person_text_is_checked_on_every_line_not_only_the_first()
    {
        var kernel = Il.Kernel(InvoiceLinePerson.Role);
        var command = new PostSalesInvoice(Id(), CustomerC, Nov30, [Consulting(null), Consulting(new LinePersonText(ProjectReadNames.Resource, R1, " "))]);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.Equal(("lines[1].personText.text", "person-text-set"), (Assert.Single(result.Errors).Field, Assert.Single(result.Errors).Rule));
    }

    [Fact]
    public void IL19b_an_expense_never_names_its_resource_and_one_without_a_resource_has_no_person_text()
    {
        // [SCENARIO] IL19b
        var x2 = new Guid("00000000-0000-4000-8000-0000000e0b02");
        var kernel = Il.Kernel(InvoiceLinePerson.Name, more: [new RecordProjectExpense(Id(), x2, Web1, Analysis, Nov3, "Parking", 6.00m), Approve(x2)]);

        var result = Bill(kernel, InvoiceWeb1());

        var lines = Invoice(result).Lines;
        var parking = Assert.Single(lines, l => l.Description.EndsWith("Parking", StringComparison.Ordinal));
        Assert.Equal(("2026-11-03 Parking", (LinePersonText?)null), (parking.Description, parking.PersonText));
        var taxi = Assert.Single(lines, l => l.Description.EndsWith("Taxi to client", StringComparison.Ordinal));
        Assert.Equal(("2026-11-02 Taxi to client", (LinePersonText?)null), (taxi.Description, taxi.PersonText));
        var x2Ref = Assert.Single(Request(result).LineRefs!, r => r.EntryId == x2);
        Assert.Equal(new ProjectBillingLineRef(x2, ProjectEntryKind.Expense, Nov3, null), x2Ref);
    }

    [Fact]
    public async Task IL19c_a_standalone_credit_memo_posts_a_person_text_and_refuses_an_unknown_subject()
    {
        // [SCENARIO] IL19c
        var kernel = Il.Kernel(InvoiceLinePerson.Name);
        var person = new LinePersonText(ProjectReadNames.Resource, R1, "2026-10-01 Mari Maasikas: Workshop");
        PostStandaloneSalesCreditMemo Memo(LinePersonText p) => new(
            Id(), CustomerC, Nov30, "OLD-7",
            [new SalesLine("2026-10-01 Analüütik: Workshop", 2m, 80.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PersonText: p)],
            Reason: "wrong rate");

        var result = Bill(kernel, Memo(person), TestContexts.Default);

        var memo = Assert.Single(Events<SalesCreditMemoPosted>(result));
        Assert.Equal("SC-1", memo.No);
        var line = Assert.Single(memo.Lines);
        Assert.Equal(("2026-10-01 Analüütik: Workshop", person), (line.Description, line.PersonText));
        var view = await InvoiceLinePersonSettingsTests.View<SalesCreditMemoView>(kernel, SalesReadNames.CreditMemo, "SC-1");
        Assert.Equal("2026-10-01 Mari Maasikas: Workshop", Assert.Single(view.Lines).Description);

        var unknown = kernel.Execute(TestContexts.Default, CommandPlan.Of(Memo(new LinePersonText(ProjectReadNames.Resource, new Guid("00000000-0000-4000-8000-00000000dead"), "X"))));
        var error = Assert.Single(unknown.Errors);
        Assert.Equal((SalesErrors.PersonTextInvalid, "lines[0].personText.subjectId", "person-subject-known"), (error.Code, error.Field, error.Rule));
        Assert.False(unknown.Committed);
    }

    // ==== IL25: role at build ============================================================================================

    [Fact]
    public void IL25_the_role_is_read_when_the_invoice_is_built_not_at_the_entrys_date()
    {
        // [SCENARIO] IL25
        var kernel = Il.Kernel(InvoiceLinePerson.Role, more: [new UpdateResourceRole(Id(), RoleAnalyst, "Ärianalüütik")]);

        var result = Bill(kernel, InvoiceWeb1());

        Assert.Equal("2026-11-02 Ärianalüütik: Requirements workshop", Invoice(result).Lines[0].Description);
        Assert.Equal("2026-11-03 Arendaja: Checkout page", Invoice(result).Lines[2].Description);
    }

    [Fact]
    public void IL25_the_name_is_read_when_the_invoice_is_built()
    {
        // Decision 8: "a resource renamed ... after the work shows its current name".
        var kernel = Il.Kernel(InvoiceLinePerson.Name, more: [new UpdateResource(Id(), R1, Name: "Mari Mustikas")]);

        var result = Bill(kernel, InvoiceWeb1());

        Assert.Equal("2026-11-02 Mari Mustikas: Requirements workshop", Invoice(result).Lines[0].PersonText?.Text);
    }

    // ==== IL31, IL32, IL35: refusal, retry, approval =====================================================================

    [Fact]
    public void IL31_a_refused_sales_step_keeps_nothing_and_the_next_command_reads_the_setting_then()
    {
        // [SCENARIO] IL31
        var kernel = Il.Kernel(InvoiceLinePerson.Role, more: [new ClosePeriod(Id(), new DateOnly(2026, 11, 1))]);
        var before = Everything(kernel);

        var k1 = kernel.Execute(Ann, CommandPlan.Of(InvoiceWeb1()));

        Assert.False(k1.Committed);
        var refusedStep = Assert.Single(k1.Steps, s => !s.Succeeded);
        Assert.IsType<PostSalesInvoice>(refusedStep.Command);
        Assert.Contains(refusedStep.Errors, e => e.Code == "period.closed");
        Assert.Equal(before, Everything(kernel));

        Given(kernel, Ann, Settings(InvoiceLinePerson.Name));
        Given(kernel, TestContexts.SignedInNow, new ReopenPeriod(Id(), new DateOnly(2026, 11, 1)));
        var k2 = Bill(kernel, InvoiceWeb1());

        Assert.Equal("SI-1", Invoice(k2).No);
        Assert.Equal(NameColumn, Texts(Invoice(k2).Lines));
    }

    [Fact]
    public void IL32_a_retry_after_the_setting_changed_returns_the_stored_result_with_the_old_texts()
    {
        // [SCENARIO] IL32
        var kernel = Il.Kernel();
        var k1 = InvoiceWeb1();
        Bill(kernel, k1);
        Given(kernel, Ann, Settings(InvoiceLinePerson.Name));
        var before = Everything(kernel);

        var again = kernel.Execute(Ann, CommandPlan.Of(k1));

        Assert.True(again.Duplicate);
        Assert.True(again.Committed);
        Assert.Equal(RoleColumn, Texts(Invoice(again).Lines));
        Assert.Equal(before, Everything(kernel));
        Assert.Equal(RoleColumn, Texts(InvoiceLines(kernel)));
    }

    [Fact]
    public void IL35_an_approved_billing_whose_invoice_texts_changed_with_the_setting_is_stale()
    {
        // [SCENARIO] IL35 as amended by ILE21 (reactor-follow-up-policy decision 8, #562): a policy holds the agent's
        // billing for approval, and the approval stores the decided sales.post-invoice follow-up with the role texts. Ann
        // then sets name, so the texts the reactor composes now differ: Ben's approval is refused
        // approval.follow-ups-changed, nothing is posted and the approval stays pending.
        var kernel = Il.Kernel(InvoiceLinePerson.Role);
        Given(kernel, TestContexts.SignedInNow, new UpdatePolicy(Id(), [new PolicyRule("bill", ActorKind.Agent, "project.invoice-time-and-expenses", AutonomyLevel.ApprovalRequired)]));

        var held = kernel.Execute(Bot, CommandPlan.Of(InvoiceWeb1()));

        Assert.False(held.Committed);
        var approval = held.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException($"The billing was not held for approval: {Json(held.Errors)}");
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
        var stored = Assert.Single(kernel.State<ApprovalState>(Approvals.Stream(Company, approval))?.FollowUps ?? [], f => f.Command == "sales.post-invoice");
        Assert.DoesNotContain("Mari", stored.Input.GetRawText(), StringComparison.Ordinal);

        Given(kernel, Ann, Settings(InvoiceLinePerson.Name));
        var ben = TestContexts.SignedInNow with { Actor = new Actor("ben", ActorKind.Person) };
        var approved = kernel.Execute(ben, CommandPlan.Of(new ApproveApproval(Id(), approval)));

        Assert.False(approved.Committed);
        var error = Assert.Single(approved.Errors);
        Assert.Equal(("approval.follow-ups-changed", "approvalId"), (error.Code, error.Field));
        Assert.Equal(("sales.post-invoice", "changed"), (error.Args?["command"], error.Args?["change"]));
        Assert.Equal(ApprovalStatus.Pending, kernel.State<ApprovalState>(Approvals.Stream(Company, approval))?.Status);
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
        Assert.DoesNotContain(kernel.Log, e => e.Event is SalesInvoicePosted);
    }

    // ==== IL33: simulation ===============================================================================================

    public static TheoryData<string> SimulatedScenarios() => ["IL13a", "IL13b", "IL13c", "IL16"];

    [Theory]
    [MemberData(nameof(SimulatedScenarios))]
    public void IL33_the_simulation_returns_exactly_what_execute_writes_and_writes_nothing(string scenario)
    {
        // [SCENARIO] IL33 (IL24 with a bound provider: InvoiceLineTextRuleTests). SimulateThenExecute fails when the
        // simulation changed anything or disagrees with execute (events with person texts, lines, number preview, reads).
        var kernel = scenario switch
        {
            "IL13a" => Il.Kernel(),
            "IL13b" => Il.Kernel(InvoiceLinePerson.None),
            "IL13c" => Il.Kernel(InvoiceLinePerson.Name),
            _ => Il.Kernel(InvoiceLinePerson.Name, more: [Override(Web1, InvoiceLinePerson.None)]),
        };

        var (simulated, executed) = SimulateThenExecute(kernel, Ann, InvoiceWeb1());

        Assert.False(simulated.Committed);
        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Equal("SI-1", Assert.Single(simulated.Numbers).Value);
        Assert.Equal(Json(Invoice(simulated).Lines), Json(Invoice(executed).Lines));
        var expected = scenario switch { "IL13a" => RoleColumn, "IL13c" => NameColumn, _ => NoneColumn };
        Assert.Equal(expected, Texts(Invoice(simulated).Lines));
    }

    [Fact]
    public async Task IL33_simulating_under_name_creates_no_document_key_for_R1_or_R2()
    {
        // [SCENARIO] IL33, IL13c: personal-data decision 4 (a simulation creates no key).
        var keys = new InMemoryPersonalDataKeyStore();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), TimeProvider.System, keys, new InMemoryPersonalDataErasureLog());
        Given(kernel, TestContexts.Default, [.. Resources(), NewWeb1(), .. RecordMonth(), ApproveMonth(), .. Roles()]);
        Given(kernel, Ann, Settings(InvoiceLinePerson.Name));
        var r1 = new PersonalDataSubject(ProjectReadNames.Resource, R1);
        var r2 = new PersonalDataSubject(ProjectReadNames.Resource, R2);

        var simulated = kernel.Simulate(Ann, CommandPlan.Of(InvoiceWeb1()));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(NameColumn, Texts(Invoice(simulated).Lines));
        Assert.Equal(PersonalDataKeyStatus.None, await keys.StatusAsync(TestContexts.Default.Tenant, r1, PersonalDataKeyKind.Document, Ct));
        Assert.Equal(PersonalDataKeyStatus.None, await keys.StatusAsync(TestContexts.Default.Tenant, r2, PersonalDataKeyKind.Document, Ct));

        Run(kernel, InvoiceWeb1(), Ann);

        Assert.Equal(PersonalDataKeyStatus.Active, await keys.StatusAsync(TestContexts.Default.Tenant, r1, PersonalDataKeyKind.Document, Ct));
        Assert.Equal(PersonalDataKeyStatus.Active, await keys.StatusAsync(TestContexts.Default.Tenant, r2, PersonalDataKeyKind.Document, Ct));
    }

    [Fact]
    public async Task IL13a_under_role_no_document_key_is_created_for_the_resources()
    {
        // Decision 9: under role and none no name is stored anywhere in the invoice, so nothing seals for R1 or R2.
        var keys = new InMemoryPersonalDataKeyStore();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), TimeProvider.System, keys, new InMemoryPersonalDataErasureLog());
        Given(kernel, TestContexts.Default, [.. Resources(), NewWeb1(), .. RecordMonth(), ApproveMonth(), .. Roles()]);

        Run(kernel, InvoiceWeb1(), Ann);

        Assert.Equal(PersonalDataKeyStatus.None, await keys.StatusAsync(TestContexts.Default.Tenant, new PersonalDataSubject(ProjectReadNames.Resource, R1), PersonalDataKeyKind.Document, Ct));
    }

    // ==== IL40: history ==================================================================================================

    private static T Fixture<T>(string file) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)), KernelJson.Options)
        ?? throw new Xunit.Sdk.XunitException($"Fixture {file} is empty.");

    [Fact]
    public void IL40_a_billing_request_and_invoice_stored_before_508_deserialize_unchanged()
    {
        // [SCENARIO] IL40, first half: captured from main 963b1631 (J32): no lineRefs member, full old texts.
        var request = Fixture<ProjectBillingRequested>("il40-billing-requested.json");
        var invoice = Fixture<SalesInvoicePosted>("il40-invoice-posted.json");

        Assert.Null(request.LineRefs);
        Assert.Equal("2026-11-02 Mari Maasikas: Requirements workshop", request.Lines[0].Description);
        Assert.All(request.Lines, l => Assert.Null(l.PersonText));
        Assert.Equal([E1, X1, E2, E3], request.EntryIds);
        Assert.Equal(
            new[] { "2026-11-02 Mari Maasikas: Requirements workshop", "2026-11-02 Taxi to client", "2026-11-03 Jaan Tamm: Checkout page", "2026-11-04 Jaan Tamm: Checkout page" },
            invoice.Lines.Select(l => l.Description));
        Assert.All(invoice.Lines, l => Assert.Null(l.PersonText));
    }

    [Fact]
    public async Task IL40_replayed_old_events_rebuild_the_same_project_state_show_the_old_text_and_credit_it()
    {
        // [SCENARIO] IL40: the live plan's events, with the request and the invoice replaced by the stored pre-#508
        // versions, are loaded into a fresh store; folds, positions and the invoice link equal live; SI-1 shows the old
        // text with no person text; a credit memo copies it.
        var live = Il.Kernel();
        var plan = Bill(live, InvoiceWeb1());
        var oldRequest = Fixture<ProjectBillingRequested>("il40-billing-requested.json");
        var oldInvoice = Fixture<SalesInvoicePosted>("il40-invoice-posted.json");

        var store = Il.Kernel();
        foreach (var emitted in plan.Events)
        {
            Event e = emitted.Event switch
            {
                ProjectBillingRequested => oldRequest with { SalesCommandId = ((ProjectBillingRequested)emitted.Event).SalesCommandId },
                SalesInvoicePosted => oldInvoice,
                _ => emitted.Event,
            };
            store.Seed(emitted.Stream, e);
        }

        var replayed = store.Replay();
        foreach (var category in new[] { ProjectStreams.LedgerCategory, ProjectStreams.PositionCategory, ProjectStreams.EntryCategory, ProjectStreams.UnbilledCategory, ProjectStreams.InvoiceLinkCategory })
        {
            Assert.Equal(StatesOf(live, category), StatesOf(replayed, category));
        }

        var billing = replayed.State<ProjectBillingState>(ProjectStreams.Billing(Company, Request(plan).SalesCommandId));
        Assert.NotNull(billing);
        Assert.Null(billing.Request.LineRefs);
        Assert.Equal("2026-11-02 Mari Maasikas: Requirements workshop", billing.Request.Lines[0].Description);
        var lines = InvoiceLines(replayed);
        Assert.Equal("2026-11-02 Mari Maasikas: Requirements workshop", lines[0].Description);
        Assert.All(lines, l => Assert.Null(l.PersonText));
        var view = await InvoiceLinePersonSettingsTests.View<SalesInvoiceView>(replayed, SalesReadNames.Invoice, "SI-1");
        Assert.Equal("2026-11-02 Mari Maasikas: Requirements workshop", view.Lines[0].Description);

        var credit = Run(replayed, new PostSalesCreditMemo(Id(), "SI-1", Nov30, Reason: "wrong project"));
        var memo = Assert.Single(Events<SalesCreditMemoPosted>(credit));
        Assert.Equal(
            new[] { "2026-11-02 Mari Maasikas: Requirements workshop", "2026-11-02 Taxi to client", "2026-11-03 Jaan Tamm: Checkout page", "2026-11-04 Jaan Tamm: Checkout page" },
            memo.Lines.Select(l => l.Description));
        Assert.All(memo.Lines, l => Assert.Null(l.PersonText));
    }

    private static string StatesOf(InMemoryKernel kernel, string category) => Json(kernel.Streams()
        .Where(s => s.Key.Category == category)
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());
}
