using System.Runtime.CompilerServices;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// This project has commands of its own under the contract names of shipped ones (<see cref="RecordingKernel.Modules"/>). The kernel
/// knows contract names per process: once both types are loaded, it refuses to store such a command for approval. The fakes are
/// therefore loaded before the first test, so a test that wants to store one fails every time, also when its class runs alone, and
/// not only when another class ran before it. Such a test takes a command that is not faked, for example <c>customer.update</c> or
/// <c>account.create</c>.
/// </summary>
public sealed class FakedCommandsTests
{
    private static IReadOnlyList<string> _loaded = [];

#pragma warning disable CA2255 // The test assembly is an executable.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void LoadFakes() =>
        _loaded = [.. ModuleCatalog.Build(RecordingKernel.Modules).Commands.Values.Order(StringComparer.Ordinal)];

    [Fact]
    public void The_shipped_commands_this_project_fakes_are_these_and_are_loaded_before_the_first_test()
    {
        var shipped = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        var names = shipped.Commands.Values.Concat(shipped.KernelCommands.Values).ToHashSet(StringComparer.Ordinal);

        var faked = typeof(FakedCommandsTests).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Command)))
            .Select(ContractNameAttribute.Of)
            .Where(n => n is not null && names.Contains(n))
            .Order(StringComparer.Ordinal);

        // A new fake belongs in RecordingKernel.Modules and in this list.
        Assert.Equal(["company.create", "customer.create", "sales.post-invoice"], faked);
        Assert.Equal(["company.create", "customer.create", "sales.post-invoice"], _loaded);
    }
}
