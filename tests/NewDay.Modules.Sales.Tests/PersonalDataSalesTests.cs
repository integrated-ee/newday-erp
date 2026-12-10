using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD46-PD48 with the real modules (finance, sales, EU and Estonian packs): a
/// private customer M ("Mari Maasikas", no registration or VAT number, "Kase 1, Tartu") is invoiced SI-1 and credited in
/// full (balance zero). The Estonian retention (RPS §12: seven years from the end of the financial year that holds the
/// record, as the company's opened financial years say) decides between a partial erasure (master key shredded, invoice
/// data restricted) and a full one. Ledger texts never name the customer (ADR 0024 amends ADR 0009 item 4).
/// </summary>
public sealed class PersonalDataSalesTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private static readonly Guid M = new("00000000-0000-4000-8000-00000000c0e1");

    private const string MName = "Mari Maasikas";

    private const string MAddress = "Kase 1, Tartu";

    private static readonly DateTimeOffset Start = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    private static CreateCustomer NewPrivateCustomer() =>
        new(Id(), M, MName, EstonianPostingGroups.Domestic, 14, null, null, MAddress, PartyVatTreatment.Domestic);

    private static PostSalesInvoice InvoiceToM(DateOnly date) => new(Id(), M, date, [Line(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Travel")]);

    private static ErasePersonalData Erase(Guid customer) => new(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, customer)]);

    private static PersonalDataSubject MSubject => new(SalesStreams.CustomerPartyKind, M);

    private static CommandContext Person(TestClock clock) =>
        TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now };

    private static DateTimeOffset At(DateOnly day, int hour) => new(day.ToDateTime(new TimeOnly(hour, 0)), TimeSpan.Zero);

    /// <summary>Company EE (fiscal year from <paramref name="fiscalYearStart"/>, more years opened), M, SI-1 on <paramref name="invoiceDate"/> credited the next day.</summary>
    private static InMemoryKernel NewKernel(TestClock clock, DateOnly fiscalYearStart, DateOnly invoiceDate, params DateOnly[] moreYears)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        Given(kernel, TestContexts.Default, [NewCompany() with { FiscalYearStart = fiscalYearStart }, ApplyPack(), .. moreYears.Select(y => new OpenFiscalYear(Id(), y)), NewPrivateCustomer(), InvoiceToM(invoiceDate), CreditMemo("SI-1", invoiceDate.AddDays(1))]);
        return kernel;
    }

    [Theory]
    [InlineData("2026-01-01", "2026-11-05", null, "2033-12-31")]
    [InlineData("2026-07-01", "2026-11-05", null, "2034-06-30")]
    [InlineData("2026-07-01", "2027-08-10", "2027-07-01", "2035-06-30")]
    public void PD46_the_estonian_retention_ends_seven_years_after_the_financial_year_that_holds_the_record(string fiscalYearStart, string invoiceDate, string? secondYear, string retainedUntil)
    {
        // [SCENARIO] PD46: on the last day of retention the erasure (simulated) is partial, restricted until that day;
        // on the next day it is full. The third case's invoice lies in the second opened financial year.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, Day(fiscalYearStart), Day(invoiceDate), secondYear is null ? [] : [Day(secondYear)]);
        var lastDay = Day(retainedUntil);

        clock.Now = At(lastDay, 22);
        var partial = kernel.Simulate(Person(clock), CommandPlan.Of(Erase(M)));
        Assert.True(partial.Succeeded, Json(partial.Errors));
        Assert.Equal(new PersonalDataErased(SalesStreams.CustomerPartyKind, M, lastDay, lastDay), Assert.Single(partial.Events).Event);

        clock.Now = At(lastDay.AddDays(1), 9);
        var full = kernel.Execute(Person(clock), CommandPlan.Of(Erase(M)));
        Assert.True(full.Committed, Json(full.Errors));
        Assert.Equal(new PersonalDataErased(SalesStreams.CustomerPartyKind, M, lastDay.AddDays(1), null), Assert.Single(full.Events).Event);
    }

    [Fact]
    public void PD47_the_receivable_line_names_the_invoice_not_the_customer()
    {
        // [SCENARIO] PD47 (ADR 0024 amends ADR 0009 item 4): receivable "SI-1" with the customer as party; revenue and
        // tax texts unchanged. The read side renders the party's name from the party reference.
        var kernel = NewKernel(new TestClock(Start), new DateOnly(2026, 1, 1), new DateOnly(2026, 11, 5));

        var entry = Entry(kernel, "SI-1").Entry;

        Assert.Equal(new[] { "SI-1", "SI-1 Teenused", "SI-1 Standardmäär 24%" }, entry.Lines.Select(l => l.Description));
        Assert.Equal(SalesStreams.Party(M), entry.Lines[0].Party);
    }

    [Fact]
    public void PD47_after_full_erasure_the_customer_and_the_invoice_read_erased_and_the_ledger_is_unchanged()
    {
        // [SCENARIO] PD47.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, new DateOnly(2026, 1, 1), new DateOnly(2026, 11, 5));
        var journalBefore = Json(kernel.Journal.Select(p => new { p.CommandId, p.Entry }));
        clock.Now = new DateTimeOffset(2034, 1, 1, 9, 0, 0, TimeSpan.Zero);

        Assert.True(kernel.Execute(Person(clock), CommandPlan.Of(Erase(M))).Committed);

        var customer = kernel.State<CustomerState>(SalesStreams.Customer(Company, M))!;
        Assert.Equal((Erased, Erased, (string?)null, (string?)null, 14), (customer.Name, customer.Address, customer.RegistrationNumber, customer.VatNumber, customer.PaymentTermsDays));
        var invoice = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        Assert.Equal(Erased, invoice.CustomerName);
        Assert.Equal(new PartySnapshot(Erased, null, null, Erased, 1), invoice.Customer);
        Assert.Equal(("SI-1", 350.00m, 84.00m, 434.00m), (invoice.No, invoice.Net, invoice.Tax, invoice.Total));
        Assert.Equal(journalBefore, Json(kernel.Journal.Select(p => new { p.CommandId, p.Entry })));
    }

    [Fact]
    public async Task PD47_during_retention_the_invoice_data_is_restricted_not_shredded()
    {
        // [SCENARIO] PD47: on 1 Feb 2027 the customer card reads erased; the posted invoice's name and snapshot read
        // erased in ordinary reads; an export that includes restricted data still shows them (for the accounting duty).
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, new DateOnly(2026, 1, 1), new DateOnly(2026, 11, 5));
        clock.Now = new DateTimeOffset(2027, 2, 1, 9, 0, 0, TimeSpan.Zero);

        var result = kernel.Execute(Person(clock), CommandPlan.Of(Erase(M)));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(new PersonalDataErased(SalesStreams.CustomerPartyKind, M, new DateOnly(2027, 2, 1), new DateOnly(2033, 12, 31)), Assert.Single(result.Events).Event);
        Assert.Equal(Erased, kernel.State<CustomerState>(SalesStreams.Customer(Company, M))!.Name);
        Assert.Equal(Erased, kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice.CustomerName);
        var restricted = await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [MSubject], includeRestricted: true, Ct);
        Assert.Contains(restricted.Items, i => i is { Source: PersonalDataSources.Event, Contract: "sales.invoice-posted", Member: "customerName", Value: MName, Restricted: true });
        Assert.Contains(restricted.Items, i => i is { Contract: "sales.invoice-posted", Member: "customer.address", Value: MAddress, Restricted: true });
        Assert.DoesNotContain(restricted.Items, i => i.Source == PersonalDataSources.Record);
    }

    [Fact]
    public void PD48_a_company_customer_is_not_erased()
    {
        // [SCENARIO] PD48: customer C "Acme OÜ" has a registration number and no natural-person flag: legal-person.
        var clock = new TestClock(Start);
        var kernel = NewKernel(clock, new DateOnly(2026, 1, 1), new DateOnly(2026, 11, 5));
        Given(kernel, TestContexts.Default, NewCustomer());
        clock.Now = new DateTimeOffset(2034, 1, 1, 9, 0, 0, TimeSpan.Zero);

        var error = Assert.Single(kernel.Execute(Person(clock), CommandPlan.Of(Erase(CustomerC))).Errors);

        Assert.Equal((PersonalDataErrorCodes.LegalPerson, "subjects[0].id"), (error.Code, error.Field));
    }

    [Fact]
    public async Task PD47_on_postgresql_no_table_keeps_the_customer_and_replay_rebuilds_the_erased_state()
    {
        // [SCENARIO] PD47, PD31, PD32 with the real modules.
        var clock = new TestClock(Start);
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(
            connectionString,
            AllModules(),
            new PostgresKernelOptions { Time = clock, ErasureLog = new InMemoryPersonalDataErasureLog() },
            Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewPrivateCustomer(), InvoiceToM(new DateOnly(2026, 11, 5)), CreditMemo("SI-1", new DateOnly(2026, 11, 6)) })
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        await pg.ReadModels.CatchUpAsync(Ct);
        Assert.Empty(await TablesContainingAsync(connectionString, "maasikas"));
        clock.Now = new DateTimeOffset(2034, 1, 1, 9, 0, 0, TimeSpan.Zero);

        var erased = await pg.ExecuteAsync(Person(clock), CommandPlan.Of(Erase(M)), Ct);
        Assert.True(erased.Committed, Json(erased.Errors));
        await pg.ReadModels.CatchUpAsync(Ct);

        foreach (var needle in new[] { "maasikas", "kase 1, tartu" })
        {
            Assert.Empty(await TablesContainingAsync(connectionString, needle));
        }

        Assert.Equal(Erased, (await pg.StateAsync<CustomerState>(SalesStreams.Customer(Company, M), Ct))?.Name);
        Assert.All(await pg.ReadJournalAsync(Ct), p => Assert.Equal(0m, p.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
        Assert.Equal(Streams(await pg.StreamsAsync(Ct)), Streams(await pg.ReplayAsync(Ct)));
    }

    private static string Streams(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());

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
