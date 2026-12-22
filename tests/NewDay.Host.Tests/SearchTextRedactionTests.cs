using NewDay.ServiceDefaults;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/global-search.md GS46, added by the implementer: the forms a URL carries the search text in, beside the plain
/// one the host tests send. No Docker.
/// </summary>
public sealed class SearchTextRedactionTests
{
    [Theory]
    [InlineData("?q=mari&limit=5", "?q=***&limit=5")]
    [InlineData("?limit=5&q=mari", "?limit=5&q=***")]
    [InlineData("?Q=mari", "?Q=***")] // query names are read regardless of case
    [InlineData("?%71=mari&x=1", "?%71=***&x=1")]
    [InlineData("?q=O'Neill+%26+pojad", "?q=***")]
    [InlineData("GET http://localhost/search?q=p%C3%B5hja - 200", "GET http://localhost/search?q=*** - 200")]
    [InlineData("?returnUrl=%2Fcustomers%3Fq%3Dmari", "?returnUrl=%2Fcustomers%3Fq%3D***")]
    [InlineData("?q=a&q=b", "?q=***&q=***")]
    [InlineData("q=48001010007&limit=7", "q=***&limit=7")] // a trace's url.query may stand without the question mark
    [InlineData("q=mari", "q=***")]
    [InlineData("Q=mari&x=1", "Q=***&x=1")]
    public void The_search_text_is_masked(string text, string expected) => Assert.Equal(expected, SearchTextRedaction.Redact(text));

    [Theory]
    [InlineData("?faq=1&limit=5")]
    [InlineData("seq=12")]
    [InlineData("faq=1&limit=5")]
    [InlineData("?q=")]
    [InlineData("nothing here")]
    public void Any_other_text_is_the_same_instance(string text) => Assert.Same(text, SearchTextRedaction.Redact(text));
}
