namespace NewDay.Kernel.Tests;

/// <summary>
/// ADR 0011 item 2: a module adds related lists and actions to a record another module registers
/// (<see cref="IModuleBuilder.ExtendRecord"/>), so the owning module never knows the module that extends it.
/// </summary>
public sealed class RecordExtensionTests
{
    private static readonly IReadOnlyDictionary<string, string> Label = new Dictionary<string, string> { ["en"] = "Items" };

    private static Task<RecordSnapshot?> NoRecord(ReadScope scope, string id, CancellationToken ct) => Task.FromResult<RecordSnapshot?>(null);

    private static Task<QueryPage> NoRows(ReadScope scope, QueryRequest request, CancellationToken ct) => Task.FromResult(new QueryPage([], null));

    /// <summary>The owner: the account record with one related list and one action.</summary>
    private static Module Owner() => new("owner", b => b
        .RecordRead(RecordReadDefinition.For<ToyAccountView>("toy-account", "toy.account", NoRecord) with
        {
            Related = [new RelatedList("history", "toy.account-list", "ownerId", Label)],
            Actions = [new RecordAction("toy.close-account", new Dictionary<string, string> { ["accountId"] = "$self" })],
        })
        .Query(QueryDefinition.For<ToyAccountRow>("toy.account-list", "toy-account", NoRows)));

    private static Module Extender(string entity, string listId = "items", string command = "toy.pay") => new("extender", b => b.ExtendRecord(
        entity,
        [new RelatedList(listId, "toy.account-list", "ownerId", Label)],
        [new RecordAction(command, new Dictionary<string, string> { ["accountId"] = "$self" })]));

    [Fact]
    public void An_extension_appends_its_related_lists_and_actions_to_the_owners_record()
    {
        var catalog = ModuleCatalog.Build([Owner(), Extender("toy-account")]);

        var record = Assert.Single(catalog.RecordReads);
        Assert.Equal(["history", "items"], record.Related.Select(r => r.Id));
        Assert.Equal(["toy.close-account", "toy.pay"], record.Actions.Select(a => a.Command));
        Assert.Empty(catalog.Notices);
    }

    [Fact]
    public void Extending_a_record_no_installed_module_registers_is_skipped_with_a_notice()
    {
        // The record's module may not be installed (payments without purchasing); the catalog still builds.
        var catalog = ModuleCatalog.Build([Owner(), Extender("vendor")]);

        Assert.Equal(["history"], Assert.Single(catalog.RecordReads).Related.Select(r => r.Id));
        Assert.Contains("'vendor'", Assert.Single(catalog.Notices), StringComparison.Ordinal);
    }

    [Fact]
    public void A_related_list_id_the_record_already_has_is_a_catalog_problem()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([Owner(), Extender("toy-account", listId: "history")]));

        Assert.Contains(failure.Problems, p => p.Contains("related list 'history'", StringComparison.Ordinal));
    }

    [Fact]
    public void An_action_the_record_already_offers_is_a_catalog_problem()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([Owner(), Extender("toy-account", command: "toy.close-account")]));

        Assert.Contains(failure.Problems, p => p.Contains("action 'toy.close-account'", StringComparison.Ordinal));
    }

    private sealed class Module(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }
}
