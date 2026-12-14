using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec currencies §8.1 decision 9 (#741): <see cref="ErrorTexts"/> gives a code's English catalogue text filled from args,
/// from the same code assemblies the UI metadata's <c>messages</c> are built from. <c>{name}</c> and <c>{name:kind}</c> take
/// the arg's raw invariant value whatever the kind; an optional part <c>[…]</c> shows only when it has all its args; a
/// missing arg fills as empty text; a code without a text gives the code itself.
/// </summary>
public sealed partial class ErrorTextsTests
{
    private static readonly Lazy<ModuleCatalog> Shipped = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ErrorTexts> Texts = new(() => ErrorTexts.For(Shipped.Value));

    private static string Fill(string code, params (string Name, string Value)[] args) =>
        Texts.Value.Fill(code, args.Length == 0 ? null : args.ToDictionary(a => a.Name, a => a.Value, StringComparer.Ordinal));

    [Fact]
    public void X81_the_text_of_a_code_without_args_is_its_english_catalogue_text() =>
        Assert.Equal("The exchange rate source could not be read. Try again later.", Fill("currency.source-unavailable"));

    [Fact]
    public void X85_the_customer_blocked_text() =>
        Assert.Equal("The customer is blocked.", Fill("customer.blocked"));

    [Fact]
    public void Dates_fill_with_their_raw_invariant_value()
    {
        // [SCENARIO] X88(c) uses period.closed: {from:date}–{to:date} … {date:date}, filled as yyyy-MM-dd, never localized.
        Assert.Equal(
            "The period 2026-11-01–2026-11-30 is closed; nothing can be posted on 2026-11-02.",
            Fill("period.closed", ("from", "2026-11-01"), ("to", "2026-11-30"), ("date", "2026-11-02")));
    }

    [Fact]
    public void Numbers_fill_with_their_raw_invariant_value()
    {
        Assert.Equal(
            "Answering the rule toy.slot would read more than 5000 records (toy.provider reads too much).",
            Fill("kernel.rule-reads-exceeded", ("slot", "toy.slot"), ("provider", "toy.provider"), ("max", "5000")));
    }

    [Fact]
    public void A_command_kind_fills_with_its_contract_name()
    {
        Assert.Equal(
            "customer.update runs only when a person asks for it, never as a command that another command adds.",
            Fill("kernel.governance-not-follow-up", ("command", "customer.update")));
    }

    [Fact]
    public void An_optional_part_shows_only_when_it_has_all_its_args()
    {
        Assert.Equal("SI-1 (D-7) has only 434.00 open.", Fill("bank-entry.proposal-amount-exceeds-open", ("application", "SI-1"), ("document", "D-7"), ("open", "434.00")));
        Assert.Equal("SI-1 has only 434.00 open.", Fill("bank-entry.proposal-amount-exceeds-open", ("application", "SI-1"), ("open", "434.00")));
    }

    [Fact]
    public void A_missing_arg_fills_as_empty_text()
    {
        Assert.Equal(
            "The period 2026-11-01–2026-11-30 is closed; nothing can be posted on .",
            Fill("period.closed", ("from", "2026-11-01"), ("to", "2026-11-30")));
        Assert.Equal("This plan was rejected ().", Fill("approval.rejected"));
    }

    [Fact]
    public void An_arg_fills_the_rejection_reason() =>
        Assert.Equal("This plan was rejected (suspicious).", Fill("approval.rejected", ("reason", "suspicious")));

    [Fact]
    public void A_code_without_a_text_gives_the_code_itself()
    {
        Assert.Equal("toy.retired-code", Fill("toy.retired-code"));
        Assert.Equal("toy.retired-code", Fill("toy.retired-code", ("reason", "x")));
    }

    [Fact]
    public void Args_that_no_placeholder_names_change_nothing() =>
        Assert.Equal("The customer is blocked.", Fill("customer.blocked", ("customerId", "00000000-0000-4000-8000-000000000001")));

    [Fact]
    public void Every_code_of_the_ui_metadata_without_placeholders_fills_as_its_english_message()
    {
        // Decision 9: the queue and the screens read one catalogue.
        var errors = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!["messages"]!["errors"], exactMatch: false);
        var checkedCodes = 0;
        foreach (var (code, texts) in errors)
        {
            var english = (string?)texts?["message"]?["en"];
            if (english is null || PlaceholderOrOptional().IsMatch(english))
            {
                continue;
            }

            Assert.Equal(english, Fill(code));
            checkedCodes++;
        }

        Assert.True(checkedCodes > 100, $"Expected the shipped catalogue's codes; checked {checkedCodes}.");
    }

    [GeneratedRegex("[{\\[]", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderOrOptional();
}
