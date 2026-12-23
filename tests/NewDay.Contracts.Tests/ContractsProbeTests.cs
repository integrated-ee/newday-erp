using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>Throwaway probe, never merged: prints the lines of the shipped contract files that the generator would write differently.</summary>
public sealed class ContractsProbeTests
{
    [Fact]
    public void Lines_that_differ()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor, global::NewDay.Host.Identity.ScopeCatalog.Default.Labels);
        var text = new List<string>();
        foreach (var (name, content) in ContractFiles.Render(contracts))
        {
            var old = File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", name)).Split('\n');
            var now = content.Split('\n');
            text.Add($"{name} has {old.Length} lines and should have {now.Length}");
            text.AddRange(Enumerable.Range(0, Math.Min(old.Length, now.Length)).Where(i => !string.Equals(old[i], now[i], StringComparison.Ordinal)).Take(8).Select(i => $"{name}:{i + 1} should be {now[i].Trim()}"));
        }

        Assert.Fail("MEASURED " + string.Join(" | ", text));
    }
}
