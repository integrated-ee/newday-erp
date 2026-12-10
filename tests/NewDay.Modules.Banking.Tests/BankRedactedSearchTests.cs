using NewDay.Kernel;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// docs/specs/agent-redaction.md (#576) AR8 and decision 7 in the module: a redacted reader's <c>q</c> never matches a
/// counterparty name or a remittance text (the scan search passes them through <c>request.Visible</c>), and still matches
/// the visible references. A person's request sets the flag (decision 13).
/// </summary>
public sealed class BankRedactedSearchTests
{
    [Theory]
    [InlineData("acme")]
    [InlineData("tarnija")]
    [InlineData("teenustasu")]
    [InlineData("viitenumber")]
    public async Task AR8_a_redacted_readers_search_by_an_untrusted_value_finds_nothing_in_either_bank_list(string q)
    {
        // [SCENARIO] AR8: q is an untrusted member's value of rows whose other members do not match it.
        var kernel = WithS1();

        var person = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(search: q));
        var redacted = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(search: q, person: false));
        var proposals = await BankReads.AllAsync<BankProposalListRow>(kernel, BankReadNames.ProposalList, BankReads.Request(search: q, person: false));

        Assert.NotEmpty(person);
        Assert.Empty(redacted);
        Assert.Empty(proposals);
    }

    [Fact]
    public async Task AR8_a_redacted_reader_still_finds_rows_by_the_bank_reference_and_the_structured_reference()
    {
        // [SCENARIO] AR15's G half in the module: visible searchable members keep matching.
        var kernel = WithS1();
        var all = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request());
        foreach (var row in all)
        {
            foreach (var value in new[] { row.BankReference, row.Reference }.OfType<string>())
            {
                var redacted = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(search: value, person: false));
                Assert.Contains(redacted, r => r.Id == row.Id);
                Assert.All(redacted, r => Assert.True(r.BankReference?.StartsWith(value, StringComparison.OrdinalIgnoreCase) == true || r.Reference?.StartsWith(value, StringComparison.OrdinalIgnoreCase) == true, $"q={value} matched {r.Id} by a hidden member."));
            }
        }
    }
}
