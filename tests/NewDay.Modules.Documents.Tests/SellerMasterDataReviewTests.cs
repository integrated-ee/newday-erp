using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>The profile command as it was before #282, registered under its contract name to store a command in the old shape.</summary>
[ContractName("documents.set-company-profile")]
public sealed record LegacySetCompanyDocumentProfile(
    Guid CommandId,
    string DefaultLanguage,
    string? Address = null,
    string? VatNumber = null,
    string? Email = null,
    string? Phone = null,
    string? Website = null,
    IReadOnlyList<CompanyBankAccount>? BankAccounts = null) : Command(CommandId);

/// <summary>Stands in for the documents module before #282: it saves the profile with the seller fields.</summary>
public sealed class LegacyDocumentsModule : IModule
{
    public string Name => "documents";

    public void Register(IModuleBuilder builder) => builder
        .Record<CompanyDocumentProfile>(DocumentStreams.CompanyProfileCategory)
        .Handle<LegacySetCompanyDocumentProfile>((c, reads) => Decision.Save(
            DocumentStreams.CompanyProfile(reads.Context.Company),
            new CompanyDocumentProfile(c.DefaultLanguage, c.Address, c.VatNumber, c.Email, c.Phone, c.Website, c.BankAccounts ?? [], 1)));
}

/// <summary>
/// Spec docs/specs/slice-4/seller-master-data.md, the review of #282: a document without a snapshot leaves out blocked
/// accounts (SM27).
/// </summary>
public sealed class SellerMasterDataReviewTests
{
    [Fact]
    public async Task SM27_a_document_without_a_snapshot_prints_todays_seller_without_blocked_accounts()
    {
        // [SCENARIO] SM27 (decision 7 of the review): DP29's invoice, stored without a snapshot, after LHV was blocked.
        var source = NewKernel(null, V1Invoice());
        var posted = source.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        var kernel = NewKernel(null, new UpdateBankAccount(Id(), "LHV", Blocked: true));
        kernel.Seed(SalesStreams.Invoice(Company, "SI-1"), posted);
        var rig = new WorkerRig(kernel);

        var outcome = await rig.Worker.HandleAsync(LoggedEvent<SalesInvoicePosted>(kernel), Ct);

        var text = Text(HtmlOf(rig, outcome));
        Assert.Contains(CompanyAddress, text, StringComparison.Ordinal);
        Assert.Contains(CompanyVatNo, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Iban, text, StringComparison.Ordinal);
        Assert.DoesNotContain("LHV Pank", text, StringComparison.Ordinal);
    }
}

/// <summary>
/// Spec seller-master-data, the review of #282, on PostgreSQL (needs Docker): old stored profile commands still read
/// (SM23b); the hosted upgrade over every tenant (SM70-SM74) and its race with a person (SM75).
/// </summary>
public sealed class SellerDetailsUpgradeHostTests(DocumentsPostgres postgres) : IClassFixture<DocumentsPostgres>
{
    private static readonly TenantId T1 = new(new Guid("00000000-0000-0000-0000-0000000000a1"));

    private static readonly TenantId T2 = new(new Guid("00000000-0000-0000-0000-0000000000a2"));

    private static readonly Guid C1 = new("00000000-0000-0000-0000-0000000000c1");

    private static readonly Guid C2 = new("00000000-0000-0000-0000-0000000000c2");

    private static readonly Guid C3 = new("00000000-0000-0000-0000-0000000000c3");

    private static readonly Guid C5 = new("00000000-0000-0000-0000-0000000000c5");

    private static IModule[] Modules() => [.. AllModules(), new LegacyProfileSeedModule()];

    private static CommandContext In(TenantId tenant, Guid company) =>
        TestContexts.SignedInNow with { Tenant = tenant, Company = new CompanyId(company) };

    private static CompanyDocumentProfile Legacy(string vat) => LegacyProfile() with { VatNumber = vat, BankAccounts = [] };

