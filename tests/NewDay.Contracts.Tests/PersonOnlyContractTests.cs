using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>Declared with its own code (a toy of <c>vat.file-return</c>); the same label as its plain twin.</summary>
[ContractName("person-only-contract.file")]
[Label("en", "Record it"), Label("et", "Salvesta see")]
[RequiresSignedInPerson("person-only-contract.person-required", "file-by-person")]
public sealed record PersonOnlyContractFile(Guid CommandId, string Key) : Command(CommandId);

/// <summary>Declared with the kernel's default.</summary>
[ContractName("person-only-contract.default")]
[Label("en", "Record it"), Label("et", "Salvesta see")]
[RequiresSignedInPerson]
public sealed record PersonOnlyContractDefault(Guid CommandId, string Key) : Command(CommandId);

/// <summary>Not declared; otherwise the same as the declared ones, so their generated descriptions differ only by the declaration.</summary>
[ContractName("person-only-contract.plain")]
[Label("en", "Record it"), Label("et", "Salvesta see")]
public sealed record PersonOnlyContractPlain(Guid CommandId, string Key) : Command(CommandId);

[ContractName("person-only-contract.done")]
public sealed record PersonOnlyContractDone(string Key) : Event;

public sealed class PersonOnlyContractModule : IModule
{
    public string Name => "person-only-contract";

    private static StreamId Thing(string key) => StreamId.For("person-only-contract.thing", key);

    public void Register(IModuleBuilder builder) => builder
        .Event<PersonOnlyContractDone>()
        .Handle<PersonOnlyContractFile>((c, _) => Decision.Emit(Thing(c.Key), new PersonOnlyContractDone(c.Key)))
        .Handle<PersonOnlyContractDefault>((c, _) => Decision.Emit(Thing(c.Key), new PersonOnlyContractDone(c.Key)))
        .Handle<PersonOnlyContractPlain>((c, _) => Decision.Emit(Thing(c.Key), new PersonOnlyContractDone(c.Key)));
}

/// <summary>
/// Issues #813 and #859 (the orchestrator's decision: the declaration is "generated into contracts"): a command declared
/// <see cref="RequiresSignedInPersonAttribute"/> carries <c>personOnly: true</c> in the UI metadata, <c>x-person-only: true</c>
/// on its OpenAPI operations (execute and simulate), and a generated sentence in its MCP tool's description, so a web form,
/// a REST client and an agent all know before calling. Exactly the declared commands do (design rule 5: one definition,
/// generated). No Docker.
/// </summary>
public sealed class PersonOnlyContractTests
{
    /// <summary>The shipped declared commands (the architecture test's snapshot), in ordinal order.</summary>
    private static readonly string[] Declared =
    [
        "annual-report.record-filing",
        "bank-import.confirm",
        "company.unarchive",
        "e-invoice.connect-channel",
        "e-invoice.disconnect-channel",
        "payment-file.create",
        "payment-file.regenerate",
        "policy.set-second-person", // second-person-setting decision 3 (#1107)
        "vat.amend-return",
        "vat.file-return",
        "vat.set-first-period",
        "vendor.confirm-bank-account-change",
        "vendor.record-bank-account-callback",
        "vendor.set-callback-phone",
        "year-end.hard-close",
        "year-end.reopen",
    ];

    private static readonly string[] ToyDeclared = ["person-only-contract.default", "person-only-contract.file"];

    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    private static ContractSet Toy() => ContractSet.Generate(ModuleCatalog.Build([new PersonOnlyContractModule()]));

    private static string[] FlaggedInUiMetadata(ContractSet contracts) =>
        [.. Arr(contracts.ToUiMetadata()["commands"]).Select(Obj)
            .Where(c => c["personOnly"] is JsonValue v && v.GetValue<bool>())
            .Select(c => Str(c["name"]))
            .Order(StringComparer.Ordinal)];

    /// <summary>The command name of each OpenAPI command operation (execute and simulate) and whether it says x-person-only.</summary>
    private static (string Path, string Command, bool Says)[] OpenApiOperations(ContractSet contracts) =>
        [.. Obj(contracts.ToOpenApi()["paths"])
            .Where(p => p.Key.StartsWith("/commands/", StringComparison.Ordinal))
            .Select(p => (
                p.Key,
                p.Key["/commands/".Length..].Replace("/simulate", "", StringComparison.Ordinal),
                Obj(Obj(p.Value)["post"])["x-person-only"] is JsonValue v && v.GetValue<bool>()))];

