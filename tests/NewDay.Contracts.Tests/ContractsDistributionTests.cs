using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-4/contracts.md C37–C38: the server ships the recurring contracts module after sales (it hooks
/// <c>sales.post-invoice</c> and <c>sales.post-credit-memo</c>), so its commands are in the checked-in contracts; managing
/// contracts needs the new scope <c>contract.write</c>, billing needs <c>sales.post</c>. No Docker.
/// </summary>
public sealed class ContractsDistributionTests
{
    private static readonly string[] Commands = ["contract.create", "contract.update", "contract.index-prices", "contract.run-billing", "contract.bill-period"];

    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Fact]
    public void C37_the_server_ships_the_contracts_module_after_sales()
    {
        var names = global::NewDay.Server.Distribution.Modules().Select(m => m.Name).ToList();

        Assert.Contains("contracts", names);
        Assert.True(names.IndexOf("contracts") > names.IndexOf("sales"), $"contracts must follow sales in hook order: {string.Join(", ", names)}");
    }

    [Fact]
    public void C37_the_shipped_contracts_have_the_contract_commands()
    {
        var shipped = Shipped();

        foreach (var name in Commands)
        {
            var command = shipped.FindCommand(name);
            Assert.NotNull(command);
            Assert.Equal("contracts", command.Module);
        }
    }

    [Fact]
    public void C37_the_shipped_server_can_run_contract_billing_on_a_schedule()
    {
        // The module declares a scheduled input for contract.run-billing; the existing W10 test checks the server registers it.
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());

        Assert.Contains(catalog.ScheduledInputCommands, t => ContractNameAttribute.Of(t) == "contract.run-billing");
    }

    [Theory]
    [InlineData("contract.create", "contract.write")]
    [InlineData("contract.update", "contract.write")]
    [InlineData("contract.index-prices", "contract.write")]
    [InlineData("contract.run-billing", NewDayScopes.SalesPost)]
    [InlineData("contract.bill-period", NewDayScopes.SalesPost)]
    public void C38_each_contract_command_needs_its_scope(string command, string scope) =>
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(command));

    [Fact]
    public void C38_the_contract_write_scope_has_english_and_estonian_labels()
    {
        var scope = Assert.Single(ScopeCatalog.Default.Scopes, s => s.Name == "contract.write");

        Assert.Equal("Contracts", scope.Labels!["en"]);
        Assert.Equal("Lepingud", scope.Labels!["et"]);
    }

    [Fact]
    public void C38_contract_write_lists_exactly_the_three_management_commands_and_covers_no_billing_command()
    {
        // Review, 2 Dec: a contract.* pattern on contract.write would also match the billing commands; only the "most
        // specific wins" rule kept them on sales.post. The scope names its commands, so it can never cover billing.
        var patterns = ScopeCatalog.Default.CommandsOf("contract.write");

        Assert.Equal(["contract.create", "contract.index-prices", "contract.update"], patterns.Order(StringComparer.Ordinal).ToArray());
        foreach (var billing in new[] { "contract.run-billing", "contract.bill-period" })
        {
            Assert.DoesNotContain(patterns, p => CommandPattern.Matches(p, billing));
            Assert.Contains(ScopeCatalog.Default.CommandsOf(NewDayScopes.SalesPost), p => CommandPattern.Matches(p, billing));
        }
    }
}
