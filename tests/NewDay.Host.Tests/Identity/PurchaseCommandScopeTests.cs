using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec purchases P52: the purchasing module's commands map to exactly the scopes the slice gives them, mirroring
/// Slice 1's customers and sales (ADR 0003 item 5): vendors to <c>vendor.write</c>, postings to <c>purchase.post</c>,
/// vendor posting groups (finance setup) to <c>setup.admin</c>. A command no pattern covers is refused as unknown, so a
/// gap here would lock the accountant out of purchases. No Docker.
/// </summary>
public sealed class PurchaseCommandScopeTests
{
    private const string VendorWrite = "vendor.write";

    private const string PurchasePost = "purchase.post";

    private static string[] PurchaseCommands() =>
        [.. ModuleCatalog.Build([new FinanceModule(), new PurchasingModule()]).Commands
            .Where(c => c.Key.Assembly == typeof(PurchasingModule).Assembly)
            .Select(c => c.Value)
            .Order(StringComparer.Ordinal)];

    [Fact]
    public void P52_every_purchasing_command_is_a_vendor_write_or_purchase_post_command()
    {
        var wrong = PurchaseCommands()
            .Select(name => (Name: name, Scope: ScopeCatalog.Default.ScopeFor(name)))
            .Where(c => c.Scope != (c.Name.StartsWith("vendor.", StringComparison.Ordinal) ? VendorWrite
                : c.Name.StartsWith("purchase.", StringComparison.Ordinal) ? PurchasePost
                : "a vendor.* or purchase.* contract name"))
            .Select(c => $"{c.Name} -> {c.Scope ?? "no scope (refused as auth.unknown-command)"}")
            .ToArray();

        Assert.Empty(wrong);
    }

    [Fact]
    public void The_purchasing_command_list_includes_the_slice_commands() =>
        // Guards the test above, so it cannot pass on an empty or partial list.
        Assert.Equal(
            new[]
            {
                "purchase.mark-internal-correction", "purchase.post-credit-memo", "purchase.post-invoice", "purchase.post-standalone-credit-memo", "purchase.reverse-credit-memo",
                "purchase.unmark-internal-correction", // internal correction marks (#435)
                "vendor.accept-vat-treatment", "vendor.confirm-bank-account-change", "vendor.create",
                "vendor.propose-vat-treatment", "vendor.record-bank-account-callback", "vendor.reject-bank-account-change", "vendor.reject-vat-treatment",
                "vendor.request-bank-account-change", "vendor.restore-version", "vendor.set-callback-phone", "vendor.update",
            },
            PurchaseCommands());

    [Theory]
    [InlineData("vendor.create", VendorWrite)]
    [InlineData("vendor.confirm-bank-account-change", VendorWrite)]
    [InlineData("vendor.propose-vat-treatment", VendorWrite)] // vat-treatment-person-only T71
    [InlineData("vendor.accept-vat-treatment", VendorWrite)]
    [InlineData("vendor.reject-vat-treatment", VendorWrite)]
    [InlineData("purchase.post-invoice", PurchasePost)]
    [InlineData("purchase.post-credit-memo", PurchasePost)]
    [InlineData("purchase.post-standalone-credit-memo", PurchasePost)] // standalone-credit-memos SCM64 (#405)
    [InlineData("purchase.reverse-credit-memo", PurchasePost)]
    [InlineData("posting.create-vendor-group", NewDayScopes.SetupAdmin)]
    [InlineData("posting.update-vendor-group", NewDayScopes.SetupAdmin)]
    public void P52_each_command_has_the_scope_of_the_slice(string contractName, string scope) =>
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(contractName));

    [Fact]
    public void P52_the_new_scopes_are_described_for_the_consent_page()
    {
        // [SCENARIO] An agent's consent page shows what each scope allows; a person deciding needs words, not a name.
        foreach (var name in new[] { VendorWrite, PurchasePost })
        {
            var scope = Assert.Single(ScopeCatalog.Default.Scopes, s => s.Name == name);
            Assert.False(string.IsNullOrWhiteSpace(scope.Description), $"Scope '{name}' must have a description.");
        }
    }

    [Fact]
    public void P52_the_purchase_scopes_do_not_cover_sales_or_customers()
    {
        // [SCENARIO] Separate scopes: an agent allowed to post purchase invoices is not thereby allowed to invoice customers.
        Assert.Equal(NewDayScopes.SalesPost, ScopeCatalog.Default.ScopeFor("sales.post-invoice"));
        Assert.Equal(NewDayScopes.CustomerWrite, ScopeCatalog.Default.ScopeFor("customer.create"));
    }
}

