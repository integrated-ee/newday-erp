using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md CA7 and CA8 with the finance module: finance validates the kernel's archive commands
/// as modules validate <c>record.restore-version</c>, so a company that <c>company.create</c> never created cannot be
/// archived or unarchived; finance's check skips the empty company, whose refusal is the kernel's. (CA11 is withdrawn:
/// tenants are kept apart by the rule of one tenant in a database.)
/// </summary>
public sealed class CompanyArchiveFinanceTests
{
    private static StoredRecordVersion[] Versions(InMemoryKernel kernel, CompanyId company) =>
        [.. kernel.RecordVersions.Where(v => v.Record == CompanyArchive.RecordOf(company))];

    public static TheoryData<string> Commands() => ["company.archive", "company.unarchive"];

    private static Command Of(string name) => name == "company.archive" ? new ArchiveCompany(Id()) : new UnarchiveCompany(Id());

    // Only a person signed in now may unarchive a company (#859), so every scenario here runs as one.

    [Theory]
    [MemberData(nameof(Commands))]
    public void CA8_a_company_that_was_never_created_cannot_be_archived_or_unarchived(string command)
    {
        var result = FinanceScenario()
            .As(TestContexts.SignedInNow)
            .When(Of(command))
            .ThenRefused(FinanceErrors.CompanyNotFound);

        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal("company-exists", error.Rule);
        Assert.Empty(result.Kernel.RecordVersions);
        Assert.Empty(result.Kernel.Audit);
    }

    [Fact]
    public void CA8_control_a_created_company_is_archived_and_unarchived()
    {
        var result = WithCompany().As(TestContexts.SignedInNow).When(new ArchiveCompany(Id()), new UnarchiveCompany(Id()));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal([true, false], Versions(result.Kernel, Company).Select(v => ((CompanyArchiveState)v.State).Archived));
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void CA7_with_finance_installed_an_empty_company_gets_only_the_kernels_company_required(string command)
    {
        var result = FinanceScenario()
            .As(TestContexts.SignedIn(DateTimeOffset.UtcNow, TenantLevel))
            .When(Of(command))
            .ThenRefused(AccessErrorCodes.CompanyRequired, field: "companyId");

        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal("company-required", error.Rule);
        Assert.Empty(result.Kernel.RecordVersions);
    }
}
