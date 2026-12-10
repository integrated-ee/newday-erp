using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using Npgsql;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD52 (review B2 of #51): payments keep no natural person's name in plaintext.
/// A payment's and an open item's party name are sealed for the party's own subject (the subject its party reference
/// names) or not stored and named at read time; either way they read as the placeholder once the party is erased, and
/// no table holds them. PD47's scan runs with every shipped module installed (<c>Distribution.Modules()</c>), so a
/// module that copies a person's name unsealed - payments, projects, documents, anything - is caught.
/// </summary>
public sealed class PersonalDataPaymentsTests(PaymentsPostgres postgres) : IClassFixture<PaymentsPostgres>
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private const string MName = "Mari Maasikas";

    private const string MAddress = "Kase 1, Tartu";

    private static readonly Guid M = new("00000000-0000-4000-8000-00000000c0e2");

    private static readonly Guid W = new("00000000-0000-4000-8000-00000000d0e2");

    private static readonly Guid Mc = new("00000000-0000-4000-8000-00000000c0e3");

    private static readonly Guid Mr = new("00000000-0000-4000-8000-00000000a0e2");
    private static readonly Guid MrEntry = new("00000000-0000-4000-8000-00000000e0e2");

    /// <summary>The time line of M as a resource on SI-2: the role text in <c>description</c>, the name in <c>personText</c> (#508).</summary>
    private const string MrRoleText = "2026-11-05 Konsultant: Checkout page";
    private const string MrNameText = "2026-11-05 Mari Maasikas: Checkout page";

    /// <summary>The person who sets up and bills, with the reason the override needs (#508 decision 4).</summary>
    private static readonly CommandContext Owner = TestContexts.Default with { Provenance = new Provenance("Client asks for names") };

    private static readonly DateTimeOffset Start = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset AfterRetention = new(2034, 1, 1, 9, 0, 0, TimeSpan.Zero);

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static CommandContext Person(Clock clock) =>
        TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now };

    /// <summary>Private customer M (no registration or VAT number), SI-1 to M, and PR-1 from M for the full amount, not applied: M's balance is zero, both items open.</summary>
    private static Command[] CustomerPaysUnapplied() =>
    [
        NewCompany(), ApplyPack(),
        new CreateCustomer(Id(), M, MName, EstonianPostingGroups.Domestic, 14, null, null, MAddress, PartyVatTreatment.Domestic),
        new PostSalesInvoice(Id(), M, Nov5, [Line(1m, 100.00m)]),
        new RecordReceivedPayment(Id(), M, Nov10, Bank, 124.00m),
    ];

    /// <summary>
    /// <see cref="CustomerPaysUnapplied"/>, then M as a vendor (W, a sole trader without codes) with PI-1 paid by PM-1, as a
    /// project resource (R) with a time entry, and as a CRM contact person.
    /// </summary>
    private static Command[] EveryModuleNamesM() =>
    [
        .. CustomerPaysUnapplied(),
        new CreateVendor(Id(), W, MName, EstonianPostingGroups.Domestic, 14, null, null, MAddress, VatTreatment: PartyVatTreatment.Domestic),
        new PostPurchaseInvoice(Id(), W, "A-1", Nov5, Nov5, [new PurchaseLine("Paper", 1m, 10.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)]),
        new RecordMadePayment(Id(), W, Nov10, Bank, 12.40m, Applications: [Apply("PI-1")]),
        new CreateCalendar(Id(), "STANDARD", "Standard week", [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday], 8m, EstonianHolidays.SetCode),
        new CreateResourceRole(Id(), "CONS", "Konsultant"), // #508: PD52 gains a time-and-expense invoice under name
        new CreateResource(Id(), Mr, MName, 30.00m, 80.00m, "STANDARD", RoleCode: "CONS"),
        new CreateProject(Id(), "WEB-1", "Web shop", M, BillingMethod.TimeAndMaterials, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, [new ProjectTask("DEV", "Development")]),
        new RecordProjectTime(Id(), MrEntry, "WEB-1", "DEV", Mr, Nov5, 2m, "Checkout page"),
        new SetProjectInvoiceLinePerson(Id(), "WEB-1", InvoiceLinePerson.Name),
        new ApproveProjectEntries(Id(), [MrEntry]),
        new InvoiceProjectTimeAndExpenses(Id(), "WEB-1", Nov10, Nov10),
        new RecordReceivedPayment(Id(), M, Nov10, Bank, 198.40m), // SI-2 (2 h × 80.00 + 24 %) paid: M's balance is zero again
        new CreateContact(Id(), Mc, ContactKind.Person, MName, Email: "mari.maasikas@example.test", Address: MAddress),
    ];

    private static ErasePersonalData EraseEveryM() => new(
        Id(),
        [
            new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, M),
            new PersonalDataSubjectRef(PurchaseStreams.VendorPartyKind, W),
            new PersonalDataSubjectRef(ProjectReadNames.Resource, Mr),
            new PersonalDataSubjectRef("contact", Mc),
        ]);

    [Fact]
    public void PD52_an_open_items_party_name_reads_erased_once_the_customer_is_erased()
    {
        // [SCENARIO] PD52 (in memory): SI-1 and PR-1 of private customer M are listed under M's name; after M's full
        // erasure (1 Jan 2034, balance zero) both rows read the placeholder: the party name is M's personal data, not a
        // plaintext copy outside M's keys.
        var clock = new Clock(Start);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        Given(kernel, TestContexts.Default, CustomerPaysUnapplied());
        Assert.Equal([("PR-1", MName), ("SI-1", MName)], OpenItemReads.All(kernel, OpenItemReads.Filters(M)).Select(r => (r.Number, r.PartyName)).Order());

        clock.Now = AfterRetention;
        var erased = kernel.Execute(Person(clock), CommandPlan.Of(new ErasePersonalData(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, M)])));

        Assert.True(erased.Committed, Json(erased.Errors));
        Assert.Equal([("PR-1", Erased), ("SI-1", Erased)], OpenItemReads.All(kernel, OpenItemReads.Filters(M)).Select(r => (r.Number, r.PartyName)).Order());
    }

    [Fact]
    public async Task PD52_with_every_shipped_module_no_table_holds_a_natural_persons_name_or_address_before_or_after_erasure()
    {
        // [SCENARIO] PD52, PD47 and PD8 with Distribution.Modules(): M is a customer paid by PR-1, a vendor paid by PM-1,
        // a project resource with a time entry billed under name (SI-2, #508) and a CRM contact. No table holds "maasikas"
        // or M's address in any case;
        // after M is erased under all four kinds (1 Jan 2034), still none, and the journal still balances.
        var clock = new Clock(Start);
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(
            connectionString,
            global::NewDay.Server.Distribution.Modules(),
            new PostgresKernelOptions { Time = clock, ErasureLog = new InMemoryPersonalDataErasureLog() },
            Ct);
        foreach (var command in EveryModuleNamesM())
        {
            var given = await pg.ExecuteAsync(Owner, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        await pg.ReadModels.CatchUpAsync(Ct);
        var before = new List<string>();
        foreach (var needle in new[] { "maasikas", MAddress })
        {
            before.AddRange((await TablesContainingAsync(connectionString, needle)).Select(t => $"'{needle}' in {t}"));
        }

        Assert.True(before.Count == 0, "Plaintext before erasure:\n" + string.Join("\n", before));

        clock.Now = AfterRetention;
        var erased = await pg.ExecuteAsync(Person(clock), CommandPlan.Of(EraseEveryM()), Ct);
        Assert.True(erased.Committed, Json(erased.Errors));
        await pg.ReadModels.CatchUpAsync(Ct);

        var after = new List<string>();
        foreach (var needle in new[] { "maasikas", MAddress })
        {
            after.AddRange((await TablesContainingAsync(connectionString, needle)).Select(t => $"'{needle}' in {t}"));
        }

        Assert.True(after.Count == 0, "Plaintext after erasure:\n" + string.Join("\n", after));
        Assert.All(await pg.ReadJournalAsync(Ct), p => Assert.Equal(0m, p.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
    }

    [Fact]
    public async Task PD52_after_the_resources_erasure_during_retention_the_invoice_line_reads_its_fallback_text_and_the_restricted_export_holds_the_name()
    {
        // [SCENARIO] PD52 as extended by invoice-line-person-names (#508): SI-2 bills M's time under name; M is erased as a
        // resource on 1 Feb 2027, while SI-2 is kept.
        var clock = new Clock(Start);
        var kernel = new InMemoryKernel(
            ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        foreach (var command in EveryModuleNamesM())
        {
            var given = kernel.Execute(Owner, CommandPlan.Of(command));
            Assert.True(given.Committed, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        var line = Assert.Single(kernel.State<SalesInvoiceState>(SalesStreams.Invoice(TestContexts.Default.Company, "SI-2"))!.Invoice.Lines);
        Assert.Equal((MrRoleText, MrNameText), (line.Description, line.PersonText?.Text));

        clock.Now = new DateTimeOffset(2027, 2, 1, 9, 0, 0, TimeSpan.Zero);
        var erased = kernel.Execute(Person(clock), CommandPlan.Of(new ErasePersonalData(Id(), [new PersonalDataSubjectRef(ProjectReadNames.Resource, Mr)])));
        Assert.True(erased.Committed, Json(erased.Errors));
        Assert.NotNull(Assert.IsType<PersonalDataErased>(Assert.Single(erased.Events).Event).RestrictedUntil);

        line = Assert.Single(kernel.State<SalesInvoiceState>(SalesStreams.Invoice(TestContexts.Default.Company, "SI-2"))!.Invoice.Lines);
        Assert.Equal(Erased, line.PersonText?.Text);
        Assert.Equal(MrRoleText, SalesLineText.Display(line.Description, line.PersonText));
        var subject = new PersonalDataSubject(ProjectReadNames.Resource, Mr);
        var restricted = await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [subject], includeRestricted: true, Ct);
        Assert.Contains(restricted.Items, i => i.Value == MrNameText && i.Restricted);
        var ordinary = await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [subject], includeRestricted: false, Ct);
        Assert.DoesNotContain(ordinary.Items, i => i.Value.Contains(MName, StringComparison.Ordinal));
    }

    /// <summary>The tables whose rows contain <paramref name="needle"/> in any letter case (rows as text).</summary>
    private static async Task<IReadOnlyList<string>> TablesContainingAsync(string connectionString, string needle)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            "select format('%I.%I', table_schema, table_name) from information_schema.tables where table_type = 'BASE TABLE' and table_schema not in ('pg_catalog', 'information_schema') order by 1",
            connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                tables.Add(reader.GetString(0));
            }
        }

        var hits = new List<string>();
        foreach (var table in tables)
        {
            await using var count = new NpgsqlCommand($"select count(*) from {table} t where strpos(lower(t::text), lower(@n)) > 0", connection);
            count.Parameters.AddWithValue("n", needle);
            if ((long)(await count.ExecuteScalarAsync(Ct))! > 0)
            {
                hits.Add(table);
            }
        }

        return hits;
    }
}
