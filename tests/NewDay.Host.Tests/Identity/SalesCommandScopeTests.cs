using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// The sales module's commands and the currency setup commands each map to exactly the scope the slice
/// gives them (ADR 0003 item 5): customers to customer.write, postings to sales.post (the accountant's
/// scopes, M2/M3), currencies to setup.admin. A command no pattern covers is refused as unknown, so a
/// gap here would lock the accountant out of invoicing. No Docker.
/// </summary>
public sealed class SalesCommandScopeTests
{
    private static string[] SalesCommands() =>
        [.. ModuleCatalog.Build([new FinanceModule(), new SalesModule()]).Commands
            .Where(c => c.Key.Assembly == typeof(SalesModule).Assembly)
            .Select(c => c.Value)
            .Order(StringComparer.Ordinal)];

    [Fact]
    public void Every_sales_module_command_is_a_customer_write_or_sales_post_command()
    {
        // [SCENARIO] Master data of customers is customer.write; documents that post are sales.post.
        var wrong = SalesCommands()
            .Select(name => (Name: name, Scope: ScopeCatalog.Default.ScopeFor(name)))
            .Where(c => c.Scope != (c.Name.StartsWith("customer.", StringComparison.Ordinal) ? NewDayScopes.CustomerWrite
                : c.Name.StartsWith("sales.", StringComparison.Ordinal) ? NewDayScopes.SalesPost
                : "a customer.* or sales.* contract name"))
            .Select(c => $"{c.Name} -> {c.Scope ?? "no scope (refused as auth.unknown-command)"}")
            .ToArray();

        Assert.Empty(wrong);
    }

    [Fact]
    public void The_sales_command_list_includes_the_slice_commands()
    {
        // Guards the test above, so it cannot pass on an empty or partial list.
        Assert.Equal(
            new[]
            {
                "customer.accept-vat-treatment", "customer.create", "customer.propose-vat-treatment", "customer.reject-vat-treatment",
                "customer.restore-version", "customer.update", "sales.discard-invoice-draft", // invoice drafts (#350)
                "sales.mark-internal-correction", // internal correction marks (#435)
                "sales.post-credit-memo", "sales.post-invoice",
                "sales.post-standalone-credit-memo", "sales.reverse-credit-memo", // standalone credit memos SCM64 (#405)
                "sales.save-invoice-draft", "sales.unmark-internal-correction",
            },
            SalesCommands());
    }

    [Theory]
    [InlineData("customer.create", NewDayScopes.CustomerWrite)]
    [InlineData("customer.update", NewDayScopes.CustomerWrite)]
    [InlineData("customer.restore-version", NewDayScopes.CustomerWrite)]
    [InlineData("customer.propose-vat-treatment", NewDayScopes.CustomerWrite)] // vat-treatment-person-only T71
    [InlineData("customer.accept-vat-treatment", NewDayScopes.CustomerWrite)]
    [InlineData("customer.reject-vat-treatment", NewDayScopes.CustomerWrite)]
    [InlineData("sales.post-invoice", NewDayScopes.SalesPost)]
    [InlineData("sales.post-credit-memo", NewDayScopes.SalesPost)]
    [InlineData("sales.post-standalone-credit-memo", NewDayScopes.SalesPost)] // SCM64
    [InlineData("sales.reverse-credit-memo", NewDayScopes.SalesPost)] // SCM64
    [InlineData("sales.save-invoice-draft", NewDayScopes.SalesPost)] // sales-invoice-drafts.md decision 2 (#350)
    [InlineData("sales.discard-invoice-draft", NewDayScopes.SalesPost)]
    [InlineData("currency.create", NewDayScopes.SetupAdmin)]
    [InlineData("currency.set-exchange-rate", NewDayScopes.SetupAdmin)]
    public void Each_command_has_the_scope_of_the_slice(string contractName, string scope) =>
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(contractName));
}
