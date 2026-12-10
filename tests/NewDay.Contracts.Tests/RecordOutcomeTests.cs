using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Contracts.Tests;

/// <summary>A versioned contact card for <see cref="RecordOutcomeTests"/>.</summary>
public sealed record WireContact(string Name, int PaymentDays);

[ContractName("wire-contact.save")]
public sealed record SaveWireContact(Guid CommandId, string No, string Name, int PaymentDays) : Command(CommandId);

/// <summary>Contacts as versioned master-data records.</summary>
public sealed class WireContactModule : IModule
{
    public string Name => "wire-contact";

    public void Register(IModuleBuilder builder) => builder
        .Record<WireContact>("wire-contact")
        .Handle<SaveWireContact>((c, _) => Decision.Save(StreamId.For("wire-contact", c.No), new WireContact(c.Name, c.PaymentDays)));
}

/// <summary>#29 on the wire: REST and MCP callers see which record versions a step saved, previewed in a simulation.</summary>
public sealed class RecordOutcomeTests
{
    [Fact]
    public void CommandResult_From_maps_saved_record_versions_with_category_key_version_and_data()
    {
        // [SCENARIO] #29/#30: an agent simulating "save contact" must see the version it would create
        // and the state as JSON, in the same shape as an execution; steps without saves list none.
        var kernel = new InMemoryKernel(new WireContactModule());
        kernel.Execute(TestContexts.Default, CommandPlan.Of(new SaveWireContact(Guid.NewGuid(), "C1", "Acme", 14)));

        var result = kernel.Simulate(TestContexts.Default, CommandPlan.Of(
            new SaveWireContact(Guid.NewGuid(), "C1", "Acme Group", 30),
            new SaveWireContact(Guid.NewGuid(), "C2", "Beta", 7)));

        var wire = CommandResult.From(result, kernel.Catalog);

        Assert.Equal(2, wire.Steps.Count);
        var saved = Assert.Single(wire.Steps[0].Records);
        Assert.Equal(("wire-contact/C1", 2L), (saved.Record, saved.Version));
        Assert.Equal("Acme Group", saved.Data.GetProperty("name").GetString());
        Assert.Equal(30, saved.Data.GetProperty("paymentDays").GetInt32());
        var created = Assert.Single(wire.Steps[1].Records);
        Assert.Equal(("wire-contact/C2", 1L), (created.Record, created.Version));
        Assert.Empty(wire.Steps[0].Events);
    }
}
