namespace NewDay.Kernel.Tests;

/// <summary>
/// ADR 0013 item 2: one module names accounts, from an event-sourced category whose state is the type it named.
/// Anything else fails the catalog at startup rather than naming lines wrongly at run time.
/// </summary>
public sealed class AccountNameRegistrationTests
{
    private const string Category = "toy.ledger-account";

    private static Module Chart(string name = "chart") => new(name, b => b
        .Projection<LedgerAccount>(Category, (state, _) => state)
        .AccountNames<LedgerAccount>(Category, (company, no) => company.Value.ToString("D") + ":" + no, a => a.Name));

    [Fact]
    public void One_module_naming_accounts_from_its_projection_builds()
    {
        var catalog = ModuleCatalog.Build([Chart()]);

        var source = Assert.IsType<AccountNameSource>(catalog.AccountNames);
        Assert.Equal(("chart", Category, typeof(LedgerAccount)), (source.Module, source.Category, source.StateType));
        Assert.Equal(StreamId.For(Category, "00000000-0000-0000-0000-000000000001:1200"), source.Stream(new CompanyId(new Guid("00000000-0000-0000-0000-000000000001")), "1200"));
        Assert.Equal("Cash", source.Name(new LedgerAccount("Cash")));
        Assert.Null(source.Name(null));
    }

    [Fact]
    public void A_second_module_naming_accounts_is_a_catalog_problem()
    {
        var second = new Module("second", b => b.AccountNames<LedgerAccount>(Category, (_, no) => no, a => a.Name));

        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([Chart(), second]));

        Assert.Contains(failure.Problems, p => p.Contains("'second' names accounts, but module 'chart' already does", StringComparison.Ordinal));
    }

    [Fact]
    public void Naming_accounts_as_a_type_other_than_the_categorys_state_is_a_catalog_problem()
    {
        var wrong = new Module("chart", b => b
            .Projection<LedgerAccount>(Category, (state, _) => state)
            .AccountNames<OtherState>(Category, (_, no) => no, s => s.Label));

        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([wrong]));

        Assert.Contains(failure.Problems, p => p.Contains("as OtherState, but its state is LedgerAccount", StringComparison.Ordinal));
    }

    [Fact]
    public void Naming_accounts_from_a_category_without_a_projection_is_a_catalog_problem()
    {
        var missing = new Module("chart", b => b.AccountNames<LedgerAccount>("toy.nowhere", (_, no) => no, a => a.Name));

        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([missing]));

        Assert.Contains(failure.Problems, p => p.Contains("'toy.nowhere', which is not an event-sourced projection", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_a_module_naming_accounts_there_are_no_names()
    {
        var catalog = ModuleCatalog.Build([]);

        Assert.Null(catalog.AccountNames);
        Assert.Empty(catalog.NameAccounts(new CompanyId(Guid.NewGuid()), ["1200"], new EmptyView()));
    }

    public sealed record LedgerAccount(string Name);

    public sealed record OtherState(string Label);

    private sealed class EmptyView : IStateView
    {
        public StreamSnapshot Load(StreamId stream) => StreamSnapshot.Empty;

        public StreamSnapshot LoadVersion(StreamId record, long version) => StreamSnapshot.Empty;
    }

    private sealed class Module(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }
}