    private static async Task GivenAsync(PostgresKernel pg, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await pg.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit: {Json(result.Errors)}");
        }
    }

    /// <summary>A company named <paramref name="name"/> with a legacy profile whose VAT number is <paramref name="vat"/>.</summary>
    private static Task CompanyWithLegacyAsync(PostgresKernel pg, TenantId tenant, Guid company, string name, string vat) =>
        GivenAsync(
            pg,
            In(tenant, company),
            new CreateCompany(Id(), company, name, "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new SeedLegacyProfile(Id(), Legacy(vat)));

    private static async Task<CompanyDetails?> DetailsAsync(PostgresKernel pg, TenantId tenant, Guid company) =>
        (await pg.GetStateAsync(tenant, FinanceStreams.CompanyDetails(new CompanyId(company)), Ct))?.State as CompanyDetails;

    private static SellerDetailsUpgradeHostOptions Fast(int pageSize = 200, int attempts = 3) => new(pageSize, attempts, TimeSpan.Zero);

    // --- SM23b ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SM23b_a_profile_command_stored_in_the_old_shape_reads_in_audit_and_history_and_its_retry_is_a_duplicate()
    {
        // [SCENARIO] SM23b (review decision 1)
        var database = await postgres.CreateDatabaseAsync();
        var commandId = Id();
        var old = new LegacySetCompanyDocumentProfile(commandId, DocumentLanguages.Et, CompanyAddress, CompanyVatNo, "arved@demo.ee", null, "demo.ee", [new CompanyBankAccount(Iban, "LHV Pank", "LHVBEE22")]);
        var context = In(TestContexts.Default.Tenant, Company.Value);
        await using (var before = await PostgresKernel.CreateAsync(database, [new FinanceModule(), new LegacyDocumentsModule()], new PostgresKernelOptions(), Ct))
        {
            await GivenAsync(
                before,
                context,
                NewCompany(),
                old);
        }

        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        var record = DocumentStreams.CompanyProfile(Company);

        var audit = Assert.Single(await pg.FindAuditAsync(context.Tenant, [commandId], Ct));
        var stored = Assert.IsType<SetCompanyDocumentProfile>(audit.Command);
        Assert.Equal((CompanyAddress, CompanyVatNo), (stored.Address, stored.VatNumber));
        Assert.Equal(Iban, Assert.Single(stored.BankAccounts!).Iban);

        var version = Assert.Single(await pg.ReadRecordVersionsAsync(context.Tenant, record, Ct));
        Assert.Equal(CompanyVatNo, Assert.IsType<CompanyDocumentProfile>(version.State).VatNumber);

        var history = await new ExplainService(pg.Catalog, pg).GetHistoryAsync(context, new HistoryRequest(record), Ct);
        var change = Assert.Single(history.Changes);
        Assert.Equal((commandId, "documents.set-company-profile"), (change.CommandId, change.CommandName));

        // The same command again (a client retrying its old request): the stored result, although the members it has are refused today.
        var retry = await pg.ExecuteAsync(context, CommandPlan.Of(new SetCompanyDocumentProfile(old.CommandId, old.DefaultLanguage, old.Address, old.VatNumber, old.Email, old.Phone, old.Website, old.BankAccounts)), Ct);
        Assert.True(retry.Committed && retry.Duplicate, Json(retry.Errors));
        Assert.Single(await pg.ReadRecordVersionsAsync(context.Tenant, record, Ct));
    }

    // --- SM70-SM74: the hosted upgrade -------------------------------------------------------------------------------

    [Fact]
    public async Task SM70_every_company_of_every_tenant_is_upgraded_in_its_own_tenant_in_tenant_and_company_order_page_by_page()
    {
        // [SCENARIO] SM70, SM71: companies created in the log order T2/C2, T1/C3, T1/C1 (company ids are unique across
        // tenants); pages of one event; the runs are ordered by tenant, then company, not by the log.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), Modules(), new PostgresKernelOptions(), Ct);
        await CompanyWithLegacyAsync(pg, T2, C2, "T2 Two OÜ", "EE200000002");
        await CompanyWithLegacyAsync(pg, T1, C3, "T1 Three OÜ", "EE100000003");
        await CompanyWithLegacyAsync(pg, T1, C1, "T1 One OÜ", "EE100000001");

        var runs = await SellerDetailsUpgradeHost.RunAllAsync(pg, Fast(pageSize: 1), Ct);

        Assert.Equal(
            new[] { (T1, C1), (T1, C3), (T2, C2) },
            runs.Select(r => (r.Tenant, r.Company.Value)).ToArray());
        Assert.All(runs, r => Assert.Equal(SellerDetailsUpgradeOutcome.Copied, r.Result.Outcome));
        Assert.Equal(("T1 One OÜ", "EE100000001"), await NameAndVat(T1, C1));
        Assert.Equal(("T1 Three OÜ", "EE100000003"), await NameAndVat(T1, C3));
        Assert.Equal(("T2 Two OÜ", "EE200000002"), await NameAndVat(T2, C2));
        foreach (var (tenant, company) in new[] { (T1, C1), (T1, C3), (T2, C2) })
        {
            var audit = Assert.Single(await pg.FindAuditAsync(tenant, [SellerDetailsUpgrade.CommandId(tenant, new CompanyId(company))], Ct));
            Assert.Equal((tenant, SellerDetailsUpgradeHost.Actor), (audit.Tenant, audit.Actor));
        }

        var again = await SellerDetailsUpgradeHost.RunAllAsync(pg, Fast(), Ct);
        Assert.All(again, r => Assert.Equal(SellerDetailsUpgradeOutcome.DetailsExist, r.Result.Outcome));

        async Task<(string, string?)> NameAndVat(TenantId tenant, Guid company)
        {
            var details = await DetailsAsync(pg, tenant, company);
            Assert.NotNull(details);
            return (details!.LegalName, details.VatNumber);
        }
    }

    [Fact]
    public async Task SM72_a_failing_company_is_retried_reported_as_failed_and_the_others_still_run()
    {
        // [SCENARIO] SM72: "Broken" (the first in order) always throws, "Flaky" throws twice, "Fine" never.
        var failures = new Dictionary<string, int>(StringComparer.Ordinal);
        var hooks = new KernelTestHooks
        {
            BetweenPhases = (plan, attempt, ct) =>
            {
                if (plan.Commands[0] is SetCompanyDetails details)
                {
                    lock (failures)
                    {
                        failures[details.LegalName] = failures.GetValueOrDefault(details.LegalName) + 1;
                        if (details.LegalName == "Broken OÜ" || (details.LegalName == "Flaky OÜ" && failures[details.LegalName] <= 2))
                        {
                            throw new InvalidOperationException("Injected failure for " + details.LegalName);
                        }
                    }
                }

                return Task.CompletedTask;
            },
        };
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), Modules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
        await CompanyWithLegacyAsync(pg, T1, C1, "Broken OÜ", "EE100000001");
        await CompanyWithLegacyAsync(pg, T1, C3, "Flaky OÜ", "EE100000003");
        await CompanyWithLegacyAsync(pg, T1, C5, "Fine OÜ", "EE100000005");

        var runs = await SellerDetailsUpgradeHost.RunAllAsync(pg, Fast(attempts: 3), Ct);

        Assert.Equal(
            new[] { (C1, SellerDetailsUpgradeOutcome.Failed), (C3, SellerDetailsUpgradeOutcome.Copied), (C5, SellerDetailsUpgradeOutcome.Copied) },
            runs.Select(r => (r.Company.Value, r.Result.Outcome)).ToArray());
        Assert.Equal(3, failures["Broken OÜ"]);
        Assert.Equal(3, failures["Flaky OÜ"]);
        Assert.Null(await DetailsAsync(pg, T1, C1));
        Assert.NotNull(await DetailsAsync(pg, T1, C3));
        Assert.NotNull(await DetailsAsync(pg, T1, C5));
    }

    [Fact]
    public async Task SM73_two_servers_starting_together_save_one_details_version_per_company()
    {
        // [SCENARIO] SM73
        var database = await postgres.CreateDatabaseAsync();
        await using var first = await PostgresKernel.CreateAsync(database, Modules(), new PostgresKernelOptions(), Ct);
        await using var second = await PostgresKernel.CreateAsync(database, Modules(), new PostgresKernelOptions(), Ct);
        await CompanyWithLegacyAsync(first, T1, C1, "One OÜ", "EE100000001");
        await CompanyWithLegacyAsync(first, T1, C3, "Three OÜ", "EE100000003");
        await CompanyWithLegacyAsync(first, T2, C2, "Other OÜ", "EE200000002");

        var both = await Task.WhenAll(SellerDetailsUpgradeHost.RunAllAsync(first, Fast(), Ct), SellerDetailsUpgradeHost.RunAllAsync(second, Fast(), Ct));

        Assert.All(both.SelectMany(r => r), r => Assert.Contains(r.Result.Outcome, new[] { SellerDetailsUpgradeOutcome.Copied, SellerDetailsUpgradeOutcome.DetailsExist }));
        foreach (var (tenant, company) in new[] { (T1, C1), (T1, C3), (T2, C2) })
        {
            Assert.Single(await first.ReadRecordVersionsAsync(tenant, FinanceStreams.CompanyDetails(new CompanyId(company)), Ct));
            Assert.Single(await first.FindAuditAsync(tenant, [SellerDetailsUpgrade.CommandId(tenant, new CompanyId(company))], Ct));
        }
    }

    [Fact]
    public async Task SM75_a_person_saving_details_between_the_upgrades_check_and_its_commit_is_never_overwritten()
    {
        // [SCENARIO] SM75 (review decision 4): the upgrade's command expects version 0; a person's save between its phases
        // makes the rerun refuse it, and the upgrade reports DetailsExist.
        PostgresKernel? kernel = null;
        var tenant = TestContexts.Default.Tenant;
        var upgradeId = SellerDetailsUpgrade.CommandId(tenant, Company);
        var person = new SetCompanyDetails(Id(), "Person's Choice OÜ", "12345678", "EE999999999", new PostalAddress("Person street 1"));
        var saved = 0;
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (attempt == 0 && plan.Commands[0].CommandId == upgradeId && Interlocked.Exchange(ref saved, 1) == 0)
                {
                    var result = await kernel!.ExecuteAsync(TestContexts.SignedInNow, CommandPlan.Of(person), ct);
                    Assert.True(result.Committed, Json(result.Errors));
                }
            },
        };
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), Modules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
        kernel = pg;
        await GivenAsync(pg, TestContexts.SignedInNow, NewCompany(), new SeedLegacyProfile(Id(), Legacy(CompanyVatNo)));

        var outcome = await SellerDetailsUpgrade.RunAsync(pg, pg, new CommandContext(tenant, Company, SellerDetailsUpgradeHost.Actor), Ct);

        Assert.Equal(1, saved);
        Assert.Equal(SellerDetailsUpgradeOutcome.DetailsExist, outcome.Outcome);
        var versions = await pg.ReadRecordVersionsAsync(tenant, FinanceStreams.CompanyDetails(Company), Ct);
        Assert.Equal("Person's Choice OÜ", Assert.IsType<CompanyDetails>(Assert.Single(versions).State).LegalName);
        Assert.Equal(person.CommandId, versions[0].CommandId);
    }
}