    /// <summary>The MCP tools that run a command, by contract name, with their descriptions.</summary>
    private static Dictionary<string, string> ToolDescriptions(ContractSet contracts) =>
        Arr(contracts.ToMcpTools()["tools"]).Select(Obj)
            .Where(t => contracts.FindCommand(Str(t["name"])) is not null)
            .ToDictionary(t => contracts.FindCommand(Str(t["name"]))!.Name, t => Str(t["description"]), StringComparer.Ordinal);

    private static string[] Sentences(string text) => Regex.Split(text.Trim(), @"(?<=[.!?])\s+");

    /// <summary>
    /// The sentences the generator adds for a declaration, read off the toy twins that differ only by it: the sentences of
    /// the declared twin's description that the plain twin's has not. The sentence is generated, so it is the same for
    /// every declared command.
    /// </summary>
    private static string[] GeneratedSentences()
    {
        var tools = ToolDescriptions(Toy());
        string[] added = [.. Sentences(tools["person-only-contract.file"]).Except(Sentences(tools["person-only-contract.plain"]), StringComparer.Ordinal)];
        Assert.True(added.Length > 0, "A declared command's MCP description must say that only a signed-in person may run it: " + tools["person-only-contract.file"]);
        return added;
    }

    private static bool Carries(string description, string[] sentences) => sentences.All(s => description.Contains(s, StringComparison.Ordinal));

    private static bool CarriesAny(string description, string[] sentences) => sentences.Any(s => description.Contains(s, StringComparison.Ordinal));

    [Fact]
    public void The_ui_metadata_says_person_only_for_exactly_the_declared_commands()
    {
        Assert.Equal(ToyDeclared, FlaggedInUiMetadata(Toy()));
        Assert.Equal(Declared, FlaggedInUiMetadata(Shipped()));
    }

    [Fact]
    public void The_openapi_operations_say_x_person_only_for_exactly_the_declared_commands_execute_and_simulate()
    {
        var toy = OpenApiOperations(Toy());
        Assert.Equal(6, toy.Count(o => o.Command.StartsWith("person-only-contract.", StringComparison.Ordinal))); // execute and simulate of the three toy commands
        Assert.All(toy, o => Assert.True(o.Says == ToyDeclared.Contains(o.Command), $"{o.Path}: x-person-only must be {ToyDeclared.Contains(o.Command)}."));

        var shipped = OpenApiOperations(Shipped());
        Assert.All(Declared, d => Assert.Equal(2, shipped.Count(o => o.Command == d)));
        Assert.All(shipped, o => Assert.True(o.Says == Declared.Contains(o.Command), $"{o.Path}: x-person-only must be {Declared.Contains(o.Command)}."));
    }

    [Fact]
    public void A_declared_commands_mcp_tool_description_carries_a_generated_sentence_about_the_signed_in_person()
    {
        var sentences = GeneratedSentences();
        Assert.Contains("person", string.Join(" ", sentences), StringComparison.OrdinalIgnoreCase);

        var toy = ToolDescriptions(Toy());
        Assert.True(Carries(toy["person-only-contract.default"], sentences), "The kernel's default declaration says it too: " + toy["person-only-contract.default"]);
        Assert.False(CarriesAny(toy["person-only-contract.plain"], sentences), "A command that is not declared does not: " + toy["person-only-contract.plain"]);
    }

    [Fact]
    public void Exactly_the_shipped_declared_commands_mcp_descriptions_carry_the_sentence()
    {
        var sentences = GeneratedSentences();
        var tools = ToolDescriptions(Shipped());

        Assert.All(Declared, d => Assert.True(tools.ContainsKey(d), $"{d} must be an MCP tool (a person's agent may read it, and simulate shows the refusal)."));
        Assert.Equal(Declared, tools.Where(t => Carries(t.Value, sentences)).Select(t => t.Key).Order(StringComparer.Ordinal));
        Assert.Equal(Declared, tools.Where(t => CarriesAny(t.Value, sentences)).Select(t => t.Key).Order(StringComparer.Ordinal));
    }
}
