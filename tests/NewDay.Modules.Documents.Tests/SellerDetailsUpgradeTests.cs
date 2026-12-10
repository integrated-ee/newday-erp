using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec docs/specs/slice-4/seller-master-data.md §6 (SM50–SM56, decision 8): existing companies get their finance
/// company details from the legacy document profile once, through the normal <c>company.set-details</c> command, never
/// by writing a record; a rerun does nothing.
/// </summary>
public sealed class SellerDetailsUpgradeTests
{
    private const string SetDetails = "company.set-details";

    private static readonly StreamId Details = FinanceStreams.CompanyDetails(Company);

    private static InMemoryKernel Kernel(CompanyDocumentProfile? legacy, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new LegacyProfileSeedModule()]));
        Given(kernel, [NewCompany(), ApplyPack(), NewCustomer(), .. (legacy is null ? Array.Empty<Command>() : new Command[] { new SeedLegacyProfile(Id(), legacy) }), .. more]);
        return kernel;
    }

    /// <summary>The legacy profile of SM50: the VAT number typed in lower case.</summary>
    private static CompanyDocumentProfile Legacy() => LegacyProfile() with { VatNumber = "ee123456780" };

    /// <summary>The upgrade's context: the system actor of the start-up step (decisions 12 and 13), in the given tenant and company.</summary>
    private static CommandContext System(CommandContext? context = null) =>
        (context ?? TestContexts.Default) with { Actor = SellerDetailsUpgradeHost.Actor, OnBehalfOf = null, SignedInAt = null };

    private static Task<SellerDetailsUpgradeResult> UpgradeAsync(InMemoryKernel kernel, CommandContext? context = null) =>
        SellerDetailsUpgrade.RunAsync(kernel, kernel, System(context), Ct);

    private static AuditRecord[] SetDetailsAudits(InMemoryKernel kernel) => [.. kernel.Audit.Where(a => a.CommandName == SetDetails)];

    [Fact]
    public async Task SM50_the_legacy_seller_is_copied_once_into_the_finance_details_and_documents_print_it_as_before()
    {
        // [SCENARIO] SM50
        var kernel = Kernel(Legacy(), BankLhv());
        var profileBefore = Json(kernel.State<CompanyDocumentProfile>(DocumentStreams.CompanyProfile(Company)));

        var result = await UpgradeAsync(kernel);

        Assert.Equal(SellerDetailsUpgradeOutcome.Copied, result.Outcome);
        Assert.Empty(result.LeftOutBankAccounts);
        Assert.Empty(result.Errors);
        Assert.Equal(
            Json(new CompanyDetails(CompanyName, CompanyRegNo, CompanyVatNo, new PostalAddress(CompanyAddress), "arved@demo.ee", "+372 600 0000", "demo.ee", [Iban], 1)),
            Json(kernel.State<CompanyDetails>(Details)));
        Assert.Equal(profileBefore, Json(kernel.State<CompanyDocumentProfile>(DocumentStreams.CompanyProfile(Company))));
        var audit = Assert.Single(SetDetailsAudits(kernel));
        Assert.Equal(SellerDetailsUpgradeHost.Actor, audit.Actor);

        Given(kernel, V1Invoice());
        Assert.Equal(Json(Seller1(CompanyVersion(kernel))), Json(IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1").Seller));
    }

    [Fact]
    public async Task SM51_running_again_finds_the_details_and_executes_nothing()
    {
        // [SCENARIO] SM51
        var kernel = Kernel(Legacy(), BankLhv());
        await UpgradeAsync(kernel);
        var audits = kernel.Audit.Count;

        var again = await UpgradeAsync(kernel);

        Assert.Equal(SellerDetailsUpgradeOutcome.DetailsExist, again.Outcome);
        Assert.Equal(audits, kernel.Audit.Count);
        Assert.Single(kernel.RecordVersions, v => v.Record == Details);
    }

    [Fact]
    public async Task SM52_details_set_by_a_person_are_never_overwritten()
    {
        // [SCENARIO] SM52
        var person = Seller() with { VatNumber = "EE999999999", LegalName = "Demo Osaühing" };
        var kernel = Kernel(Legacy(), BankLhv(), person);
        var before = Json(kernel.State<CompanyDetails>(Details));

        var result = await UpgradeAsync(kernel);

        Assert.Equal(SellerDetailsUpgradeOutcome.DetailsExist, result.Outcome);
        Assert.Equal(before, Json(kernel.State<CompanyDetails>(Details)));
        Assert.Single(SetDetailsAudits(kernel));
    }

    [Fact]
    public async Task SM53_without_a_legacy_seller_there_is_nothing_to_copy()
    {
        // [SCENARIO] SM53: no profile; a profile that holds only a language.
        var noProfile = Kernel(null, BankLhv());
        var languageOnly = Kernel(null, BankLhv(), Profile());

        Assert.Equal(SellerDetailsUpgradeOutcome.NothingToCopy, (await UpgradeAsync(noProfile)).Outcome);
        Assert.Equal(SellerDetailsUpgradeOutcome.NothingToCopy, (await UpgradeAsync(languageOnly)).Outcome);
        Assert.Null(noProfile.State<CompanyDetails>(Details));
        Assert.Null(languageOnly.State<CompanyDetails>(Details));
        Assert.Empty(SetDetailsAudits(noProfile));
        Assert.Empty(SetDetailsAudits(languageOnly));
    }

    [Fact]
    public async Task SM54_a_legacy_iban_without_a_bank_account_is_left_out_and_reported()
    {
        // [SCENARIO] SM54: only LHV exists as a company bank account.
        var legacy = Legacy() with { BankAccounts = [new CompanyBankAccount(Iban, "LHV Pank", "LHVBEE22"), new CompanyBankAccount(WestIban, "Westbank", "WESTGB22")] };
        var kernel = Kernel(legacy, BankLhv());

        var result = await UpgradeAsync(kernel);

        Assert.Equal(SellerDetailsUpgradeOutcome.Copied, result.Outcome);
        Assert.Equal(new[] { WestIban }, result.LeftOutBankAccounts.ToArray());
        var details = kernel.State<CompanyDetails>(Details)!;
        Assert.Equal(new[] { Iban }, details.BankAccounts.ToArray());
        Assert.Equal((CompanyVatNo, 1L), (details.VatNumber, details.Version));
    }

    [Fact]
    public async Task SM55_legacy_data_that_does_not_validate_is_refused_and_nothing_is_saved()
    {
        // [SCENARIO] SM55: a person sets the details; the next run then finds them.
        var kernel = Kernel(Legacy() with { VatNumber = "n/a" }, BankLhv());

        var result = await UpgradeAsync(kernel);

        Assert.Equal(SellerDetailsUpgradeOutcome.Refused, result.Outcome);
        Assert.Contains(result.Errors, e => e.Code == FinanceErrors.CompanyVatNumberInvalid && e.Field == "vatNumber");
        Assert.Null(kernel.State<CompanyDetails>(Details));

        Given(kernel, Seller());
        Assert.Equal(SellerDetailsUpgradeOutcome.DetailsExist, (await UpgradeAsync(kernel)).Outcome);
    }

    [Fact]
    public async Task SM56_the_copy_has_a_command_id_derived_from_tenant_and_company()
    {
        // [SCENARIO] SM56: the same data in two kernels of one tenant commit the same command id; another tenant another.
        var first = Kernel(Legacy(), BankLhv());
        var second = Kernel(Legacy(), BankLhv());
        var otherTenant = TestContexts.Default with { Tenant = new TenantId(new Guid("00000000-0000-0000-0000-0000000000a2")) };
        var otherTenantSignedIn = otherTenant with { SignedInAt = DateTimeOffset.UtcNow };
        var third = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), new LegacyProfileSeedModule()]));
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), BankLhv(), new SeedLegacyProfile(Id(), Legacy()) })
        {
            Assert.True(third.Execute(otherTenantSignedIn, CommandPlan.Of(command)).Committed);
        }

        await UpgradeAsync(first);
        await UpgradeAsync(second);
        await UpgradeAsync(third, otherTenant);

        var id = Assert.Single(SetDetailsAudits(first)).CommandId;
        Assert.Equal(id, Assert.Single(SetDetailsAudits(second)).CommandId);
        Assert.NotEqual(id, Assert.Single(SetDetailsAudits(third)).CommandId);
    }

    [Fact]
    public void SM56_plan_is_pure_and_returns_nothing_when_there_is_nothing_to_copy()
    {
        // [SCENARIO] SM56: Plan.
        var kernel = Kernel(null);
        var company = kernel.State<CompanyState>(FinanceStreams.Company(Company))!;
        var existing = new CompanyDetails(CompanyName, CompanyRegNo, CompanyVatNo, null, null, null, null, [], 1);

        var a = SellerDetailsUpgrade.Plan(Tenant, Company, company, Legacy(), null);
        var b = SellerDetailsUpgrade.Plan(Tenant, Company, company, Legacy(), null);

        Assert.NotNull(a);
        Assert.Equal(Json(a), Json(b));
        Assert.Equal(
            Json(new SetCompanyDetails(a!.CommandId, CompanyName, CompanyRegNo, "ee123456780", new PostalAddress(CompanyAddress), "arved@demo.ee", "+372 600 0000", "demo.ee", [Iban], ExpectedVersion: 0)),
            Json(a));
        Assert.Null(SellerDetailsUpgrade.Plan(Tenant, Company, company, Legacy(), existing));
        Assert.Null(SellerDetailsUpgrade.Plan(Tenant, Company, company, null, null));
        Assert.Null(SellerDetailsUpgrade.Plan(Tenant, Company, company, new CompanyDocumentProfile(DocumentLanguages.Et, null, " ", null, null, null, [], 3), null));
    }

    [Fact]
    public async Task Property_the_upgrade_is_idempotent_it_saves_at_most_one_details_version() =>
        await Gen.Int[1, 4].SampleAsync(async runs =>
        {
            // [INVARIANT] Running the upgrade any number of times saves at most one details version.
            var kernel = Kernel(Legacy(), BankLhv());
            for (var i = 0; i < runs; i++)
            {
                var result = await UpgradeAsync(kernel);
                Assert.Equal(i == 0 ? SellerDetailsUpgradeOutcome.Copied : SellerDetailsUpgradeOutcome.DetailsExist, result.Outcome);
            }

            Assert.Single(kernel.RecordVersions, v => v.Record == Details);
            Assert.Single(SetDetailsAudits(kernel));
        });
}