/// <summary>
/// Spec purchases P52 on the token service: the dev accountant's Bookkeeping permission set allows the purchase
/// scopes, so a token asked with them carries them; the web app asks for them. Needs Docker.
/// </summary>
public sealed class PurchaseScopeGrantTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Fact]
    public async Task P52_the_accountant_is_granted_vendor_write_and_purchase_post()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write sales.post vendor.write purchase.post");

        Assert.Contains("vendor.write", token.Scopes);
        Assert.Contains("purchase.post", token.Scopes);
        Assert.Contains(NewDayScopes.SalesPost, token.Scopes);
    }

    [Fact]
    public async Task P52_the_bookkeeping_permission_set_covers_vendors_and_purchases_and_not_setup()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        await host.UpdateIdentityAsync(async db =>
        {
            var bookkeeping = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                db.PermissionSets, p => p.TenantId == DevTenant.TenantId && p.Name == "Bookkeeping", TestContext.Current.CancellationToken);
            Assert.Contains("vendor.*", bookkeeping.Commands);
            Assert.Contains("purchase.*", bookkeeping.Commands);
            Assert.DoesNotContain("posting.*", bookkeeping.Commands); // vendor posting groups stay setup.admin
        });
    }

    [Fact]
    public async Task A_dev_database_seeded_before_purchases_gets_the_new_bookkeeping_patterns_and_keeps_an_added_one()
    {
        // [SCENARIO] ADR 0010 item 5: a dev database whose Bookkeeping set is Slice 1's (customer.*, sales.*), with a
        // pattern an admin added, gets vendor.* and purchase.* (and the CRM's contact.* and crm.*, and payments' payment.*
        // and settlement.*, the services commands, and the bank and e-invoicing commands of spec slice-4/internal-commands IC10)
        // on the next start and keeps the added pattern.
        var database = await postgres.CreateDatabaseAsync();
        await using (var first = await IdentityTestHost.StartOnDatabaseAsync(database))
        {
            await first.UpdateIdentityAsync(async db =>
            {
                var bookkeeping = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                    db.PermissionSets, p => p.TenantId == DevTenant.TenantId && p.Name == "Bookkeeping", TestContext.Current.CancellationToken);
                bookkeeping.Commands = ["customer.*", "sales.*", "period.close"];
            });
        }

        await using var restarted = await IdentityTestHost.StartOnDatabaseAsync(database);

        await restarted.UpdateIdentityAsync(async db =>
        {
            var bookkeeping = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                db.PermissionSets, p => p.TenantId == DevTenant.TenantId && p.Name == "Bookkeeping", TestContext.Current.CancellationToken);
            Assert.Equal(["customer.*", "sales.*", "period.close", "vendor.*", "purchase.*", "contact.*", "crm.*", "payment.*", "settlement.*", "journal.*", "revaluation.*", "resource.create", "resource.update", "resource.set-price", "project.create", "project.update", "project.complete-milestone", "project.invoice-time-and-expenses", "project.invoice-billing-plan", "project.post-wip", "project-entry.record-time", "project-entry.record-expense", "project-entry.approve", "project-entry.reject", "project-entry.reverse", "contract.*", "email.send", "reporting.read", "bank-statement.*", "bank-entry.*", "payment-file.*", "bank-import.confirm", "bank-import.reject", "e-invoice.send", "e-invoice.assign-vendor", "e-invoice.propose-purchase-invoice", "e-invoice.discard-inbound", "e-invoice.reopen-inbound", "e-invoice.accept-duplicate", "approval.approve", "approval.reject", "notice.dismiss", "sales-account.*", "follow-up.record", "follow-up.manage-all", "follow-up.complete", "follow-up.snooze", "follow-up.dismiss", "follow-up.reopen", "follow-up.preview", "documents.preview", "cost.adjust"], bookkeeping.Commands); // cost.adjust: #481; documents.preview: spec mcp-parity M1, #632; sales-account.* and follow-up.*: spec sales-assistant, #582
        });
    }
}
