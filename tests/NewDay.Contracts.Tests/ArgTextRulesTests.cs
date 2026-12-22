using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// The words of an error argument's fixed values (docs/specs/annual-report.md AR73, #89): the generator writes them per
/// argument, value and language, and refuses words a screen could not show in every language.
/// </summary>
public sealed class ArgTextRulesTests
{
    private static readonly ArgTextAttribute[] Prior = [new("column", "prior", "en", "prior"), new("column", "prior", "et", "eelmisel aastal")];

    private static (JsonObject? Args, List<string> Problems) Build(string en, string et, params ArgTextAttribute[] words)
    {
        var problems = new List<string>();
        return (MessageCatalog.ArgTexts(words, new JsonObject { ["en"] = en, ["et"] = et }, "X.Code", problems), problems);
    }

    [Fact]
    public void The_words_are_listed_by_argument_value_and_language()
    {
        var (args, problems) = Build("Fails in the {column} year.", "Ei klapi {column}.", Prior);

        Assert.Empty(problems);
        Assert.Equal("""{"column":{"prior":{"en":"prior","et":"eelmisel aastal"}}}""", args!.ToJsonString());
        Assert.Null(Build("Fails.", "Ei klapi.").Args);
    }

    [Theory]
    [InlineData("Fails.", "Ei klapi {column}.")]
    [InlineData("Fails in {column:date}.", "Ei klapi {column:date}.")]
    public void Words_for_an_argument_the_message_does_not_show_as_it_is_are_refused(string en, string et) =>
        Assert.Contains(Build(en, et, Prior).Problems, p => p.Contains("does not name as {column}", StringComparison.Ordinal));

    [Fact]
    public void Words_missing_in_one_language_are_refused() =>
        Assert.Contains(Build("In the {column} year.", "Aastal {column}.", Prior[1]).Problems, p => p.Contains("languages of the message", StringComparison.Ordinal));
}
