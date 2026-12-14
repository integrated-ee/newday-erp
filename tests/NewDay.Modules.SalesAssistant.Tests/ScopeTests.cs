using NewDay.Host.Identity;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>
/// Spec "Changes to other specs", scope catalog, and decision 4: the new scope <c>crm.manage</c> covers
/// <c>sales-account.*</c>, <c>follow-up.record</c> and the read-side operation <c>follow-up.manage-all</c>;
/// <c>crm.write</c> gains the feedback commands; <c>setup.admin</c> gains <c>follow-up.set-settings</c>. The gateway
/// refuses a caller without the scope <c>auth.missing-scope</c> (SA4: Anna on <c>sales-account.set</c>; SA9: Mart on
/// <c>follow-up.set-settings</c>), so these mappings are what those refusals rest on.
/// </summary>
public sealed class ScopeTests
{
    private static readonly ScopeCatalog Catalog = ScopeCatalog.Default;

    [Theory]
    [InlineData("sales-account.set", "crm.manage")]
    [InlineData("follow-up.record", "crm.manage")]
    [InlineData("follow-up.manage-all", "crm.manage")]
    [InlineData("follow-up.complete", "crm.write")]
    [InlineData("follow-up.snooze", "crm.write")]
    [InlineData("follow-up.dismiss", "crm.write")]
    [InlineData("follow-up.reopen", "crm.write")]
    [InlineData("follow-up.set-settings", "setup.admin")]
    public void Each_command_and_operation_of_the_sales_assistant_needs_its_scope(string name, string scope)
    {
        Assert.Equal(scope, Catalog.ScopeFor(name));
    }

    [Fact]
    public void The_crm_manage_scope_exists_with_its_labels()
    {
        var manage = Assert.Single(Catalog.Scopes, s => s.Name == "crm.manage");

        Assert.NotNull(manage.Labels);
        Assert.False(string.IsNullOrWhiteSpace(manage.Labels!["en"]));
        Assert.False(string.IsNullOrWhiteSpace(manage.Labels["et"]));
    }
}
