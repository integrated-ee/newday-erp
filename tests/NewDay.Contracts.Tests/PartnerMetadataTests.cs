using System.Text.Json.Nodes;
using NewDay.Contracts.Generation;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/approval-review-card.md, RVA9 (#116), written with the implementation: the UI metadata says what a partner module
/// brought, so that the card can say whose words its labels are, and lends them to nothing else.
/// </summary>
public sealed class PartnerMetadataTests
{
    [Theory]
    [InlineData("commands", "crate.pack", "crate.unpack")]
    [InlineData("events", "crate.packed", "crate.unpacked")]
    public void Only_what_a_partner_module_declares_is_marked_partner(string list, string product, string partner)
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new CrateModule()])).ToUiMetadata()[list]!.AsArray().Select(c => c!.AsObject()).ToArray();

        JsonObject Named(string name) => contracts.Single(c => (string?)c["name"] == name);
        Assert.False(Named(product).ContainsKey("partner"));
        Assert.True((bool?)Named(partner)["partner"]);
    }
}

[ContractName("crate.pack")]
[Label("en", "Pack crate")]
public sealed record PackCrate(Guid CommandId) : Command(CommandId);

[ContractName("crate.packed")]
[Label("en", "Crate packed")]
public sealed record CratePacked(string CrateNo) : Event;

/// <summary>A module with a command and an event of each kind: a C# record, and a declaration as a partner module's manifest gives it.</summary>
public sealed class CrateModule : IModule
{
    private static readonly Dictionary<string, string> None = new(StringComparer.Ordinal);

    public string Name => "crate";

    public void Register(IModuleBuilder builder) => builder
        .Handle<PackCrate>((_, _) => Decision.None)
        .Event<CratePacked>()
        .PartnerCommand(new PartnerCommandDefinition(Name, "crate.unpack", Labels("Unpack crate"), None, []), (_, _) => Decision.None)
        .PartnerEvent(new PartnerEventDefinition(Name, "crate.unpacked", 1, Labels("Crate unpacked"), None, []));

    private static Dictionary<string, string> Labels(string text) => new(StringComparer.Ordinal) { ["en"] = text };
}
