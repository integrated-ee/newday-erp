using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #814 in the generated messages of the shipped distribution: the refusal of <c>production.adjust-cost</c> for a cost notice
/// whose posting is not costed yet has its text and its next step in English and Estonian, as other errors have. The args are
/// those the refusal carries (<c>NotCostedTests</c> in the manufacturing tests): <c>order</c>, <c>posting</c>, <c>notice</c>.
/// </summary>
public sealed partial class PostingNotCostedErrorTests
{
    private const string Code = "production.posting-not-costed";

    /// <summary>The refusal the other way round: a posting waits for earlier notices.</summary>
    private const string Reverse = "production.source-pending";

    private static readonly string[] Args = ["order", "posting", "notice"];

    private static readonly Lazy<JsonObject> Errors = new(() =>
        Obj(Obj(ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata()["messages"])["errors"]));

    [GeneratedRegex("\\{([^}:]*)[^}]*\\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    private static string Text(string code, string part, string language)
    {
        var text = (string?)Errors.Value[code]?[part]?[language];
        Assert.False(string.IsNullOrWhiteSpace(text), $"{code} needs a {part} in '{language}'.");
        return text!;
    }

    [Theory]
    [InlineData("en")]
    [InlineData("et")]
    public void The_refusal_says_which_posting_of_which_order_waits_and_what_to_do_in_every_language(string language)
    {
        // [SCENARIO] #814: a person reads the order and the posting in the text; no placeholder is one the refusal does not fill.
        var message = Text(Code, "message", language);
        var nextStep = Text(Code, "nextStep", language);

        Assert.Contains("{order}", message, StringComparison.Ordinal);
        Assert.Contains("{posting}", message, StringComparison.Ordinal);
        Assert.All(Placeholder().Matches(message + nextStep).Select(p => p.Groups[1].Value), name => Assert.Contains(name, Args));
    }

    [Theory]
    [InlineData("message")]
    [InlineData("nextStep")]
    public void Each_language_has_its_own_text_and_none_is_the_reverse_refusals(string part)
    {
        // [SCENARIO] #814: "Apply the order's cost notices first" would send the reader back to the refused command.
        Assert.NotEqual(Text(Code, part, "en"), Text(Code, part, "et"));
        foreach (var language in new[] { "en", "et" })
        {
            Assert.NotEqual(Text(Reverse, part, language), Text(Code, part, language));
        }
    }
}
