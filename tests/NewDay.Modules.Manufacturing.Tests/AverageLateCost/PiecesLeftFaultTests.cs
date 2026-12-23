using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>Throwaway: with one place of the fix of #1069 broken on purpose, the test for it must fail. Run alone, with a filter.</summary>
[Collection("One at a time: the fault is a static value")]
public sealed class PiecesLeftFaultTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(0, "cases")]
    [InlineData(0, "pace")]
    [InlineData(0, "version before")]
    [InlineData(0, "old books")]
    [InlineData(0, "before 911")]
    [InlineData(0, "documents")]
    [InlineData(100, "documents")]
    [InlineData(1, "cases")]
    [InlineData(2, "documents")]
    [InlineData(3, "cases")]
    [InlineData(4, "cases")]
    [InlineData(5, "pace")]
    [InlineData(6, "documents")]
    [InlineData(7, "old books")]
    [InlineData(8, "before 911")]
    [InlineData(9, "old books")]
    [InlineData(10, "old books")]
    [InlineData(11, "version before")]
    [InlineData(12, "cases")]
    [InlineData(13, "cases")]
    [InlineData(1, "documents")]
    [InlineData(4, "documents")]
    [InlineData(12, "documents")]
    [InlineData(13, "documents")]
    public async Task Is_noticed(int fault, string test)
    {
        CountingReads.Mutant = fault;
        try
        {
            var tests = new PiecesLeftTests();
            var failed = await Record.ExceptionAsync(() => test switch
            {
                "cases" => EachAsync(PiecesLeftKit.Names.SelectMany(n => new[] { false, true }.Select(first => (n, first))), x => tests.COST144_every_case_has_its_amounts(x.n, x.first, false)),
                "pace" => EachAsync(PiecesLeftKit.Names, n => tests.COST145_however_costing_runs_every_line_costs_the_same(n)),
                "version before" => tests.COST146_what_the_version_before_began_ends_as_it_began(),
                "old books" => tests.COST147_in_old_books_what_was_there_before_the_receipt_is_looked_for_only_when_a_reversal_needs_it(true, 0),
                "before 911" => tests.COST149_a_reversal_costed_before_911_leaves_its_part_where_it_was(),
                "documents" => new PiecesLeftPropertyTests(output).COST148_every_line_gets_the_pieces_that_the_rule_gives_it(),
                _ => throw new ArgumentOutOfRangeException(nameof(test)),
            });
            output.WriteLine($"{fault} {test}: {failed?.GetType().Name} {failed?.Message}");
            Assert.False(fault == 100, failed?.Message);
            Assert.True(fault == 0 ? failed is null : failed is not null, $"{(fault == 0 ? "Without a fault this fails" : $"Fault {fault} is not noticed by")}: {test}. {failed}");
        }
        finally
        {
            CountingReads.Mutant = 0;
        }
    }

    private static async Task EachAsync<T>(IEnumerable<T> cases, Func<T, Task> run)
    {
        foreach (var x in cases)
        {
            await run(x);
        }
    }
}
