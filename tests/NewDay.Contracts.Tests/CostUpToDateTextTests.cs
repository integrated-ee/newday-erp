using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// <c>production.cost-up-to-date</c> as a screen shows it, from the catalogue: with the arg <c>notice</c> (MF348: the order's
/// postings are costed, its notices are not) the text says what still waits; without it, only that the cost is up to date. The
/// generator checks that the Estonian text has the same optional part.
/// </summary>
public sealed class CostUpToDateTextTests
{
    private const string Code = "production.cost-up-to-date";

    [Fact]
    public void The_text_names_the_notices_that_wait_and_only_then()
    {
        var texts = ErrorTexts.For(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

        Assert.Equal("The production cost is up to date.", texts.Fill(Code, new Dictionary<string, string> { ["order"] = "MO-1" }));
        Assert.Equal(
            "The production cost is up to date as far as the order's own postings go; its cost notices from 2 on wait to be applied.",
            texts.Fill(Code, new Dictionary<string, string> { ["order"] = "MO-1", ["notice"] = "2" }));
    }
}
