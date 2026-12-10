using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>A line whose member claims to be server-filled; only a command's own members may be (spec Q5).</summary>
public sealed record FillLine(string Name, [ServerFilled] string? Secret = null);

/// <summary>A command with a server-filled member below its own members.</summary>
[ContractName("fillnested.set")]
public sealed record FillNestedSet(Guid CommandId, IReadOnlyList<FillLine> Lines) : Command(CommandId);

public sealed class FillNestedModule : IModule
{
    public string Name => "fillnested";

    public void Register(IModuleBuilder builder) => builder.Handle<FillNestedSet>((_, _) => Decision.None);
}

/// <summary>
/// docs/specs/platform-hooks-invites.md Q5 (#264), added by the implementer after review: a <c>[ServerFilled]</c> member
/// below a command's own members would be neither left out nor refused, so generation refuses it. No Docker.
/// </summary>
public sealed class ServerFilledNestedTests
{
    [Fact]
    public void A_nested_server_filled_member_is_refused_at_generation_naming_command_and_path()
    {
        var error = Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build([new FillNestedModule()])));

        Assert.Contains(error.Problems, p => p.Contains("fillnested.set", StringComparison.Ordinal) && p.Contains("lines[].secret", StringComparison.Ordinal));
    }
}
