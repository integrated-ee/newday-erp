using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md CA45 and decision 15 (#699), the seller-details half: the start-up upgrade is part of
/// installing a version, so it reaches an archived company as it reaches an active one. Companies A (archived with
/// <c>company.archive</c> by a person) and B, both with a legacy seller profile and no details, as
/// <c>SellerDetailsUpgradeHostTests</c> SM70 sets them up; the test runs <see cref="SellerDetailsUpgradeHost.RunAllAsync"/>
/// as the server does at start-up. PostgreSQL 17 (Testcontainers, a database per test). Needs Docker.
/// </summary>
public sealed class CompanyArchiveSellerUpgradeTests(DocumentsPostgres postgres) : IClassFixture<DocumentsPostgres>
{
    private static readonly TenantId T1 = new(new Guid("00000000-0000-0000-0000-0000000000a1"));

    private static readonly Guid A = new("00000000-0000-0000-0000-0000000009a1");

    private static readonly Guid B = new("00000000-0000-0000-0000-0000000009b2");

    private static IModule[] Modules() => [.. AllModules(), new LegacyProfileSeedModule()];

    private static CommandContext In(Guid company) =>
        TestContexts.SignedInNow with { Tenant = T1, Company = new CompanyId(company) };

    private static async Task GivenAsync(PostgresKernel pg, Guid company, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await pg.ExecuteAsync(In(company), CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit: {Json(result.Errors)}");
        }
    }

    private static Task CompanyWithLegacyAsync(PostgresKernel pg, Guid company, string name, string vat) =>
        GivenAsync(
            pg,
            company,
            new CreateCompany(Id(), company, name, "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new SeedLegacyProfile(Id(), LegacyProfile() with { VatNumber = vat, BankAccounts = [] }));

    private static async Task<T?> StateAsync<T>(PostgresKernel pg, StreamId stream)
        where T : class =>
        (await pg.GetStateAsync(T1, stream, Ct))?.State as T;

    [Fact]
    public async Task CA45_the_start_up_seller_details_upgrade_copies_archived_A_as_it_copies_B_and_changes_nothing_else_in_A()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), Modules(), new PostgresKernelOptions(), Ct);
        await CompanyWithLegacyAsync(pg, A, "Alfa OÜ", "EE100000091");
        await CompanyWithLegacyAsync(pg, B, "Beta OÜ", "EE100000092");
        await GivenAsync(pg, A, new ArchiveCompany(Id()));
        var profileOfA = Json(await StateAsync<CompanyDocumentProfile>(pg, DocumentStreams.CompanyProfile(new CompanyId(A))));
        var logBefore = (await pg.ReadLogAsync(Ct)).Count;
        var journalBefore = (await pg.ReadJournalAsync(Ct)).Count;

        var runs = await SellerDetailsUpgradeHost.RunAllAsync(pg, new SellerDetailsUpgradeHostOptions(200, 3, TimeSpan.Zero), Ct);

        Assert.Equal(
            [(A, SellerDetailsUpgradeOutcome.Copied), (B, SellerDetailsUpgradeOutcome.Copied)],
            runs.Where(r => r.Tenant == T1).Select(r => (r.Company.Value, r.Result.Outcome)).OrderBy(r => r.Value).ToArray());
        Assert.All(runs, r => Assert.Empty(r.Result.Errors));
        Assert.Equal(("Alfa OÜ", "EE100000091"), Seller(await StateAsync<CompanyDetails>(pg, FinanceStreams.CompanyDetails(new CompanyId(A)))));
        Assert.Equal(("Beta OÜ", "EE100000092"), Seller(await StateAsync<CompanyDetails>(pg, FinanceStreams.CompanyDetails(new CompanyId(B)))));
        var audit = Assert.Single(await pg.FindAuditAsync(T1, [SellerDetailsUpgrade.CommandId(T1, new CompanyId(A))], Ct));
        Assert.Equal((SellerDetailsUpgradeHost.Actor, new CompanyId(A)), (audit.Actor, audit.Company));

        // Nothing else in A: its document profile, the journal, and no commit in A but the upgrade's own.
        Assert.Equal(profileOfA, Json(await StateAsync<CompanyDocumentProfile>(pg, DocumentStreams.CompanyProfile(new CompanyId(A)))));
        Assert.Equal(journalBefore, (await pg.ReadJournalAsync(Ct)).Count);
        var after = (await pg.ReadLogAsync(Ct)).Skip(logBefore).Select(e => e.CommandId).Distinct().ToArray();
        var inA = (await pg.FindAuditAsync(T1, after, Ct)).Where(a => a.Company == new CompanyId(A)).ToArray();
        Assert.All(inA, a => Assert.Equal(SellerDetailsUpgradeHost.Actor, a.Actor));

        // Running again finds the details in both: A is not upgraded twice.
        var again = await SellerDetailsUpgradeHost.RunAllAsync(pg, new SellerDetailsUpgradeHostOptions(200, 3, TimeSpan.Zero), Ct);
        Assert.All(again.Where(r => r.Tenant == T1), r => Assert.Equal(SellerDetailsUpgradeOutcome.DetailsExist, r.Result.Outcome));
    }

    private static (string? Name, string? Vat) Seller(CompanyDetails? details) => (details?.LegalName, details?.VatNumber);
}
