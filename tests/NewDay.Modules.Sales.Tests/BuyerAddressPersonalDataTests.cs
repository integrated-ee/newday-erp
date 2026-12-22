using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using Npgsql;
using static NewDay.Modules.Sales.Tests.BuyerAddressKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> decision 11, BA27 and BA28 (#503): a private customer's second
/// address line, region and printed line are personal data like the rest of its address. They are part of its export,
/// sealed at rest, and read <c>[erased]</c> on the customer and on its documents after its erasure. What the documents
/// then print is in NewDay.Modules.Documents.Tests, what their e-invoices hold in NewDay.Modules.EInvoicing.Tests.
/// </summary>
public sealed class BuyerAddressPersonalDataTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private static readonly Guid M = new("00000000-0000-4000-8000-0000005030c1");

    /// <summary>M's address: every text is found nowhere else in a database.</summary>
    private static readonly BuyerParts MParts = new("Kase 1", "Trepikoda Kask", "50090", "Rakvere", "Kasemaa maakond", Home);

    private const string MLine = "Kase 1, Trepikoda Kask, 50090 Rakvere, Kasemaa maakond";

    private static readonly DateTimeOffset Start = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    private static StreamId MStream => SalesStreams.Customer(Company, M);

    private static PersonalDataSubject MSubject => new(SalesStreams.CustomerPartyKind, M);

    /// <summary>M with every part (no registration or VAT number, so a natural person), SI-1, and SC-1 so that nothing is owed.</summary>
    private static Command[] Givens() =>
    [
        NewCompany(), ApplyPack(), Create(MParts, M) with { Name = "Mari Maasikas", RegistrationNumber = null, VatNumber = null },
        V1Invoice() with { CustomerId = M }, CreditMemo("SI-1", new DateOnly(2026, 11, 6)),
    ];

    private static ErasePersonalData EraseM() => new(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, M)]);

    private static CommandContext Officer(TestClock clock) =>
        TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now };

    private static InMemoryKernel MemoryKernel(TestClock clock)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        Given(kernel, TestContexts.Default, Givens());
        return kernel;
    }

    private static readonly PartySnapshot AsPosted = new("Mari Maasikas", null, null, MParts.Address, 1, MParts.PostalCode, MParts.City, Home, null, MParts.Street2, MParts.Region, MLine);

    /// <summary>The snapshot as it reads after the erasure. It is sealed as a whole, so every text of it reads erased: the printed line, and the country too (which the customer's own record keeps).</summary>
    private static readonly PartySnapshot AsErased = new(Erased, null, null, Erased, 1, Erased, Erased, Erased, null, Erased, Erased, Erased);

    [Theory]
    [InlineData("2027-02-01")] // the invoice's data is kept for the accounting duty, but ordinary reads show it erased
    [InlineData("2034-01-01")] // after retention: shredded
    public async Task BA27_after_the_erasure_the_customer_and_its_documents_read_erased_in_every_part_of_the_address(string day)
    {
        // [SCENARIO] BA27, the customer and the posted snapshots.
        var clock = new TestClock(Start);
        var kernel = MemoryKernel(clock);
        Assert.Equal(AsPosted, kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice.Customer); // guards the setup
        clock.Now = new DateTimeOffset(Day(day), new TimeOnly(9, 0), TimeSpan.Zero);

        var result = kernel.Execute(Officer(clock), CommandPlan.Of(EraseM()));

        Assert.True(result.Committed, Json(result.Errors));
        var customer = kernel.State<CustomerState>(MStream)!;
        Assert.Equal(new BuyerParts(Erased, Erased, Erased, Erased, Erased, Home), PartsOf(customer));
        var record = await PartySnapshotTests.View<CustomerView>(kernel, SalesReadNames.Customer, M.ToString("D"));
        Assert.Equal((Erased, Erased), (record.Street2, record.Region));
        Assert.Equal(AsErased, kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice.Customer);
        Assert.Equal(AsErased, kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, "SC-1"))!.CreditMemo.Customer);
    }

    [Fact]
    public async Task BA28_the_export_of_a_customer_holds_its_second_line_and_region_wherever_they_are_kept()
    {
        // [SCENARIO] BA28: in the command that gave them, in the customer's record and in the invoice's snapshot, there with
        // the printed line.
        var kernel = MemoryKernel(new TestClock(Start));

        var export = await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [MSubject], includeRestricted: false, Ct);

        (string, string)[] Held(string source, string contract, params string[] members) =>
            [.. export.Items.Where(i => i.Source == source && i.Contract == contract && members.Contains(i.Member)).Select(i => (i.Member, i.Value)).Order()];
        (string, string)[] both = [("region", MParts.Region!), ("street2", MParts.Street2!)];
        Assert.Equal(both, Held(PersonalDataSources.Command, "customer.create", "street2", "region"));
        Assert.Equal(both, Held(PersonalDataSources.Record, SalesStreams.CustomerCategory, "street2", "region"));
        Assert.Equal(
            [("customer.printedAddress", MLine), ("customer.region", MParts.Region!), ("customer.street2", MParts.Street2!)],
            Held(PersonalDataSources.Event, "sales.invoice-posted", "customer.street2", "customer.region", "customer.printedAddress"));
    }

    [Fact]
    public async Task BA27_on_postgresql_no_table_ever_holds_the_second_line_or_region_in_plain_text_and_replay_rebuilds_the_erased_state()
    {
        // [SCENARIO] Decision 11 and BA27 at rest: sealed while the customer lives (the texts are found nowhere, yet reads
        // open them), unreadable after the erasure, and the replayed state is the live one.
        var clock = new TestClock(Start);
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Time = clock, ErasureLog = new InMemoryPersonalDataErasureLog() }, Ct);
        foreach (var command in (Command[])[.. Givens(), new UpdateCustomer(Id(), M, Street2: Optional.Of("Trepikoda Lepp"), Region: Optional.Of("Lepamaa maakond"))])
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        await pg.ReadModels.CatchUpAsync(Ct);
        var customer = (await pg.StateAsync<CustomerState>(MStream, Ct))!;
        Assert.Equal(("Trepikoda Lepp", "Lepamaa maakond"), (customer.Street2, customer.Region));
        Assert.Equal(AsPosted, (await pg.StateAsync<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"), Ct))?.Invoice.Customer);
        await AssertNowhereAsync(database, "while the customer lives");

        clock.Now = new DateTimeOffset(2034, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var erased = await pg.ExecuteAsync(Officer(clock), CommandPlan.Of(EraseM()), Ct);
        Assert.True(erased.Committed, Json(erased.Errors));
        await pg.ReadModels.CatchUpAsync(Ct);

        customer = (await pg.StateAsync<CustomerState>(MStream, Ct))!;
        Assert.Equal((Erased, Erased), (customer.Street2, customer.Region));
        Assert.Equal(AsErased, (await pg.StateAsync<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"), Ct))?.Invoice.Customer);
        await AssertNowhereAsync(database, "after the erasure");
        Assert.Equal(Streams(await pg.StreamsAsync(Ct)), Streams(await pg.ReplayAsync(Ct)));
    }

    private static string Streams(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());

    /// <summary>Fails when a row of any table holds one of M's second lines or regions, alone or inside the printed line, in any letter case.</summary>
    private static async Task AssertNowhereAsync(string database, string when)
    {
        await using var connection = new NpgsqlConnection(database);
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
            foreach (var text in (string[])["trepikoda kask", "kasemaa", "trepikoda lepp", "lepamaa"])
            {
                await using var count = new NpgsqlCommand($"select count(*) from {table} t where strpos(lower(t::text), @text) > 0", connection);
                count.Parameters.AddWithValue("text", text);
                if ((long)(await count.ExecuteScalarAsync(Ct))! > 0)
                {
                    hits.Add($"{table} holds '{text}'");
                }
            }
        }

        Assert.NotEmpty(tables);
        Assert.True(hits.Count == 0, $"Plain text at rest {when}: {string.Join("; ", hits)}");
    }
}
