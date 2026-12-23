using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using Npgsql;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD66-PD74, PD78, PD79 (added after the merge of integration/2026-12-02): the
/// contact details of #248 (e-mail, phone, contact person, postal code, city) on customers and vendors are sealed with the
/// party's own master key (ADR 0024 known limit), read as written while the party lives, read <c>[erased]</c> after its
/// erasure and are part of its export; the document lists sorted by party name (#245) keep only the three-letter prefix in
/// their list indexes; <c>naturalPerson</c> on an update is kept when left out and derived again when given as null; a
/// vendor.create waiting for approval keeps its stored command sealed, retries as a duplicate before and after the
/// erasure, and its approval reads erased afterwards (decision 12 (v)); PD78, PD79 (second review): find returns only
/// subjects a module knows, and a retry while the approval is pending gets the same approval back.
/// </summary>
public sealed class PersonalDataPartyDetailsTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private static readonly DateTimeOffset Start = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset AfterRetention = new(2034, 1, 1, 9, 0, 0, TimeSpan.Zero);

    // --- Test data of PD66-PD71 ------------------------------------------------------------------------------------

    private static readonly Guid M = new("00000000-0000-4000-8000-0000000660c1");
    private static readonly Guid T = new("00000000-0000-4000-8000-0000000660f1");
    private static readonly Guid A = new("00000000-0000-4000-8000-0000000660a1");
    private static readonly Guid B = new("00000000-0000-4000-8000-0000000660b1");
    private static readonly Guid U = new("00000000-0000-4000-8000-0000000660f2");

    private static readonly Guid MCreate = new("66000000-0000-4000-8000-000000000001");
    private static readonly Guid MUpdate = new("66000000-0000-4000-8000-000000000002");
    private static readonly Guid TCreate = new("66000000-0000-4000-8000-000000000003");
    private static readonly Guid TUpdate = new("66000000-0000-4000-8000-000000000004");

    private const string MName = "Mari Maasikas";
    private const string MAddress = "Kase 1";
    private const string MEmail = "mari.maasikas@example.test";
    private const string MNewEmail = "mari.m@example.test";
    private const string MPhone = "+372 5555 0101";
    private const string MContact = "Peeter Maasikas";
    private const string MPostal = "50090";
    private const string MCity = "Rakvere";
    private const string MNewCity = "Kallaste";

    private const string TName = "Tiina Tamm";
    private const string TAddress = "Lepa 3";
    private const string TEmail = "tiina.tamm@example.test";
    private const string TPhone = "+372 5555 0303";
    private const string TNewPhone = "+372 5555 0404";
    private const string TContact = "Toomas Tammeorg";
    private const string TNewContact = "Kalle Kuusemets";
    private const string TPostal = "71003";
    private const string TCity = "Viljandi";

    private const string AName = "Acme OÜ";
    private const string AContact = "Kalev Kuusik";

    private const string BName = "Aino Aasmäe";
    private const string UName = "Urmas Uba";

    /// <summary>The texts no table may hold in plaintext (postal codes are checked member by member: five digits are too short to scan for).</summary>
    private static readonly string[] Plaintexts =
    [
        "Maasikas", MAddress, MEmail, MNewEmail, MPhone, MContact, MCity, MNewCity,
        TName, TAddress, TEmail, TPhone, TNewPhone, TContact, TNewContact, TCity,
        AContact,
    ];

    /// <summary>The contact members of #248 that are personal data (country and language codes are not).</summary>
    private static readonly string[] ContactMembers = ["email", "phone", "contactName", "postalCode", "city"];

    private static IModule[] Modules() => [.. AllModules(), new PurchasingModule()];

    private static StreamId MStream => SalesStreams.Customer(Company, M);

    private static StreamId TStream => PurchaseStreams.Vendor(Company, T);

    private static StreamId AStream => SalesStreams.Customer(Company, A);

    private static PersonalDataSubject MSubject => new(SalesStreams.CustomerPartyKind, M);

    private static PersonalDataSubject TSubject => new(PurchaseStreams.VendorPartyKind, T);

    private static CreateCustomer CreateM() =>
        new(MCreate, M, MName, EstonianPostingGroups.Domestic, 14, null, null, MAddress, PartyVatTreatment.Domestic, MEmail, MPhone, MContact, MPostal, MCity, "EE", "et");

    private static UpdateCustomer UpdateM() =>
        new(MUpdate, M, Email: Optional.Of(MNewEmail), City: Optional.Of(MNewCity), PostalCode: Optional.Clear<string?>());

    private static CreateVendor CreateT() =>
        new(TCreate, T, TName, EstonianPostingGroups.Domestic, 14, null, null, TAddress, null, PartyVatTreatment.Domestic, TEmail, TPhone, TContact, TPostal, TCity, "EE", "et");

    private static UpdateVendor UpdateT() =>
        new(TUpdate, T, Phone: Optional.Of(TNewPhone), ContactName: Optional.Of(TNewContact));

    private static CreateCustomer CreateA() =>
        new(Id(), A, AName, EstonianPostingGroups.Domestic, 14, "10000001", null, "Tartu mnt 1", PartyVatTreatment.Domestic, ContactName: AContact);

    private static Command[] Givens() => [NewCompany(), ApplyPack(), CreateM(), CreateT(), CreateA(), UpdateM(), UpdateT()];

    private static ErasePersonalData EraseMAndT() =>
        new(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, M), new PersonalDataSubjectRef(PurchaseStreams.VendorPartyKind, T)]);

    private static CommandContext Person(TestClock clock) =>
        TestContexts.Default with { Actor = new Actor("dpo-1", ActorKind.Person), SignedInAt = clock.Now };

    private static InMemoryKernel MemoryKernel(TestClock clock, params Command[] givens)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()), clock, new InMemoryPersonalDataKeyStore(), new InMemoryPersonalDataErasureLog());
        Given(kernel, TestContexts.Default, givens);
        return kernel;
    }

    private async Task<(PostgresKernel Kernel, string Database)> PostgresKernelAsync(TestClock clock, params Command[] givens)
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, Modules(), new PostgresKernelOptions { Time = clock, ErasureLog = new InMemoryPersonalDataErasureLog() }, Ct);
        foreach (var command in givens)
        {
            await ExecAsync(pg, TestContexts.Default, command);
        }

        return (pg, database);
    }

    private static async Task<ExecutionResult> ExecAsync(PostgresKernel pg, CommandContext context, Command command)
    {
        var result = await pg.ExecuteAsync(context, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    // --- PD66: sealed at rest, readable while the party lives --------------------------------------------------------

    [Fact]
    public async Task PD66_on_postgresql_the_contact_details_are_sealed_at_rest_and_read_as_written()
    {
        // [SCENARIO] PD66: no table holds an e-mail, phone, contact person or city of M, T or A (any case); the stored
        // states and record versions hold each contact member as a pd1:m: value (postal codes included) and the country and
        // language codes as written; reads open them.
        var clock = new TestClock(Start);
        var (pg, database) = await PostgresKernelAsync(clock, Givens());
        await using var _ = pg;
        await pg.ReadModels.CatchUpAsync(Ct);

        var plaintext = await HitsAsync(database, Plaintexts);
        Assert.True(plaintext.Count == 0, "Plaintext at rest:\n" + string.Join("\n", plaintext));

        foreach (var (stream, versions) in new[] { (MStream, 2), (TStream, 2) })
        {
            var stored = await StoredJsonAsync(database, "stream", stream);
            AssertSealedContactMembers(stream + " (state)", Assert.Single(stored));
            var recorded = await StoredJsonAsync(database, "record_version", stream);
            Assert.Equal(versions, recorded.Count);
            Assert.All(recorded, json => AssertSealedContactMembers(stream + " (record version)", json));
        }

        var m = await pg.StateAsync<CustomerState>(MStream, Ct);
        Assert.Equal(
            (MName, MAddress, MNewEmail, MPhone, MContact, (string?)null, MNewCity, "EE", "et"),
            (m!.Name, m.Address, m.Email, m.Phone, m.ContactName, m.PostalCode, m.City, m.CountryCode, m.LanguageCode));
        var t = await pg.StateAsync<VendorState>(TStream, Ct);
        Assert.Equal(
            (TName, TAddress, TEmail, TNewPhone, TNewContact, TPostal, TCity, "EE", "et"),
            (t!.Name, t.Address, t.Email, t.Phone, t.ContactName, t.PostalCode, t.City, t.CountryCode, t.LanguageCode));
        Assert.Equal(AContact, (await pg.StateAsync<CustomerState>(AStream, Ct))?.ContactName);

        var mVersions = await pg.ReadRecordVersionsAsync(TestContexts.Default.Tenant, MStream, Ct);
        var v1 = Assert.IsType<CustomerState>(mVersions.Single(v => v.Version == 1).State);
        Assert.Equal((MEmail, MPostal, MCity), (v1.Email, v1.PostalCode, v1.City));
    }

    // --- PD67: erased --------------------------------------------------------------------------------------------------

    [Fact]
    public void PD67_after_erasure_the_contact_details_read_erased_and_the_codes_stay()
    {
        // [SCENARIO] PD67 on the in-memory kernel: M and T have no postings, so the erasure is full.
        var clock = new TestClock(Start);
        var kernel = MemoryKernel(clock, Givens());
        var aBefore = Json(kernel.State<CustomerState>(AStream));
        clock.Now = AfterRetention;

        var result = kernel.Execute(Person(clock), CommandPlan.Of(EraseMAndT()));

        Assert.True(result.Committed, Json(result.Errors));
        AssertMErased(kernel.State<CustomerState>(MStream)!, [.. kernel.RecordVersions.Where(v => v.Record == MStream)]);
        AssertTErased(kernel.State<VendorState>(TStream)!, [.. kernel.RecordVersions.Where(v => v.Record == TStream)]);
        Assert.Equal(aBefore, Json(kernel.State<CustomerState>(AStream)));
    }

    [Fact]
    public async Task PD67_on_postgresql_after_erasure_no_table_holds_the_contact_details_and_replay_equals_live()
    {
        // [SCENARIO] PD67 on PostgreSQL.
        var clock = new TestClock(Start);
        var (pg, database) = await PostgresKernelAsync(clock, Givens());
        await using var _ = pg;
        var aBefore = Json(await pg.StateAsync<CustomerState>(AStream, Ct));
        clock.Now = AfterRetention;

        var result = await pg.ExecuteAsync(Person(clock), CommandPlan.Of(EraseMAndT()), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        await pg.ReadModels.CatchUpAsync(Ct);
        AssertMErased((await pg.StateAsync<CustomerState>(MStream, Ct))!, await pg.ReadRecordVersionsAsync(TestContexts.Default.Tenant, MStream, Ct));
        AssertTErased((await pg.StateAsync<VendorState>(TStream, Ct))!, await pg.ReadRecordVersionsAsync(TestContexts.Default.Tenant, TStream, Ct));
        Assert.Equal(aBefore, Json(await pg.StateAsync<CustomerState>(AStream, Ct)));
        var plaintext = await HitsAsync(database, Plaintexts);
        Assert.True(plaintext.Count == 0, "Plaintext at rest:\n" + string.Join("\n", plaintext));
        Assert.Equal(Streams(await pg.StreamsAsync(Ct)), Streams(await pg.ReplayAsync(Ct)));
    }

    private static void AssertMErased(CustomerState state, IReadOnlyList<StoredRecordVersion> versions)
    {
        Assert.Equal(
            (Erased, Erased, Erased, Erased, Erased, (string?)null, Erased, "EE", "et"),
            (state.Name, state.Address, state.Email, state.Phone, state.ContactName, state.PostalCode, state.City, state.CountryCode, state.LanguageCode));
        Assert.Equal([1L, 2L], versions.Select(v => v.Version).Order());
        var v1 = Assert.IsType<CustomerState>(versions.Single(v => v.Version == 1).State);
        var v2 = Assert.IsType<CustomerState>(versions.Single(v => v.Version == 2).State);
        Assert.Equal((Erased, Erased, Erased, Erased, Erased, Erased, "EE", "et"), (v1.Name, v1.Email, v1.Phone, v1.ContactName, v1.PostalCode, v1.City, v1.CountryCode, v1.LanguageCode));
        Assert.Equal((Erased, Erased, (string?)null, Erased, "EE"), (v2.Email, v2.Phone, v2.PostalCode, v2.City, v2.CountryCode));
    }

    private static void AssertTErased(VendorState state, IReadOnlyList<StoredRecordVersion> versions)
    {
        Assert.Equal(
            (Erased, Erased, Erased, Erased, Erased, Erased, Erased, "EE", "et"),
            (state.Name, state.Address, state.Email, state.Phone, state.ContactName, state.PostalCode, state.City, state.CountryCode, state.LanguageCode));
        Assert.Equal([1L, 2L], versions.Select(v => v.Version).Order());
        Assert.All(versions, v =>
        {
            var s = Assert.IsType<VendorState>(v.State);
            Assert.Equal((Erased, Erased, Erased, Erased, Erased, Erased, "EE", "et"), (s.Name, s.Email, s.Phone, s.ContactName, s.PostalCode, s.City, s.CountryCode, s.LanguageCode));
        });
    }

    // --- PD68: export --------------------------------------------------------------------------------------------------

    /// <summary>Exactly what PD68 says the export of customer M holds.</summary>
    private static string[] ExpectedM()
    {
        var record = MStream.ToString();
        var create = MCreate.ToString("D");
        var update = MUpdate.ToString("D");
        (string Member, string Value)[] v1 = [("name", MName), ("address", MAddress), ("email", MEmail), ("phone", MPhone), ("contactName", MContact), ("postalCode", MPostal), ("city", MCity)];
        (string Member, string Value)[] v2 = [("name", MName), ("address", MAddress), ("email", MNewEmail), ("phone", MPhone), ("contactName", MContact), ("city", MNewCity)];
        return
        [
            .. v1.Select(i => Item(MSubject, PersonalDataSources.Command, create, null, "customer.create", i.Member, i.Value)),
            Item(MSubject, PersonalDataSources.Command, update, null, "customer.update", "email", MNewEmail),
            Item(MSubject, PersonalDataSources.Command, update, null, "customer.update", "city", MNewCity),
            Reason(MSubject, create, "customer.create"),
            Reason(MSubject, update, "customer.update"),
            .. v1.Select(i => Item(MSubject, PersonalDataSources.Record, record, 1, SalesStreams.CustomerCategory, i.Member, i.Value)),
            .. v2.Select(i => Item(MSubject, PersonalDataSources.Record, record, 2, SalesStreams.CustomerCategory, i.Member, i.Value)),
        ];
    }

    /// <summary>Exactly what PD68 says the export of vendor T holds.</summary>
    private static string[] ExpectedT()
    {
        var record = TStream.ToString();
        var create = TCreate.ToString("D");
        var update = TUpdate.ToString("D");
        (string Member, string Value)[] v1 = [("name", TName), ("address", TAddress), ("email", TEmail), ("phone", TPhone), ("contactName", TContact), ("postalCode", TPostal), ("city", TCity)];
        (string Member, string Value)[] v2 = [("name", TName), ("address", TAddress), ("email", TEmail), ("phone", TNewPhone), ("contactName", TNewContact), ("postalCode", TPostal), ("city", TCity)];
        return
        [
            .. v1.Select(i => Item(TSubject, PersonalDataSources.Command, create, null, "vendor.create", i.Member, i.Value)),
            Item(TSubject, PersonalDataSources.Command, update, null, "vendor.update", "phone", TNewPhone),
            Item(TSubject, PersonalDataSources.Command, update, null, "vendor.update", "contactName", TNewContact),
            Reason(TSubject, create, "vendor.create"),
            Reason(TSubject, update, "vendor.update"),
            .. v1.Select(i => Item(TSubject, PersonalDataSources.Record, record, 1, PurchaseStreams.VendorCategory, i.Member, i.Value)),
            .. v2.Select(i => Item(TSubject, PersonalDataSources.Record, record, 2, PurchaseStreams.VendorCategory, i.Member, i.Value)),
        ];
    }

    private static string Item(PersonalDataSubject subject, string source, string location, long? version, string contract, string member, string value) =>
        Json(new PersonalDataItem(subject, source, location, version, contract, member, value));

    /// <summary>The reason the test context gives with every command, as the export lists it (PD101).</summary>
    private static string Reason(PersonalDataSubject subject, string location, string contract) =>
        Json(new PersonalDataItem(subject, PersonalDataSources.Command, location, null, contract, "provenance.reason", TestContexts.Reason, At: Start));

    private static string[] Items(PersonalDataExportDocument export) => [.. export.Items.Select(i => Json(i)).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task PD68_the_export_of_a_customer_and_a_vendor_lists_exactly_their_contact_details_and_nothing_after_erasure()
    {
        // [SCENARIO] PD68 on the in-memory kernel.
        var clock = new TestClock(Start);
        var kernel = MemoryKernel(clock, Givens());

        Assert.Equal(ExpectedM().Order(StringComparer.Ordinal), Items(await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [MSubject], includeRestricted: false, Ct)));
        Assert.Equal(ExpectedT().Order(StringComparer.Ordinal), Items(await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [TSubject], includeRestricted: false, Ct)));

        clock.Now = AfterRetention;
        Assert.True(kernel.Execute(Person(clock), CommandPlan.Of(EraseMAndT())).Committed);

        Assert.Empty((await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [MSubject, TSubject], includeRestricted: true, Ct)).Items);
    }

    [Fact]
    public async Task PD68_on_postgresql_the_export_opens_the_sealed_contact_details_and_is_empty_after_erasure()
    {
        // [SCENARIO] PD68 on PostgreSQL: the export opens what PD66 found sealed at rest.
        var clock = new TestClock(Start);
        var (pg, _) = await PostgresKernelAsync(clock, Givens());
        await using var _k = pg;

        Assert.Equal(ExpectedM().Order(StringComparer.Ordinal), Items(await pg.ExportPersonalDataAsync(TestContexts.Default.Tenant, [MSubject], false, Ct)));
        Assert.Equal(ExpectedT().Order(StringComparer.Ordinal), Items(await pg.ExportPersonalDataAsync(TestContexts.Default.Tenant, [TSubject], false, Ct)));

        clock.Now = AfterRetention;
        var erased = await pg.ExecuteAsync(Person(clock), CommandPlan.Of(EraseMAndT()), Ct);
        Assert.True(erased.Committed, Json(erased.Errors));

        Assert.Empty((await pg.ExportPersonalDataAsync(TestContexts.Default.Tenant, [MSubject, TSubject], true, Ct)).Items);
    }

    // --- PD69: list sort partitions by party name ---------------------------------------------------------------------

    [Fact]
    public async Task PD69_document_lists_sorted_by_party_name_keep_only_the_three_letter_prefix_in_their_list_indexes()
    {
        // [SCENARIO] PD69: sales invoices and credit memos to B and M, purchase invoices and credit memos from U and T,
        // read sorted by customerName / vendorName in both directions (which builds the list indexes), then more
        // documents posted and read again (which maintains them). No partition or sort key holds a four-character piece
        // of a name; the prefixes are there; ascending puts B before M and T before U, descending is the exact reverse.
        var clock = new TestClock(Start);
        var (pg, database) = await PostgresKernelAsync(
            clock,
            NewCompany(),
            ApplyPack(),
            CreateM(),
            new CreateCustomer(Id(), B, BName, EstonianPostingGroups.Domestic, 14, null, null, "Kuuse 2", PartyVatTreatment.Domestic),
            CreateT(),
            new CreateVendor(Id(), U, UName, EstonianPostingGroups.Domestic, 14, null, null, "Tamme 4", null, PartyVatTreatment.Domestic),
            new PostSalesInvoice(Id(), M, Nov5, [Line(1m, 100.00m)]),
            new PostSalesInvoice(Id(), B, Nov5, [Line(1m, 80.00m)]),
            new PostPurchaseInvoice(Id(), T, "T-1", new DateOnly(2026, 11, 3), Nov5, [new PurchaseLine("Paper", 1m, 60.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)]),
            new PostPurchaseInvoice(Id(), U, "U-1", new DateOnly(2026, 11, 3), Nov5, [new PurchaseLine("Paper", 1m, 40.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)]));
        await using var _ = pg;

        await AssertSortedListsAsync(pg, expectCreditMemos: false);
        foreach (var command in new Command[]
        {
            CreditMemo("SI-1", new DateOnly(2026, 11, 6)),
            new PostSalesInvoice(Id(), M, new DateOnly(2026, 11, 7), [Line(2m, 10.00m)]),
            new PostPurchaseCreditMemo(Id(), "PI-1", new DateOnly(2026, 11, 6), VendorCreditMemoNo: "T-CM-1"),
            new PostPurchaseInvoice(Id(), T, "T-2", new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 7), [new PurchaseLine("Ink", 1m, 20.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)]),
        })
        {
            await ExecAsync(pg, TestContexts.Default, command);
        }

        await AssertSortedListsAsync(pg, expectCreditMemos: true);

        var entries = await ListIndexEntriesAsync(database);
        Assert.NotEmpty(entries);
        var leaks = (from entry in entries
                     from name in new[] { MName, BName, TName, UName }
                     from piece in Pieces(name)
                     where entry.Contains(piece, StringComparison.OrdinalIgnoreCase)
                     select $"'{piece}' of '{name}' in list-index entry '{entry}'").ToArray();
        Assert.True(leaks.Length == 0, "List-index entries hold more than a prefix:\n" + string.Join("\n", leaks));
        foreach (var prefix in new[] { "MAR", "AIN", "TII", "URM" })
        {
            Assert.True(entries.Any(e => e.Contains(prefix, StringComparison.Ordinal)), $"No list-index entry sorts by the prefix {prefix}: the lists sorted by party name are expected to sort by PersonalDataSortKey.Prefix.");
        }

        var plaintext = await HitsAsync(database, ["Maasikas", "Aasmäe", TName, UName]);
        Assert.True(plaintext.Count == 0, "Plaintext at rest:\n" + string.Join("\n", plaintext));
    }

    /// <summary>Every four-character piece of <paramref name="name"/> that holds a letter (the kernel's list-index check, decision 12 (e)).</summary>
    private static IEnumerable<string> Pieces(string name) =>
        Enumerable.Range(0, Math.Max(0, name.Length - 3)).Select(i => name.Substring(i, 4)).Where(p => p.Any(char.IsLetter)).Distinct();

    private static async Task AssertSortedListsAsync(PostgresKernel pg, bool expectCreditMemos)
    {
        var invoices = await ListAsync<SalesInvoiceListRow>(pg, SalesReadNames.InvoiceList, "customerName", false);
        var invoicesDown = await ListAsync<SalesInvoiceListRow>(pg, SalesReadNames.InvoiceList, "customerName", true);
        AssertPartyOrder(invoices.Select(r => r.CustomerName), BName, MName);
        Assert.Equal(invoices.Select(r => r.Number).Reverse(), invoicesDown.Select(r => r.Number));

        var purchases = await ListAsync<PurchaseInvoiceListRow>(pg, PurchaseReadNames.InvoiceList, "vendorName", false);
        var purchasesDown = await ListAsync<PurchaseInvoiceListRow>(pg, PurchaseReadNames.InvoiceList, "vendorName", true);
        AssertPartyOrder(purchases.Select(r => r.VendorName), TName, UName);
        Assert.Equal(purchases.Select(r => r.Number).Reverse(), purchasesDown.Select(r => r.Number));

        var memos = await ListAsync<SalesCreditMemoListRow>(pg, SalesReadNames.CreditMemoList, "customerName", false);
        var memosDown = await ListAsync<SalesCreditMemoListRow>(pg, SalesReadNames.CreditMemoList, "customerName", true);
        var purchaseMemos = await ListAsync<PurchaseCreditMemoListRow>(pg, PurchaseReadNames.CreditMemoList, "vendorName", false);
        var purchaseMemosDown = await ListAsync<PurchaseCreditMemoListRow>(pg, PurchaseReadNames.CreditMemoList, "vendorName", true);
        if (expectCreditMemos)
        {
            Assert.Equal(MName, Assert.Single(memos).CustomerName);
            Assert.Equal(TName, Assert.Single(purchaseMemos).VendorName);
        }
        else
        {
            Assert.Empty(memos);
            Assert.Empty(purchaseMemos);
        }

        Assert.Equal(memos.Select(r => r.Number).Reverse(), memosDown.Select(r => r.Number));
        Assert.Equal(purchaseMemos.Select(r => r.Number).Reverse(), purchaseMemosDown.Select(r => r.Number));
    }

    /// <summary>The names as written, the first party's documents before the second's, both present.</summary>
    private static void AssertPartyOrder(IEnumerable<string> names, string first, string second)
    {
        var list = names.ToArray();
        Assert.Contains(first, list);
        Assert.Contains(second, list);
        Assert.All(list, n => Assert.True(n == first || n == second, $"Unexpected party name '{n}' in a list row."));
        Assert.Equal(list.Where(n => n == first).Concat(list.Where(n => n == second)), list);
    }

    private static async Task<List<TRow>> ListAsync<TRow>(PostgresKernel pg, string query, string sortField, bool descending)
    {
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg));
        var definition = Assert.Single(pg.Catalog.Queries, q => q.Name == query);
        var request = new QueryRequest(new Dictionary<string, string>(), null, 2) { Sort = new QuerySort(sortField, descending) };
        var rows = new List<TRow>();
        for (var guard = 0; guard < 100; guard++)
        {
            var page = await definition.Read(scope, request, Ct);
            rows.AddRange(page.Rows.Cast<TRow>());
            if (page.Next is null)
            {
                return rows;
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException(query + " did not end.");
    }

    // --- PD71: naturalPerson on an update ------------------------------------------------------------------------------

    [Fact]
    public void PD71_a_customer_update_keeps_natural_person_when_left_out_and_derives_it_again_when_given_null()
    {
        // [SCENARIO] PD71: a sole trader K with a registry code, natural person true.
        var k = Guid.NewGuid();
        var clock = new TestClock(Start);
        var kernel = MemoryKernel(
            clock,
            NewCompany(),
            ApplyPack(),
            new CreateCustomer(Id(), k, "Kadri Kask FIE", EstonianPostingGroups.Domestic, 14, "10000003", null, "Kuuse 9", PartyVatTreatment.Domestic, NaturalPerson: true));
        var erase = new ErasePersonalData(Id(), [new PersonalDataSubjectRef(SalesStreams.CustomerPartyKind, k)]);
        var stream = SalesStreams.Customer(Company, k);

        Given(kernel, TestContexts.Default, new UpdateCustomer(Id(), k, City: Optional.Of("Paide")));
        clock.Now = AfterRetention;
        Assert.True(kernel.State<CustomerState>(stream)!.NaturalPerson);
        var kept = kernel.Simulate(Person(clock), CommandPlan.Of(erase));
        Assert.True(kept.Succeeded, Json(kept.Errors));

        Given(kernel, Person(clock), new UpdateCustomer(Id(), k, NaturalPerson: Optional.Clear<bool?>()));
        Assert.Null(kernel.State<CustomerState>(stream)!.NaturalPerson);
        var derived = Assert.Single(kernel.Simulate(Person(clock), CommandPlan.Of(erase)).Errors);
        Assert.Equal((PersonalDataErrorCodes.LegalPerson, "subjects[0].id"), (derived.Code, derived.Field));

        Given(kernel, Person(clock), new UpdateCustomer(Id(), k, NaturalPerson: Optional.Of(true)));
        var again = kernel.Simulate(Person(clock), CommandPlan.Of(erase));
        Assert.True(again.Succeeded, Json(again.Errors));
    }

    [Fact]
    public void PD71_a_vendor_update_keeps_natural_person_when_left_out_and_derives_it_again_when_given_null()
    {
        // [SCENARIO] PD71 for vendors.
        var k = Guid.NewGuid();
        var clock = new TestClock(Start);
        var kernel = MemoryKernel(
            clock,
            NewCompany(),
            ApplyPack(),
            new CreateVendor(Id(), k, "Kalju Kask FIE", EstonianPostingGroups.Domestic, 14, "10000004", null, "Kuuse 11", null, PartyVatTreatment.Domestic, NaturalPerson: true));
        var erase = new ErasePersonalData(Id(), [new PersonalDataSubjectRef(PurchaseStreams.VendorPartyKind, k)]);
        var stream = PurchaseStreams.Vendor(Company, k);

        Given(kernel, TestContexts.Default, new UpdateVendor(Id(), k, City: Optional.Of("Paide")));
        clock.Now = AfterRetention;
        Assert.True(kernel.State<VendorState>(stream)!.NaturalPerson);
        var kept = kernel.Simulate(Person(clock), CommandPlan.Of(erase));
        Assert.True(kept.Succeeded, Json(kept.Errors));

        Given(kernel, Person(clock), new UpdateVendor(Id(), k, NaturalPerson: Optional.Clear<bool?>()));
        Assert.Null(kernel.State<VendorState>(stream)!.NaturalPerson);
        var derived = Assert.Single(kernel.Simulate(Person(clock), CommandPlan.Of(erase)).Errors);
        Assert.Equal((PersonalDataErrorCodes.LegalPerson, "subjects[0].id"), (derived.Code, derived.Field));

        Given(kernel, Person(clock), new UpdateVendor(Id(), k, NaturalPerson: Optional.Of(true)));
        var again = kernel.Simulate(Person(clock), CommandPlan.Of(erase));
        Assert.True(again.Succeeded, Json(again.Errors));
    }

    // --- PD70, PD72-PD74: a vendor.create waiting for approval -------------------------------------------------------

    private static readonly Actor AgentActor = new("agent-1", ActorKind.Agent);

    private static readonly Actor AnnActor = new("ann", ActorKind.Person);

    /// <summary>T's texts (the postal code aside, too short to scan for).</summary>
    private static readonly string[] TPlaintexts = [TName, TAddress, TEmail, TPhone, TContact, TCity];

    /// <summary>The agent, working for Ann, with an e-mail from the vendor as its source: document-sourced party data waits for a person.</summary>
    private static CommandContext AgentFromEmail => TestContexts.Default with
    {
        Actor = AgentActor,
        OnBehalfOf = AnnActor,
        SignedInAt = null,
        Provenance = new Provenance("The vendor sent its details", [new SourceReference("email", "msg-51@vendor.example")]),
    };

    /// <summary>Ben, a person other than the one the agent works for, signed in now.</summary>
    private static CommandContext Ben(TestClock clock) =>
        TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), OnBehalfOf = null, SignedInAt = clock.Now };

    /// <summary>One kernel as the approval scenarios use it, in memory or on PostgreSQL.</summary>
    private sealed record Books(
        Func<CommandContext, CommandPlan, Task<ExecutionResult>> Execute,
        Func<Guid, Task<ApprovalState?>> Approval,
        Func<Task<VendorState?>> Vendor,
        IPersonalDataExport Export)
    {
        /// <summary>Simulates a plan (PD79).</summary>
        public required Func<CommandContext, CommandPlan, Task<ExecutionResult>> Simulate { get; init; }

        /// <summary>Every committed event, in commit order (PD79).</summary>
        public required Func<Task<IReadOnlyList<RecordedEvent>>> Log { get; init; }

        /// <summary>A customer's state (PD78).</summary>
        public required Func<Guid, Task<CustomerState?>> Customer { get; init; }
    }

    private static Books Of(InMemoryKernel kernel) => new(
        (context, plan) => Task.FromResult(kernel.Execute(context, plan)),
        id => Task.FromResult(kernel.State<ApprovalState>(Approvals.Stream(Company, id))),
        () => Task.FromResult(kernel.State<VendorState>(TStream)),
        kernel)
    {
        Simulate = (context, plan) => Task.FromResult(kernel.Simulate(context, plan)),
        Log = () => Task.FromResult(kernel.Log),
        Customer = id => Task.FromResult(kernel.State<CustomerState>(SalesStreams.Customer(Company, id))),
    };

    private static Books Of(PostgresKernel pg) => new(
        (context, plan) => pg.ExecuteAsync(context, plan, Ct),
        id => pg.StateAsync<ApprovalState>(Approvals.Stream(Company, id), Ct),
        () => pg.StateAsync<VendorState>(TStream, Ct),
        pg)
    {
        Simulate = (context, plan) => pg.SimulateAsync(context, plan, Ct),
        Log = () => pg.ReadLogAsync(Ct),
        Customer = id => pg.StateAsync<CustomerState>(SalesStreams.Customer(Company, id), Ct),
    };

    /// <summary>The agent proposes T from an e-mail; the plan waits for approval. Returns the approval id.</summary>
    private static async Task<Guid> ProposeTAsync(Books books)
    {
        var proposed = await books.Execute(AgentFromEmail, CommandPlan.Of(CreateT()));
        Assert.False(proposed.Committed, "Given: an agent's vendor.create from an e-mail must wait for approval, but it committed.");
        Assert.True(proposed.Policy?.ApprovalId is not null, $"Given: a pending approval, got {Json(proposed.Errors)}.");
        Assert.Null(await books.Vendor());
        return proposed.Policy!.ApprovalId!.Value;
    }

    private static async Task ApproveAsync(Books books, TestClock clock, Guid approvalId)
    {
        var approved = await books.Execute(Ben(clock), CommandPlan.Of(new ApproveApproval(Id(), approvalId)));
        Assert.True(approved.Committed && approved.Succeeded, Json(approved.Errors));
        Assert.Contains(approved.Steps, s => s.Command.CommandId == TCreate);
    }

    /// <summary>The proposed vendor.create as the approval state holds it, read through the kernel.</summary>
    private static async Task<JsonElement> InputAsync(Books books, Guid approvalId)
    {
        var approval = await books.Approval(approvalId);
        Assert.NotNull(approval);
        var step = Assert.Single(approval.Steps);
        Assert.Equal("vendor.create", step.Command);
        return step.Input;
    }

    private static (string?, string?, string?, string?, string?, string?, string?) PersonalInput(JsonElement input) =>
        (Text(input, "name"), Text(input, "address"), Text(input, "email"), Text(input, "phone"), Text(input, "contactName"), Text(input, "postalCode"), Text(input, "city"));

    private static string? Text(JsonElement element, string member) =>
        element.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [Fact]
    public async Task PD70_on_postgresql_a_vendor_create_waiting_for_approval_holds_no_plaintext_and_commits_sealed_when_approved()
    {
        // [SCENARIO] PD70: the stored command of the approval (command_log, the approval.request audit record, the
        // approval.requested event and the approval's state row) holds T's texts only sealed; read through the kernel the
        // input is as written. Approved, the vendor is created as the agent, still without plaintext at rest.
        var clock = new TestClock(Start);
        var (pg, database) = await PostgresKernelAsync(clock, NewCompany(), ApplyPack());
        await using var _ = pg;
        var books = Of(pg);

        var approvalId = await ProposeTAsync(books);

        var pending = await HitsAsync(database, TPlaintexts);
        Assert.True(pending.Count == 0, "Plaintext at rest while the approval is pending:\n" + string.Join("\n", pending));
        Assert.Equal((TName, TAddress, TEmail, TPhone, TContact, TPostal, TCity), PersonalInput(await InputAsync(books, approvalId)));

        await ApproveAsync(books, clock, approvalId);
        await pg.ReadModels.CatchUpAsync(Ct);

        var committed = await HitsAsync(database, TPlaintexts);
        Assert.True(committed.Count == 0, "Plaintext at rest after the approval:\n" + string.Join("\n", committed));
        var t = await pg.StateAsync<VendorState>(TStream, Ct);
        Assert.Equal((TName, TAddress, TEmail, TPhone, TContact, TPostal, TCity), (t!.Name, t.Address, t.Email, t.Phone, t.ContactName, t.PostalCode, t.City));
        var audit = Assert.Single(await pg.FindAuditAsync(TestContexts.Default.Tenant, [TCreate], Ct));
        Assert.Equal((AgentActor, (Actor?)AnnActor), (audit.Actor, audit.OnBehalfOf));
    }

    /// <summary>A kernel of company EE with the pack, in memory or on PostgreSQL, with what the approval scenarios read.</summary>
    private async Task<(Books Books, TestClock Clock, PostgresKernel? Pg, string? Database)> StartAsync(string kernel)
    {
        var clock = new TestClock(Start);
        if (kernel == "memory")
        {
            return (Of(MemoryKernel(clock, NewCompany(), ApplyPack())), clock, null, null);
        }

        var (pg, database) = await PostgresKernelAsync(clock, NewCompany(), ApplyPack());
        return (Of(pg), clock, pg, database);
    }

    /// <summary>PD70 approved: T proposed by the agent from an e-mail and approved by Ben.</summary>
    private static async Task<Guid> ApprovedTAsync(Books books, TestClock clock)
    {
        var approvalId = await ProposeTAsync(books);
        await ApproveAsync(books, clock, approvalId);
        return approvalId;
    }

    private static async Task EraseTAsync(Books books, TestClock clock)
    {
        clock.Now = AfterRetention;
        var erased = await books.Execute(Person(clock), CommandPlan.Of(new ErasePersonalData(Id(), [new PersonalDataSubjectRef(PurchaseStreams.VendorPartyKind, T)])));
        Assert.True(erased.Committed, Json(erased.Errors));
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD72_after_approval_the_agents_retry_of_the_vendor_create_is_a_duplicate(string kernel)
    {
        // [SCENARIO] PD72: the same command id in a new plan returns the stored result, never command-id-reused.
        var (books, clock, pg, _) = await StartAsync(kernel);
        await using var _k = pg;
        await ApprovedTAsync(books, clock);

        var retry = await books.Execute(AgentFromEmail, CommandPlan.Of(CreateT()));

        Assert.True(retry.Committed && retry.Duplicate, "The retry after approval must be a duplicate, got " + Json(retry.Errors));
        Assert.DoesNotContain(retry.Errors, e => e.Code == KernelErrorCodes.CommandIdReused);
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD73_after_the_vendors_erasure_the_agents_retry_is_still_a_duplicate(string kernel)
    {
        // [SCENARIO] PD73: decision 11, the personal members masked.
        var (books, clock, pg, _) = await StartAsync(kernel);
        await using var _k = pg;
        await ApprovedTAsync(books, clock);
        await EraseTAsync(books, clock);

        var retry = await books.Execute(AgentFromEmail, CommandPlan.Of(CreateT()));

        Assert.True(retry.Committed && retry.Duplicate, "The retry after the erasure must still be a duplicate, got " + Json(retry.Errors));
        Assert.DoesNotContain(retry.Errors, e => e.Code == KernelErrorCodes.CommandIdReused);
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD74_the_approvals_copy_of_the_vendor_is_exported_and_reads_erased_after_the_erasure(string kernel)
    {
        // [SCENARIO] PD74: before the erasure the export of vendor:T holds the approval's copies (the approval.request
        // command, the approval.requested event) next to the vendor.create command's own; after it the approval state's
        // input reads [erased] for the personal members and as written for the rest, and the export is empty. PostgreSQL:
        // no table holds T's texts.
        var (books, clock, pg, database) = await StartAsync(kernel);
        await using var _k = pg;
        var approvalId = await ApprovedTAsync(books, clock);

        var export = await books.Export.ExportPersonalDataAsync(TestContexts.Default.Tenant, [TSubject], false, Ct);
        Assert.All(export.Items, i => Assert.Equal(TSubject, i.Subject));
        Assert.Contains(export.Items, i => i is { Source: PersonalDataSources.Command, Contract: "vendor.create", Member: "email", Value: TEmail });
        foreach (var (member, value) in new[] { ("name", TName), ("address", TAddress), ("email", TEmail), ("phone", TPhone), ("contactName", TContact), ("postalCode", TPostal), ("city", TCity) })
        {
            Assert.True(
                export.Items.Any(i => i is { Source: PersonalDataSources.Command, Contract: "approval.request", Restricted: false } && i.Member == "steps[].input." + member && i.Value == value),
                $"The export lacks the approval.request command's steps[].input.{member}. Items: {Json(export.Items)}");
            Assert.True(
                export.Items.Any(i => i is { Source: PersonalDataSources.Event, Contract: "approval.requested", Restricted: false } && i.Member == "steps[].input." + member && i.Value == value),
                $"The export lacks the approval.requested event's steps[].input.{member}.");
        }

        await EraseTAsync(books, clock);

        var input = await InputAsync(books, approvalId);
        Assert.Equal((Erased, Erased, Erased, Erased, Erased, Erased, Erased), PersonalInput(input));
        Assert.Equal((EstonianPostingGroups.Domestic, TCreate.ToString("D"), "EE"), (Text(input, "postingGroup"), Text(input, "commandId"), Text(input, "countryCode")));
        Assert.Equal(Erased, (await books.Vendor())?.Name);
        Assert.Empty((await books.Export.ExportPersonalDataAsync(TestContexts.Default.Tenant, [TSubject], true, Ct)).Items);
        if (pg is not null)
        {
            await pg.ReadModels.CatchUpAsync(Ct);
            var plaintext = await HitsAsync(database!, TPlaintexts);
            Assert.True(plaintext.Count == 0, "Plaintext at rest after the erasure:\n" + string.Join("\n", plaintext));
        }
    }

    // --- PD78, PD79: second review of #51 (decisions 12 (x), (y)) ------------------------------------------------------

    /// <summary>Private customer C, a different person who shares T's e-mail address (PD78).</summary>
    private static readonly Guid C = new("00000000-0000-4000-8000-0000000780c1");

    private static PersonalDataSubject CSubject => new(SalesStreams.CustomerPartyKind, C);

    private static CreateCustomer CreateC() =>
        new(Id(), C, "Piret Pihlakas", EstonianPostingGroups.Domestic, 14, null, null, "Pihlaka 5", PartyVatTreatment.Domestic, Email: TEmail);

    public static TheoryData<string, string> KernelsAndApprovalOutcomes => new()
    {
        { "memory", "pending" },
        { "memory", "rejected" },
        { "memory", "approved" },
        { "postgres", "pending" },
        { "postgres", "rejected" },
        { "postgres", "approved" },
    };

    [Theory]
    [MemberData(nameof(KernelsAndApprovalOutcomes))]
    public async Task PD78_find_returns_only_subjects_a_module_knows_so_find_then_export_and_erase_commits(string kernel, string outcome)
    {
        // [SCENARIO] PD78 (decision 12 (x)): T exists only inside the approval's sealed step input while it is pending or
        // after it was rejected, so no module's subjects provider knows vendor:T and find must not return it (erase and
        // export would refuse the whole set as unknown-subject). After the approval T is a vendor, found once.
        var (books, clock, pg, _) = await StartAsync(kernel);
        await using var _k = pg;
        var created = await books.Execute(TestContexts.Default, CommandPlan.Of(CreateC()));
        Assert.True(created.Committed && created.Succeeded, Json(created.Errors));
        var approvalId = await ProposeTAsync(books);
        switch (outcome)
        {
            case "rejected":
                var rejected = await books.Execute(Ben(clock), CommandPlan.Of(new RejectApproval(Id(), approvalId, RejectionReason.Incorrect)));
                Assert.True(rejected.Committed && rejected.Succeeded, Json(rejected.Errors));
                Assert.Equal(ApprovalStatus.Rejected, (await books.Approval(approvalId))?.Status);
                break;
            case "approved":
                await ApproveAsync(books, clock, approvalId);
                break;
            default:
                Assert.Equal(ApprovalStatus.Pending, (await books.Approval(approvalId))?.Status);
                break;
        }

        PersonalDataSubject[] expected = outcome == "approved" ? [CSubject, TSubject] : [CSubject];

        var found = await books.Export.FindSubjectsAsync(TestContexts.Default.Tenant, Company, " TIINA.TAMM@Example.test ", Ct);

        Assert.Equal(expected, found);
        PersonalDataSubjectRef[] set = [.. found.Select(s => new PersonalDataSubjectRef(s.Kind, s.Id))];
        var exported = await books.Execute(Person(clock), CommandPlan.Of(new ExportPersonalData(Id(), set)));
        Assert.True(exported.Committed && exported.Succeeded, "The export of the found set must commit, got " + Json(exported.Errors));
        Assert.Equal(
            expected.Select(s => (s.Kind, s.Id)),
            exported.Events.Select(e => e.Event).OfType<PersonalDataExported>().Select(e => (e.SubjectKind, e.SubjectId)));
        var erased = await books.Execute(Person(clock), CommandPlan.Of(new ErasePersonalData(Id(), set)));
        Assert.True(erased.Committed && erased.Succeeded, "The erasure of the found set must commit, got " + Json(erased.Errors));
        Assert.Equal(
            expected.Select(s => (s.Kind, s.Id)),
            erased.Events.Select(e => e.Event).OfType<PersonalDataErased>().Select(e => (e.SubjectKind, e.SubjectId)));
        var c = await books.Customer(C);
        Assert.Equal((Erased, Erased, Erased), (c?.Name, c?.Address, c?.Email));
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD79_the_agents_retry_while_the_approval_is_pending_gets_the_same_approval_back_as_waiting(string kernel)
    {
        // [SCENARIO] PD79 (decision 12 (y)): the stored vendor.create is sealed on PostgreSQL; the retry (same command id,
        // a new plan) is compared as the plan it is, so it finds its own pending approval: not command-id-reused, not
        // command-already-pending, no second approval. Simulated first: the same answer.
        var (books, _, pg, database) = await StartAsync(kernel);
        await using var _k = pg;
        var first = await books.Execute(AgentFromEmail, CommandPlan.Of(CreateT()));
        Assert.False(first.Committed, "Given: the agent's vendor.create from an e-mail must wait for approval.");
        var approvalId = first.Policy?.ApprovalId;
        Assert.NotNull(approvalId);

        var simulated = await books.Simulate(AgentFromEmail, CommandPlan.Of(CreateT()));
        var retried = await books.Execute(AgentFromEmail, CommandPlan.Of(CreateT()));

        foreach (var (what, result) in new[] { ("simulated", simulated), ("executed", retried) })
        {
            Assert.DoesNotContain(result.Errors, e => e.Code == KernelErrorCodes.CommandIdReused || e.Code == ApprovalErrorCodes.CommandAlreadyPending);
            Assert.False(result.Committed, $"The {what} retry of a pending plan must not commit.");
            Assert.False(result.Duplicate, $"The {what} retry of a pending plan is not a duplicate of a committed command.");
            Assert.Equal((AutonomyLevel.ApprovalRequired, approvalId), (result.Policy?.Level, result.Policy?.ApprovalId));
            Assert.Equal(first.Errors.Select(e => e.Code), result.Errors.Select(e => e.Code));
        }

        Assert.Single(await books.Log(), e => e.Event is ApprovalRequested);
        var approval = await books.Approval(approvalId.Value);
        Assert.Equal(ApprovalStatus.Pending, approval?.Status);
        Assert.Equal((TName, TAddress, TEmail, TPhone, TContact, TPostal, TCity), PersonalInput(await InputAsync(books, approvalId.Value)));
        Assert.Null(await books.Vendor());
        if (pg is not null)
        {
            await pg.ReadModels.CatchUpAsync(Ct);
            var plaintext = await HitsAsync(database!, TPlaintexts);
            Assert.True(plaintext.Count == 0, "Plaintext at rest after the retry:\n" + string.Join("\n", plaintext));
        }
    }

    // --- Helpers -------------------------------------------------------------------------------------------------------

    /// <summary>Each contact member present in <paramref name="json"/> is sealed with the master key; the codes are as written.</summary>
    private static void AssertSealedContactMembers(string what, string json)
    {
        var state = JsonElement.Parse(json);
        foreach (var member in ContactMembers)
        {
            if (state.TryGetProperty(member, out var value) && value.ValueKind != JsonValueKind.Null)
            {
                Assert.True(
                    value.ValueKind == JsonValueKind.String && value.GetString()!.StartsWith("pd1:m:", StringComparison.Ordinal),
                    $"{what}: member {member} is stored as {value.GetRawText()}, not sealed with the master key.");
            }
        }

        Assert.Equal(("EE", "et"), (state.GetProperty("countryCode").GetString(), state.GetProperty("languageCode").GetString()));
    }

    /// <summary>The stored JSON states of <paramref name="stream"/> in <paramref name="table"/> (<c>stream</c> or <c>record_version</c>).</summary>
    private static async Task<List<string>> StoredJsonAsync(string database, string table, StreamId stream)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"select state::text from {table} where category = @category and key = @key", connection);
        command.Parameters.AddWithValue("category", stream.Category);
        command.Parameters.AddWithValue("key", stream.Key);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    /// <summary>The partition and the sort key of every list-index entry, each as its own text (so no piece spans the two).</summary>
    private static async Task<List<string>> ListIndexEntriesAsync(string database)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("select partition, sort_key from list_index_entry", connection);
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.IsDBNull(0) ? "" : reader.GetString(0));
            rows.Add(reader.IsDBNull(1) ? "" : reader.GetString(1));
        }

        return rows;
    }

    /// <summary>For each text (also JSON-escaped when not ASCII), the tables whose rows contain it in any letter case.</summary>
    private static async Task<List<string>> HitsAsync(string database, IEnumerable<string> texts)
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
        foreach (var form in texts.SelectMany(Forms).Distinct())
        {
            foreach (var table in tables)
            {
                await using var count = new NpgsqlCommand($"select count(*) from {table} t where strpos(lower(t::text), lower(@n)) > 0", connection);
                count.Parameters.AddWithValue("n", form);
                if ((long)(await count.ExecuteScalarAsync(Ct))! > 0)
                {
                    hits.Add($"'{form}' in {table}");
                }
            }
        }

        return hits;
    }

    private static IEnumerable<string> Forms(string text)
    {
        yield return text;
        if (text.Any(c => c > 127))
        {
            yield return string.Concat(text.Select(c => c > 127 ? "\\u" + ((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture) : c.ToString()));
            yield return string.Concat(text.Select(c => c > 127 ? "\\u" + ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture) : c.ToString()));
        }
    }

    private static string Streams(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());
}
