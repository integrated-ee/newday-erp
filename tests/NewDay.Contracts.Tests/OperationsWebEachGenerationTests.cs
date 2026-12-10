using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Review of #512, m5: an <c>Each</c> (operations-web.md "Each (one plan from a list)") is checked when the catalog or the
/// contracts are generated, like a related list or an OpenField: a query no module registers, a filter its query does not
/// declare, or a <c>$row.&lt;member&gt;</c> its query's rows lack is a generation problem naming the action and the bad
/// name. The toy extends the shipped <c>cost-version</c> record with a second Each action on <c>standard-cost.set</c>.
/// </summary>
public sealed class OperationsWebEachGenerationTests
{
    private static readonly Dictionary<string, string> SelfVersion = new(StringComparer.Ordinal) { ["versionCode"] = "$self" };

    private static RecordActionEach Each(string query = "standard-cost.version-items", string filter = "versionCode", string rowMember = "itemNo") =>
        new(
            query,
            new Dictionary<string, string>(StringComparer.Ordinal) { [filter] = "$self", ["costingMethod"] = "standard" },
            new Dictionary<string, string>(StringComparer.Ordinal) { ["itemNo"] = "$row." + rowMember, ["versionCode"] = "$self" },
            []);

    private sealed class EachToy(RecordActionEach each) : IModule
    {
        public string Name => "each-toy";

        public void Register(IModuleBuilder builder) =>
            builder.ExtendRecord("cost-version", actions: [new RecordAction("standard-cost.set", SelfVersion, Each: each)]);
    }

    /// <summary>Builds the catalog and generates the contracts; the problems either step reports, or null.</summary>
    private static string? Problems(RecordActionEach each)
    {
        var error = Xunit.Record.Exception(() => ContractSet.Generate(ModuleCatalog.Build([.. global::NewDay.Server.Distribution.Modules(), new EachToy(each)])));
        return error switch
        {
            null => null,
            ModuleCatalogException m => string.Join(" | ", m.Problems) + " " + m.Message,
            ContractGenerationException g => string.Join(" | ", g.Problems) + " " + g.Message,
            _ => error.GetType().Name + ": " + error.Message,
        };
    }

    [Fact]
    public void A_valid_each_generates()
    {
        Assert.Null(Problems(Each()));
    }

    [Fact]
    public void An_each_naming_an_unknown_query_is_a_generation_problem()
    {
        var problems = Problems(Each(query: "no.such-query"));

        Assert.NotNull(problems);
        Assert.Contains("no.such-query", problems, StringComparison.Ordinal);
        Assert.Contains("standard-cost.set", problems, StringComparison.Ordinal);
    }

    [Fact]
    public void An_each_filter_the_query_does_not_declare_is_a_generation_problem()
    {
        var problems = Problems(Each(filter: "noSuchFilter"));

        Assert.NotNull(problems);
        Assert.Contains("noSuchFilter", problems, StringComparison.Ordinal);
        Assert.Contains("standard-cost.version-items", problems, StringComparison.Ordinal);
    }

    [Fact]
    public void An_each_row_member_the_rows_lack_is_a_generation_problem()
    {
        var problems = Problems(Each(rowMember: "noSuchMember"));

        Assert.NotNull(problems);
        Assert.Contains("noSuchMember", problems, StringComparison.Ordinal);
    }
}
