using System.Text.RegularExpressions;

namespace NewDay.Architecture.Tests;

/// <summary>
/// #887: what waits for a person's approval "ootab kinnitamist" (kinnitama, kinnitus) in every Estonian text of the
/// product; never the other word (heaks kiitma, heakskiit), and never "ootab kinnitust" for the same thing. The web app's
/// own texts and the generated contracts have the same rule in <c>web/src/i18n/approvalTerm.test.ts</c>.
/// </summary>
public sealed partial class ApprovalTermTests
{
    /// <summary>
    /// Lines where the other word is right, such as a tax authority's own term: a part of the line, and why. None so far.
    /// </summary>
    private static readonly Dictionary<string, string> Exceptions = [];

    [Fact]
    public void Every_estonian_text_about_an_approval_uses_one_term()
    {
        var files = Repo.ProductProjects.SelectMany(Repo.SourceFiles).ToArray();
        Assert.True(files.Length > 500, $"Only {files.Length} source files were found.");

        var wrong = files
            .SelectMany(file => File.ReadLines(file).Select((line, i) => (Where: $"{Path.GetRelativePath(Repo.Root, file)}:{i + 1}", Line: line.Trim())))
            .Where(x => OtherWord().IsMatch(x.Line) && !Exceptions.Keys.Any(part => x.Line.Contains(part, StringComparison.Ordinal)))
            .Select(x => $"{x.Where}: {x.Line}")
            .ToArray();

        Assert.True(wrong.Length == 0, "Write \"ootab kinnitamist\" (kinnitama, kinnitus):" + Environment.NewLine + string.Join(Environment.NewLine, wrong));
    }

    [Theory]
    [InlineData("Ootab heakskiitu", true)]
    [InlineData("kui inimene selle heaks kiidab", true)]
    [InlineData("Kiida taotlus heaks", true)]
    [InlineData("See toiming ootab juba kinnitust", true)]
    [InlineData("Oota kinnitust", true)]
    [InlineData("heaks ei kiidetud", true)]
    [InlineData("ootab veel inimese kinnitust", true)]
    [InlineData("oodata kinnitust", true)]
    [InlineData("võib kinnitust oodata", true)]
    [InlineData("Ootab kinnitamist", false)]
    [InlineData("ootab veel inimese kinnitamist", false)]
    [InlineData("Kinnitust taotletud", false)]
    [InlineData("See kinnitus ei oota enam", false)]
    [InlineData("Palu kinnitust teiselt inimeselt.", false)]
    public void The_rule_finds_the_other_words_only(string text, bool other) => Assert.Equal(other, OtherWord().IsMatch(text));

    [GeneratedRegex(@"heaks(\s+\p{L}+){0,2}\s*-?kii?[dt]|\bkii?[dt]\p{L}*\s+(\p{L}+\s+){0,3}heaks|\boo[dt]a\p{L}*\s+(\p{L}+\s+){0,3}kinnitust|\bkinnitust\s+(\p{L}+\s+){0,3}oo[dt]a", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherWord();
}
