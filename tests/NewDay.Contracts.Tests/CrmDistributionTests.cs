using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec "Where it lives" and R48: the server ships the CRM module, so its commands are in the checked-in
/// contracts (REST, MCP tools, UI metadata) that <see cref="ContractDriftTests"/> keeps in step. The module
/// hooks <c>sales.post-invoice</c>, so it must come after the sales module in hook order. No Docker.
/// </summary>
public sealed class CrmDistributionTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Fact]
    public void The_server_ships_the_crm_module_after_finance_and_sales()
    {
        var names = global::NewDay.Server.Distribution.Modules().Select(m => m.Name).ToList();

        Assert.Contains("crm", names);
        Assert.True(names.IndexOf("crm") > names.IndexOf("sales"), $"crm must follow sales in hook order: {string.Join(", ", names)}");
        Assert.True(names.IndexOf("sales") > names.IndexOf("finance"));
    }

    [Theory]
    [InlineData("contact.create")]
    [InlineData("crm.create-opportunity")]
    [InlineData("crm.move-opportunity")]
    [InlineData("crm.log-interaction")]
    [InlineData("crm.complete-task")]
    [InlineData("sales.create-quote")]
    [InlineData("sales.issue-quote")]
    [InlineData("sales.accept-quote")]
    public void The_shipped_contracts_have_the_crm_commands(string name)
    {
        var command = Shipped().FindCommand(name);

        Assert.NotNull(command);
        Assert.Equal("crm", command.Module);
    }

    [Fact]
    public void The_shipped_invoice_contract_takes_an_optional_quote()
    {
        var invoice = Shipped().FindCommand("sales.post-invoice")!;

        var quoteId = Assert.Single(invoice.Fields, f => f.Path == "quoteId");
        Assert.False(quoteId.Required);
        Assert.Equal("sales-quote", quoteId.Reference);
        Assert.Equal("sales", invoice.Module);
    }
}
