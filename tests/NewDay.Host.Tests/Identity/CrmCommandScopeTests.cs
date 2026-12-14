using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec "Where it lives" and R48: the CRM commands map to the scopes the slice gives them. Contacts,
/// interactions, opportunities and the pipeline need the new scope <c>crm.write</c>; quotes are sales
/// documents (<c>sales.*</c>) and need <c>sales.post</c>. A command no pattern covers is refused as
/// unknown, so a gap here would lock every user out of the CRM. No Docker.
/// </summary>
public sealed class CrmCommandScopeTests
{
    /// <summary>The scope name the spec gives contacts, interactions, opportunities and the pipeline.</summary>
    private const string CrmWrite = "crm.write";

    [Theory]
    [InlineData("contact.create")]
    [InlineData("contact.update")]
    [InlineData("contact.restore-version")]
    [InlineData("contact.link-party")]
    [InlineData("contact.unlink-party")]
    [InlineData("crm.define-pipeline")]
    [InlineData("crm.create-opportunity")]
    [InlineData("crm.update-opportunity")]
    [InlineData("crm.move-opportunity")]
    [InlineData("crm.win-opportunity")]
    [InlineData("crm.lose-opportunity")]
    [InlineData("crm.reopen-opportunity")]
    [InlineData("crm.log-interaction")]
    [InlineData("crm.complete-task")]
    public void Contacts_interactions_and_opportunities_need_crm_write(string contractName) =>
        Assert.Equal(CrmWrite, ScopeCatalog.Default.ScopeFor(contractName));

    [Theory]
    [InlineData("sales.create-quote")]
    [InlineData("sales.update-quote")]
    [InlineData("sales.issue-quote")]
    [InlineData("sales.accept-quote")]
    [InlineData("sales.decline-quote")]
    [InlineData("sales.expire-quote")]
    [InlineData("sales.revise-quote")]
    public void Quotes_are_sales_documents_and_need_sales_post(string contractName) =>
        Assert.Equal(NewDayScopes.SalesPost, ScopeCatalog.Default.ScopeFor(contractName));

    [Fact]
    public void The_crm_scope_is_declared_with_a_description_and_claims_contacts_and_crm()
    {
        var scope = Assert.Single(ScopeCatalog.Default.Scopes, s => s.Name == CrmWrite);

        Assert.False(string.IsNullOrWhiteSpace(scope.Description));
        // Spec sales-assistant (#582): crm.write also covers a salesperson's follow-up feedback commands and the preview read (#743 m1).
        Assert.Equal(["contact.*", "crm.*", "follow-up.complete", "follow-up.dismiss", "follow-up.preview", "follow-up.reopen", "follow-up.snooze"], scope.Commands.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_crm_scope_gives_no_access_to_customers_postings_or_setup()
    {
        // crm.write is for sales people: it must not reach customer master data, invoices or setup.
        foreach (var command in new[] { "customer.create", "sales.post-invoice", "company.create", "account.create" })
        {
            Assert.NotEqual(CrmWrite, ScopeCatalog.Default.ScopeFor(command));
        }
    }
}
