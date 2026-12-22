using System.Text.RegularExpressions;
using NewDay.Kernel;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// #407: the <c>inbox.complete</c> refusal for a record that is not <c>category/key</c> of the company (spec IN13,
/// <c>inbox.record-invalid</c>) taught the example <c>purchase.invoice/{company}:PI-1</c>, a category no module has (the
/// posted invoice's stream is <c>purchasing.invoice/...</c>); agents copied it into <c>attachment.add</c>. The text may give
/// an example, but only of a category some installed module reads records of.
/// </summary>
public sealed partial class InboxCompleteRecordTextTests
{
    /// <summary>A stream category followed by '/' in running text, e.g. <c>purchasing.invoice/</c>.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9.-])([a-z][a-z0-9-]*(?:\.[a-z0-9-]+)+)/", RegexOptions.CultureInvariant)]
    private static partial Regex CategoryExample();

    [Theory]
    [InlineData("PI-1")]
    [InlineData("purchasing.invoice/")]
    [InlineData("purchasing.invoice/00000000-0000-0000-0000-0000000000c2:PI-1")]
    public void The_record_refusal_of_inbox_complete_teaches_no_category_that_no_module_has(string record)
    {
        // [SCENARIO] #407: fix the inbox.complete error text that teaches purchase.invoice/...
        var result = InboxScenario().GivenExecuted(Upload(P1))
            .When(new CompleteInboxItem(Id(), ItemOf(P1), record))
            .ThenRefused(InboxErrors.RecordInvalid, "record");

        var error = Assert.Single(result.Executed.Errors, e => e.Code == InboxErrors.RecordInvalid);
        var recordCategories = ModuleCatalog.Build(ClassifyingModules()).RecordReads.Select(r => r.Category).ToHashSet(StringComparer.Ordinal);
        foreach (var said in new[] { error.Message, error.Suggestion?.Reason }.OfType<string>())
        {
            // What the caller sent may be echoed; the rest is the module's own text.
            var own = said.Replace(record, "", StringComparison.Ordinal);
            Assert.DoesNotContain("purchase.invoice/", own, StringComparison.Ordinal);
            foreach (var category in CategoryExample().Matches(own).Select(m => m.Groups[1].Value))
            {
                Assert.True(recordCategories.Contains(category), $"The refusal teaches the category '{category}', which no installed module reads records of: {said}");
            }
        }
    }
}
