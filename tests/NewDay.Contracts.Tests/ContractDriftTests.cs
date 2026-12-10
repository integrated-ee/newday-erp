using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Compares rendered contract files with the checked-in ones. With NEWDAY_UPDATE_CONTRACTS=1 it writes
/// them instead (and passes), which is how the files are created and how an intended change is accepted.
/// </summary>
public static class ContractSnapshots
{
    public const string UpdateVariable = "NEWDAY_UPDATE_CONTRACTS";

    /// <summary>The repository root: the folder holding NewDay.slnx.</summary>
    public static string RepoRoot { get; } = FindRoot();

    public static bool Updating => Environment.GetEnvironmentVariable(UpdateVariable) == "1";

    /// <summary>Checks (or, when updating, writes) every rendered file under <paramref name="folder"/>, relative to the repo root.</summary>
    public static void Verify(IReadOnlyDictionary<string, string> rendered, string folder)
    {
        var directory = Path.Combine(RepoRoot, folder);
        if (Updating)
        {
            Directory.CreateDirectory(directory);
            foreach (var (name, content) in rendered)
            {
                File.WriteAllText(Path.Combine(directory, name), content);
            }

            return;
        }

        var problems = new List<string>();
        foreach (var (name, content) in rendered.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var path = Path.Combine(directory, name);
            if (!File.Exists(path))
            {
                problems.Add($"{folder}/{name} is missing.");
                continue;
            }

            var checkedIn = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
            if (!string.Equals(checkedIn, content, StringComparison.Ordinal))
            {
                problems.Add(FormattableString.Invariant($"{folder}/{name} is stale (first difference at line {FirstDifferentLine(checkedIn, content)})."));
            }
        }

        if (problems.Count > 0)
        {
            string[] message =
            [
                "The generated contracts differ from the checked-in files:",
                .. problems.Select(p => " - " + p),
                "A command or event record (or the generator) changed, so a public contract changed.",
                "Check the change is intended: shipped contract names and members must stay compatible.",
                "Then regenerate the files and commit them with the change:",
                $"  bash:       {UpdateVariable}=1 dotnet test tests/NewDay.Contracts.Tests",
                $"  PowerShell: $env:{UpdateVariable}='1'; dotnet test tests/NewDay.Contracts.Tests; Remove-Item Env:{UpdateVariable}",
            ];
            Assert.Fail(string.Join(Environment.NewLine, message));
        }
    }

    private static int FirstDifferentLine(string a, string b)
    {
        var left = a.Split('\n');
        var right = b.Split('\n');
        var line = 0;
        while (line < left.Length && line < right.Length && string.Equals(left[line], right[line], StringComparison.Ordinal))
        {
            line++;
        }

        return line + 1;
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NewDay.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("NewDay.slnx not found above " + AppContext.BaseDirectory);
    }
}

/// <summary>Scenario M1: "CI fails if they drift". The generated contracts are checked in and compared on every test run.</summary>
public sealed class ContractDriftTests
{
    private static readonly string[] FileNames = ["mcp-tools.json", "openapi.json", "ui-metadata.json"];

    [Fact]
    public void The_checked_in_distribution_contracts_match_the_generated_ones()
    {
        // [SCENARIO] contracts/ is what external agents and UIs build against; a record change that
        // is not reflected there (or a generator that is not deterministic) must fail CI.
        // As the server serves them: with the scope each command needs, from the scope catalog that authorizes it (#221).
        var contracts = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor, global::NewDay.Host.Identity.ScopeCatalog.Default.Labels);

        ContractSnapshots.Verify(ContractFiles.Render(contracts), "contracts");
    }

    [Fact]
    public void The_toy_module_snapshots_match_the_generated_ones()
    {
        // [SCENARIO] The shipped modules have few commands yet; the toy module exercises every
        // generator feature (labels, hints, scale, enums, dates, nested lines), so its snapshots make
        // any change in generator output visible in review.
        ContractSnapshots.Verify(ContractFiles.Render(ToyHost.ToyContracts()), "tests/NewDay.Contracts.Tests/Snapshots/toy");
    }

    [Fact]
    public void Rendering_gives_the_three_files()
    {
        // [SCENARIO] The file names are referenced by CI and by external clients.
        var files = ContractFiles.Render(ToyHost.ToyContracts());

        Assert.Equal(FileNames, files.Keys.Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Rendering_is_deterministic_across_independent_generations()
    {
        // [SCENARIO] Two builds of the same code must give byte-identical files, or the drift check
        // would fail at random.
        var first = ContractFiles.Render(ToyHost.ToyContracts());
        var second = ContractFiles.Render(ToyHost.ToyContracts());

        foreach (var name in FileNames)
        {
            Assert.Equal(first[name], second[name]);
        }
    }

    [Fact]
    public void Rendered_files_are_indented_json_with_lf_line_endings_and_one_trailing_newline()
    {
        // [SCENARIO] The repo stores text with LF (.gitattributes eol=lf); CRLF or a missing final
        // newline would show as a change on every platform switch.
        foreach (var content in ContractFiles.Render(ToyHost.ToyContracts()).Values)
        {
            Assert.DoesNotContain("\r", content, StringComparison.Ordinal);
            Assert.EndsWith("}\n", content, StringComparison.Ordinal); // so exactly one trailing newline
            Assert.Contains("\n  \"", content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Rendered_files_hold_exactly_the_generated_json()
    {
        // [SCENARIO] The files are the contracts, not a second hand-written definition (design rule 5).
        var contracts = ToyHost.ToyContracts();
        var files = ContractFiles.Render(contracts);

        Assert.True(JsonNode.DeepEquals(contracts.ToOpenApi(), JsonNode.Parse(files["openapi.json"])), "openapi.json must equal ToOpenApi().");
        Assert.True(JsonNode.DeepEquals(contracts.ToMcpTools(), JsonNode.Parse(files["mcp-tools.json"])), "mcp-tools.json must equal ToMcpTools().");
        Assert.True(JsonNode.DeepEquals(contracts.ToUiMetadata(), JsonNode.Parse(files["ui-metadata.json"])), "ui-metadata.json must equal ToUiMetadata().");
    }

    [Fact]
    public void Non_ascii_letters_are_written_as_is()
    {
        // [SCENARIO] Estonian labels must be readable in review diffs: "Arve väljastamine", not
        // "Arve väljastamine".
        var ui = ContractFiles.Render(ToyHost.ToyContracts())["ui-metadata.json"];

        Assert.Contains("Arve väljastamine", ui, StringComparison.Ordinal);
        Assert.DoesNotContain("\\u00e4", ui, StringComparison.OrdinalIgnoreCase);
    }
}
