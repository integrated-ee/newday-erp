using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>Saves a document profile version as it was stored before #282 (with the seller fields), for the upgrade tests.</summary>
[ContractName("test.seed-legacy-profile")]
public sealed record SeedLegacyProfile(Guid CommandId, CompanyDocumentProfile Profile) : Command(CommandId);

/// <summary>Seeds legacy profile versions: no command of the product can write the legacy members any more.</summary>
public sealed class LegacyProfileSeedModule : IModule
{
    public string Name => "test-legacy-profile";

    public void Register(IModuleBuilder builder) => builder
        .Handle<SeedLegacyProfile>((c, reads) => Decision.Save(DocumentStreams.CompanyProfile(reads.Context.Company), c.Profile));
}

/// <summary>
/// Spec docs/specs/slice-4/seller-master-data.md §3 (SM20–SM26) and its invariants: documents take the seller from the
/// finance company details (and the bank module's accounts), the <c>documents.document-issued</c> snapshot keeps its
/// shape and names the details version it read, and the document profile keeps only the default language.
/// </summary>
public sealed class SellerMasterDataTests
{
    private static IModule[] ModulesWithSeed() => [.. AllModules(), new LegacyProfileSeedModule()];

    private static InMemoryKernel Bare(params Command[] commands)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(ModulesWithSeed()));
        Given(kernel, commands);
        return kernel;
    }

    /// <summary>D1 at version 1 as the snapshot names it (spec SM20 = DP1's values).</summary>
    private static SellerSnapshot D1Snapshot(InMemoryKernel kernel) => Seller1(CompanyVersion(kernel));

    // --- SM20, SM22, SM23 -------------------------------------------------------------------------------------------

    [Fact]
    public void SM20_the_issue_snapshot_is_the_finance_seller_with_the_details_version()
    {
        // [SCENARIO] SM20: the same values DP1 took from the profile now come from company.set-details D1 and bank
        // account LHV; profileVersion is the details record's version.
        var result = WithCompany().When(V1Invoice());

        var (_, issued) = IssuedIn(result.Executed, DocumentTypes.SalesInvoice, "SI-1");
        Assert.Equal(Json(D1Snapshot(result.Kernel)), Json(issued.Seller));
        Assert.Equal(1, result.Kernel.State<CompanyDetails>(FinanceStreams.CompanyDetails(Company))!.Version);
        Assert.Equal(Json(IssuedIn(result.Executed, DocumentTypes.SalesInvoice, "SI-1").Issued), Json(IssuedIn(result.Simulated, DocumentTypes.SalesInvoice, "SI-1").Issued));
    }

    [Fact]
    public void SM20_the_legal_name_and_registration_number_of_the_details_are_printed_not_the_companys()
    {
        // [SCENARIO] SM20 / SM11: the details' legal name and registration number win over the company stream's.
        var kernel = NewKernel(null, Seller() with { LegalName = "Demo Osaühing", RegistrationNumber = "87654321" }, V1Invoice());

        var seller = IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1").Seller;

        Assert.Equal(("Demo Osaühing", "87654321", 2L), (seller.Name, seller.RegistrationNumber, seller.ProfileVersion));
        Assert.Equal(CompanyName, kernel.State<CompanyState>(FinanceStreams.Company(Company))!.Name);
    }

    [Fact]
    public void SM22_a_legacy_profile_is_never_read_for_a_snapshot_a_posting_waits_for_the_details()
    {
        // [SCENARIO] SM22 with SM77 (review of #282, decision 13): before the upgrade copied it, a legacy seller blocks
        // issuing (typed, also simulated) instead of printing an invoice without the VAT number and IBAN it had; once
        // the details exist the snapshot is theirs, never the legacy profile's.
        var kernel = Bare(NewCompany(), ApplyPack(), NewCustomer(), BankLhv(), new SeedLegacyProfile(Id(), LegacyProfile()));

        var simulated = kernel.Simulate(TestContexts.SignedIn(kernel.UtcNow), CommandPlan.Of(V1Invoice()));
        var refused = Run(kernel, V1Invoice());

        foreach (var result in new[] { simulated, refused })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal(DocumentErrors.SellerDetailsRequired, error.Code);
            Assert.Equal("company.set-details", error.Suggestion?.Command);
        }

        Assert.DoesNotContain(kernel.Log, e => e.Event is SalesInvoicePosted);
        Given(kernel, Seller() with { VatNumber = "EE999999999" }, V1Invoice());
        var seller = IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1").Seller;
        Assert.Equal(("EE999999999", 1L), (seller.VatNumber, seller.ProfileVersion));
    }

    [Fact]
    public void SM77_a_company_without_a_legacy_seller_issues_documents_without_details()
    {
        // [SCENARIO] SM77: only a legacy seller waiting to be copied blocks issuing; no profile, or a profile with only
        // a language, prints the company's name and registration number as DP5.
        var noProfile = Bare(NewCompany(), ApplyPack(), NewCustomer(), V1Invoice());
        var languageOnly = Bare(NewCompany(), ApplyPack(), NewCustomer(), Profile(), V1Invoice());

        foreach (var kernel in new[] { noProfile, languageOnly })
        {
            Assert.Equal(
                Json(new SellerSnapshot(CompanyName, CompanyRegNo, null, null, null, null, null, [], CompanyVersion(kernel), null)),
                Json(IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1").Seller));
        }
    }

    [Fact]
    public void SM77_a_credit_memo_is_blocked_the_same_way()
    {
        // [SCENARIO] SM77: SI-1 issued before the legacy profile appeared (in dev data); its credit memo waits for details.
        var kernel = Bare(NewCompany(), ApplyPack(), NewCustomer(), V1Invoice(), new SeedLegacyProfile(Id(), LegacyProfile()));

        var refused = Run(kernel, CreditMemo("SI-1", Nov6));

        Assert.Equal(DocumentErrors.SellerDetailsRequired, Assert.Single(refused.Errors).Code);
    }

    [Fact]
    public void SM23_set_company_profile_saves_the_language_and_carries_the_legacy_members_forward()
    {
        // [SCENARIO] SM23: nothing of the legacy seller is lost before the upgrade copied it.
        var kernel = Bare(NewCompany(), new SeedLegacyProfile(Id(), LegacyProfile()));

        var result = Run(kernel, Profile(DocumentLanguages.En));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(
            Json(LegacyProfile() with { DefaultLanguage = DocumentLanguages.En, Version = 2 }),
            Json(kernel.State<CompanyDocumentProfile>(DocumentStreams.CompanyProfile(Company))));
    }

    [Theory]
    [InlineData("address")]
    [InlineData("vatNumber")]
    [InlineData("email")]
    [InlineData("phone")]
    [InlineData("website")]
    [InlineData("bankAccounts")]
    public void SM23a_a_legacy_seller_member_of_the_profile_command_is_refused_and_points_to_company_set_details(string member)
    {
        // [SCENARIO] SM23a (review of #282, decision 1): the members stay so stored commands read; giving one is refused.
        var kernel = Bare(NewCompany());
        var command = member switch
        {
            "address" => Profile() with { Address = CompanyAddress },
            "vatNumber" => Profile() with { VatNumber = CompanyVatNo },
            "email" => Profile() with { Email = "arved@demo.ee" },
            "phone" => Profile() with { Phone = "+372 600 0000" },
            "website" => Profile() with { Website = "demo.ee" },
            _ => Profile() with { BankAccounts = [new CompanyBankAccount(Iban)] },
        };

        var result = Run(kernel, command);

        var error = Assert.Single(result.Errors);
        Assert.Equal((DocumentErrors.ProfileSellerMoved, member), (error.Code, error.Field));
        Assert.Equal("company.set-details", error.Suggestion?.Command);
        Assert.Null(kernel.State<CompanyDocumentProfile>(DocumentStreams.CompanyProfile(Company)));
    }

    [Fact]
    public void SM23a_a_profile_command_stored_in_the_old_shape_reads_with_its_legacy_members()
    {
        // [SCENARIO] SM23a: the JSON a command had before #282 deserializes (KernelJson refuses unmapped members).
        const string stored = """{"commandId":"5d6c2e0a-1b2c-4d3e-8f40-000000000001","defaultLanguage":"et","address":"Narva mnt 5, 10117 Tallinn","vatNumber":"EE123456780","email":"arved@demo.ee","phone":null,"website":"demo.ee","bankAccounts":[{"iban":"EE382200221020145685","bankName":"LHV Pank","bic":"LHVBEE22"}]}""";

        var command = System.Text.Json.JsonSerializer.Deserialize<SetCompanyDocumentProfile>(stored, KernelJson.Options)!;

        Assert.Equal((DocumentLanguages.Et, CompanyAddress, CompanyVatNo, "demo.ee"), (command.DefaultLanguage, command.Address, command.VatNumber, command.Website));
        Assert.Equal(new CompanyBankAccount(Iban, "LHV Pank", "LHVBEE22"), Assert.Single(command.BankAccounts!));
    }

    [Fact]
    public void SM23_a_new_profile_without_legacy_data_has_only_the_language()
    {
        // [SCENARIO] SM23 (D8 as amended): a company that never had a legacy profile.
        var kernel = Bare(NewCompany());

        Given(kernel, Profile(DocumentLanguages.En), Profile(DocumentLanguages.Et));

        Assert.Equal(
            Json(new CompanyDocumentProfile(DocumentLanguages.Et, null, null, null, null, null, [], 2)),
            Json(kernel.State<CompanyDocumentProfile>(DocumentStreams.CompanyProfile(Company))));
    }

    // --- SM24: versions and recorded reads ---------------------------------------------------------------------------

    [Fact]
    public void SM24_each_posting_names_and_reads_the_details_version_and_the_bank_account_it_printed()
    {
        // [SCENARIO] SM24: SI-1 on D1 (v1); the company moves (v2); SI-2 and SC-1 on v2 with WEST.
        var si1 = V1Invoice();
        var si2 = V1Invoice();
        var sc1 = CreditMemo("SI-1", Nov6);
        var kernel = NewKernel(null, si1, CompanyMoves(), si2, sc1);

        var companyVersion = CompanyVersion(kernel);
        Assert.Equal(Json(Seller1(companyVersion)), Json(IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1").Seller));
        Assert.Equal(Json(Seller2(companyVersion)), Json(IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-2").Seller));
        Assert.Equal(Json(Seller2(companyVersion)), Json(IssuedOf(kernel, DocumentTypes.SalesCreditMemo, "SC-1").Seller));

        AssertReads(kernel, si1.CommandId, 1, "LHV");
        AssertReads(kernel, si2.CommandId, 2, "WEST");
        AssertReads(kernel, sc1.CommandId, 2, "WEST");
    }

    private static void AssertReads(InMemoryKernel kernel, Guid commandId, long detailsVersion, string bankAccount)
    {
        var posting = Assert.Single(kernel.Audit, a => a.CommandId == commandId);
        var reads = kernel.Audit.Where(a => a.PlanId == posting.PlanId).SelectMany(a => a.Reads).ToArray();
        Assert.Contains(reads, r => r.Stream == FinanceStreams.CompanyDetails(Company) && r.Kind == AuditReadKind.Version && r.Version == detailsVersion);
        Assert.Contains(reads, r => r.Stream == BankStreams.Account(Company, bankAccount));
    }

    // --- SM25, SM26: the bank module's accounts ---------------------------------------------------------------------

    [Fact]
    public async Task SM25_an_account_blocked_after_posting_stays_on_that_document_and_is_left_off_later_ones()
    {
        // [SCENARIO] SM25
        var kernel = NewKernel(null, V1Invoice(), new UpdateBankAccount(Id(), "LHV", Blocked: true), V1Invoice());

        var si1 = IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1").Seller;
        var si2 = IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-2").Seller;
        var rig = new WorkerRig(kernel);
        var outcomes = await rig.DeliverAllAsync();

        Assert.Equal(new[] { new SellerBankAccount(Iban, "LHV Pank", "LHVBEE22") }, si1.BankAccounts.ToArray());
        Assert.Empty(si2.BankAccounts);
        Assert.Equal((CompanyAddress, CompanyVatNo, 1L), (si2.Address, si2.VatNumber, si2.ProfileVersion));
        Assert.Contains(Iban, TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-1"), StringComparison.Ordinal);
        Assert.DoesNotContain(Iban, TextOf(rig, outcomes, DocumentTypes.SalesInvoice, "SI-2"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SM26_renaming_the_bank_account_after_posting_changes_nothing_on_a_re_render()
    {
        // [SCENARIO] SM26: the printed bank name is the account's name at posting.
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        Given(kernel, new UpdateBankAccount(Id(), "LHV", Name: "LHV (old)"));
        var delivered = kernel.Log.Count;

        Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Customer asked for a copy"));
        var outcome = Assert.Single(await rig.DeliverFromAsync(delivered), o => o.Kind == RenderOutcomeKind.Rendered);

        Assert.Equal(2, outcome.Rendered!.Version);
        Assert.Equal(rig.Pdf.Calls[0].Html, rig.Pdf.Calls[^1].Html);
        Assert.DoesNotContain("LHV (old)", rig.Pdf.Calls[^1].Html, StringComparison.Ordinal);
        Assert.Equal(Json(Seller1(CompanyVersion(kernel))), Json(IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1").Seller));
    }

    // --- Invariants -------------------------------------------------------------------------------------------------

    private enum Kind
    {
        Invoice,
        CreditMemo,
        Details,
        Block,
        Unblock,
    }

    private sealed record Step(Kind Kind, string Text, int Choice);

    private static readonly Gen<Step> StepGen = Gen.Select(Gen.Enum<Kind>(), Gen.String[Gen.Char.AlphaNumeric, 2, 12], Gen.Int[0, 3], (k, t, c) => new Step(k, t, c));

    private static readonly string[] BankCodes = ["LHV", "WEST"];

    private static (Command[] Commands, int Invoices, int Memos) History(Step[] steps)
    {
        var commands = new List<Command>();
        var uncredited = new Queue<string>();
        var invoices = 0;
        var memos = 0;
        foreach (var step in steps)
        {
            switch (step.Kind)
            {
                case Kind.Invoice:
                    commands.Add(V1Invoice());
                    uncredited.Enqueue("SI-" + (++invoices).ToString(CultureInfo.InvariantCulture));
                    break;
                case Kind.CreditMemo when uncredited.Count > 0:
                    memos++;
                    commands.Add(CreditMemo(uncredited.Dequeue(), Nov6));
                    break;
                case Kind.Details:
                    commands.Add(new SetCompanyDetails(
                        Id(),
                        "Co " + step.Text,
                        "R" + step.Text,
                        "XX" + step.Text,
                        step.Choice == 0 ? null : new PostalAddress("Street " + step.Text, PostalCode: step.Text, City: step.Choice == 1 ? null : "City"),
                        step.Text + "@mail.example",
                        step.Choice == 2 ? null : "+00 " + step.Text,
                        null,
                        step.Choice switch { 0 => [], 1 => [Iban], 2 => [WestIban], _ => [WestIban, Iban] }));
                    break;
                case Kind.Block:
                    commands.Add(new UpdateBankAccount(Id(), BankCodes[step.Choice % 2], Blocked: true));
                    break;
                case Kind.Unblock:
                    commands.Add(new UpdateBankAccount(Id(), BankCodes[step.Choice % 2], Blocked: false));
                    break;
                default:
                    break;
            }
        }

        return ([.. commands], invoices, memos);
    }

    /// <summary>The snapshot the spec expects from the details version and bank accounts current at posting.</summary>
    private static SellerSnapshot Expected(InMemoryKernel kernel)
    {
        var company = kernel.State<CompanyState>(FinanceStreams.Company(Company))!;
        var details = kernel.State<CompanyDetails>(FinanceStreams.CompanyDetails(Company))!;
        var accounts = details.BankAccounts
            .Select(iban => BankCodes.Select(code => kernel.State<BankAccountState>(BankStreams.Account(Company, code))!).Single(a => a.Iban == iban))
            .Where(a => !a.Blocked)
            .Select(a => new SellerBankAccount(a.Iban, a.Name, a.Bic))
            .ToArray();
        var address = details.Address is null
            ? null
            : string.Join(", ", new[] { details.Address.Street, details.Address.Street2, string.Join(' ', new[] { details.Address.PostalCode, details.Address.City }.Where(p => !string.IsNullOrWhiteSpace(p))), details.Address.Region }.Where(p => !string.IsNullOrWhiteSpace(p)));
        return new SellerSnapshot(details.LegalName, details.RegistrationNumber, details.VatNumber, address, details.Email, details.Phone, details.Website, accounts, company.Version, details.Version);
    }

    [Fact]
    public void Property_every_snapshot_is_the_finance_seller_of_the_details_version_it_names_and_simulate_equals_commit() =>
        StepGen.Array[1, 10].Sample(steps =>
        {
            var (commands, _, _) = History(steps);
            var kernel = NewKernel();
            foreach (var planned in commands)
            {
                // A details change names only accounts in effect now (a blocked one is refused, SM3).
                var command = planned is SetCompanyDetails d
                    ? d with { BankAccounts = [.. d.BankAccounts!.Where(iban => !BankCodes.Any(code => kernel.State<BankAccountState>(BankStreams.Account(Company, code)) is { Blocked: true } a && a.Iban == iban))] }
                    : planned;
                var isPosting = command is PostSalesInvoice or PostSalesCreditMemo;
                var expected = isPosting ? Expected(kernel) : null;
                var simulated = kernel.Simulate(TestContexts.SignedIn(kernel.UtcNow), CommandPlan.Of(command));
                var executed = Run(kernel, command);
                Assert.True(executed.Committed, $"{ContractNameAttribute.Of(command.GetType())} must commit: {Json(executed.Errors)}");
                Assert.Equal(
                    Json(executed.Events.Select(e => new { stream = e.Stream.ToString(), @event = (object)e.Event })),
                    Json(simulated.Events.Select(e => new { stream = e.Stream.ToString(), @event = (object)e.Event })));
                Assert.Equal(
                    Json(executed.Records.Select(r => new { record = r.Record.ToString(), r.Version, r.State })),
                    Json(simulated.Records.Select(r => new { record = r.Record.ToString(), r.Version, r.State })));
                if (isPosting)
                {
                    var issued = Assert.IsType<DocumentIssued>(Assert.Single(executed.Events, e => e.Event is DocumentIssued).Event);
                    Assert.Equal(Json(expected), Json(issued.Seller));
                }
            }

            ReplayAssert.RebuildsIdenticalState(kernel);
        });

    [Fact]
    public void Property_the_snapshot_keeps_its_contract_shape()
    {
        // [INVARIANT] The snapshot's shape is unchanged (SM21 at the type level; the generated contract is SM21 in the
        // contracts tests): the stored JSON of an issue snapshot has exactly the members it had before #282,
        // and the company logo's (#503, invoice-logo-and-address B8), which is null for a company without a logo (CL25).
        var kernel = NewKernel(null, V1Invoice());
        var stored = System.Text.Json.JsonElement.Parse(KernelJson.Canonical(IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1")));

        Assert.Equal(
            new[] { "documentType", "documentNo", "logo", "seller", "taxCategories" }.Order(StringComparer.Ordinal),
            stored.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, stored.GetProperty("logo").ValueKind);
        Assert.Equal(
            new[] { "address", "bankAccounts", "companyVersion", "email", "name", "phone", "profileVersion", "registrationNumber", "vatNumber", "website" },
            stored.GetProperty("seller").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(System.Text.Json.JsonValueKind.String, stored.GetProperty("seller").GetProperty("address").ValueKind);
        Assert.Equal(
            new[] { "bankName", "bic", "iban" },
            stored.GetProperty("seller").GetProperty("bankAccounts")[0].EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }
}

/// <summary>Spec seller-master-data SM20/SM24 on PostgreSQL (needs Docker): the snapshot from finance survives the event store.</summary>
public sealed class SellerMasterDataPostgresTests(DocumentsPostgres postgres) : IClassFixture<DocumentsPostgres>
{
    [Fact]
    public async Task SM24_over_postgres_the_stored_snapshot_has_the_details_version_read_at_posting_and_the_history_has_both_versions()
    {
        // [SCENARIO] SM24 on PostgreSQL: D1, SI-1, the company moves; the stored snapshot names D1 (v1); the details
        // record keeps versions 1 and 2.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        Command[] commands = [NewCompany(), ApplyPack(), NewCustomer(), .. SellerSetup(), V1Invoice(), CompanyMoves()];
        foreach (var command in commands)
        {
            var result = await pg.ExecuteAsync(TestContexts.SignedInNow, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }

        var company = Assert.IsType<CompanyState>((await pg.GetStateAsync(Tenant, FinanceStreams.Company(Company), Ct))?.State);
        var issued = Assert.IsType<DocumentIssued>(Assert.Single(await pg.ReadStreamAsync(Tenant, IssuedStream(DocumentTypes.SalesInvoice, "SI-1"), Ct)).Event);
        Assert.Equal(Json(Seller1(company.Version)), Json(issued.Seller));
        var versions = await pg.ReadRecordVersionsAsync(Tenant, FinanceStreams.CompanyDetails(Company), Ct);
        Assert.Equal(new[] { 1L, 2L }, versions.Select(v => v.Version).ToArray());
        Assert.Equal(MovedVatNo, Assert.IsType<CompanyDetails>(versions[1].State).VatNumber);
    }
}
