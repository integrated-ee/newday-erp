using NewDay.Kernel;

namespace NewDay.Contracts.Tests.Toy;

// Modules that exist only to break or probe contract generation.

// "clash.a-b" and "clash.a.b" are distinct contract names that both become the MCP tool "clash_a_b".
[ContractName("clash.a-b")]
public sealed record ClashDash(Guid CommandId) : Command(CommandId);

[ContractName("clash.a.b")]
public sealed record ClashDot(Guid CommandId) : Command(CommandId);

public sealed class ClashModule : IModule
{
    public string Name => "clash";

    public void Register(IModuleBuilder builder) =>
        builder
            .Handle<ClashDash>((_, _) => Decision.None)
            .Handle<ClashDot>((_, _) => Decision.None);
}

// 72 characters: a valid contract name whose tool name exceeds the 64 characters providers accept.
[ContractName(LongNameModule.ContractName)]
public sealed record LongNamedCommand(Guid CommandId) : Command(CommandId);

public sealed class LongNameModule : IModule
{
    public const string ContractName = "long.this-command-name-is-far-too-long-to-be-a-tool-name-anywhere-at-all";

    public string Name => "long";

    public void Register(IModuleBuilder builder) => builder.Handle<LongNamedCommand>((_, _) => Decision.None);
}

// Variants of one contract, "ver.rename", for the version fingerprint. Each has an explicit English
// label, so the C# type name never reaches the contract (it may change freely).

// The baseline.
[ContractName("ver.rename")]
[Label("en", "Rename")]
public sealed record RenameV1(Guid CommandId, string Name) : Command(CommandId);

// The same contract under another C# name: the version must not change.
[ContractName("ver.rename")]
[Label("en", "Rename")]
public sealed record RenameV1Renamed(Guid CommandId, string Name) : Command(CommandId);

// One more member: the version must change.
[ContractName("ver.rename")]
[Label("en", "Rename")]
public sealed record RenameV2(Guid CommandId, string Name, int Count) : Command(CommandId);

// Only a member label differs: the label is part of the schema (title, x-labels), so the version must change.
[ContractName("ver.rename")]
[Label("en", "Rename")]
public sealed record RenameV3(Guid CommandId, [Label("en", "New name")] string Name) : Command(CommandId);

public sealed class VersionModule<TCommand> : IModule
    where TCommand : Command
{
    public string Name => "ver";

    public void Register(IModuleBuilder builder) => builder.Handle<TCommand>((_, _) => Decision.None);
}
