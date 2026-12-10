using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec services J62: calendars and the project posting setup are setup (<c>setup.admin</c>); resources need
/// <c>resource.write</c>; projects <c>project.write</c>, except billing and WIP (<c>project.post</c>); recording, rejecting
/// and reversing entries <c>time.write</c>; approving them <c>time.approve</c>, so a role can record time without approving
/// it. A command no pattern covers is refused as unknown. No Docker.
/// </summary>
public sealed class ProjectCommandScopeTests
{
    private const string ResourceWrite = "resource.write";

    private const string ProjectWrite = "project.write";

    private const string ProjectPost = "project.post";

    private const string TimeWrite = "time.write";

    private const string TimeApprove = "time.approve";

    [Theory]
    [InlineData("calendar.create", NewDayScopes.SetupAdmin)]
    [InlineData("calendar.update", NewDayScopes.SetupAdmin)]
    [InlineData("project.set-posting-setup", NewDayScopes.SetupAdmin)]
    [InlineData("resource.create", ResourceWrite)]
    [InlineData("resource.update", ResourceWrite)]
    [InlineData("resource.set-price", ResourceWrite)]
    [InlineData("project.create", ProjectWrite)]
    [InlineData("project.update", ProjectWrite)]
    [InlineData("project.complete-milestone", ProjectWrite)]
    [InlineData("project.invoice-time-and-expenses", ProjectPost)]
    [InlineData("project.invoice-billing-plan", ProjectPost)]
    [InlineData("project.post-wip", ProjectPost)]
    [InlineData("project-entry.record-time", TimeWrite)]
    [InlineData("project-entry.record-expense", TimeWrite)]
    [InlineData("project-entry.reject", TimeWrite)]
    [InlineData("project-entry.reverse", TimeWrite)]
    [InlineData("project-entry.approve", TimeApprove)]
    [InlineData("project.set-billing-settings", NewDayScopes.SetupAdmin)] // #508 decision 4
    [InlineData("project.set-invoice-line-person", ProjectWrite)] // #508 decision 4, through project.*
    [InlineData("resource-role.create", ResourceWrite)] // #508 decision 5
    [InlineData("resource-role.update", ResourceWrite)] // #508 decision 5
    public void J62_each_command_has_the_scope_of_the_slice(string contractName, string scope) =>
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(contractName));

    [Fact]
    public void J62_the_new_scopes_are_described_for_the_consent_page()
    {
        foreach (var name in new[] { ResourceWrite, ProjectWrite, ProjectPost, TimeWrite, TimeApprove })
        {
            var scope = Assert.Single(ScopeCatalog.Default.Scopes, s => s.Name == name);
            Assert.False(string.IsNullOrWhiteSpace(scope.Description), $"Scope '{name}' must have a description.");
        }
    }

    [Fact]
    public void J62_recording_time_does_not_cover_approving_it_or_billing()
    {
        // [SCENARIO] J27/J63: an agent granted time.write may record time (a proposal) but holds no scope that approves or bills.
        Assert.NotEqual(ScopeCatalog.Default.ScopeFor("project-entry.record-time"), ScopeCatalog.Default.ScopeFor("project-entry.approve"));
        Assert.NotEqual(ScopeCatalog.Default.ScopeFor("project-entry.record-time"), ScopeCatalog.Default.ScopeFor("project.invoice-time-and-expenses"));
        Assert.Equal(NewDayScopes.SalesPost, ScopeCatalog.Default.ScopeFor("sales.post-invoice"));
    }
}
