using System.Reflection;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Kernel;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec docs/specs/bank-web.md §8 (BW80, BW81) and the metadata parts of §4 and the model: the three new commands on every
/// surface, labelled en and et down to the posting line's fields; their events labelled; the bank queries' filters,
/// ranges and search in the UI metadata (an amount range included); and the payment file record's download.
/// </summary>
public sealed class BankWebSurfaceTests
{
    private static readonly string[] NewCommands = ["bank-entry.post-to-account", "bank-entry.reject-proposal", "bank-entry.reverse-posting"];

    private static ContractSet Contracts() => ContractSet.Generate(ModuleCatalog.Build(Server.Distribution.Modules()));

    private static JsonObject UiCommand(JsonObject ui, string name) =>
        ui["commands"]!.AsArray().Select(c => c!.AsObject()).SingleOrDefault(c => (string?)c["name"] == name)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no command {name}.");

    [Fact]
    public void BW80_the_bank_module_handles_the_three_new_commands()
    {
        // [SCENARIO] BW80
        var commands = ModuleCatalog.Build(AllModules()).Commands.Where(c => c.Key.Assembly == typeof(BankModule).Assembly).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);

        Assert.All(NewCommands, c => Assert.Contains(c, commands));
        Assert.Equal(
            ("bank-entry.post-to-account", "bank-entry.reverse-posting", "bank-entry.reject-proposal"),
            (ContractNameAttribute.Of(typeof(PostBankEntryToAccount)), ContractNameAttribute.Of(typeof(ReverseBankEntryPosting)), ContractNameAttribute.Of(typeof(RejectBankEntryProposal))));
    }

    [Fact]
    public void BW80_the_posting_line_and_every_new_command_field_have_one_label_per_language()
    {
        // [SCENARIO] BW80
        var problems = new List<string>();
        foreach (var type in new[] { typeof(PostBankEntryToAccount), typeof(ReverseBankEntryPosting), typeof(RejectBankEntryProposal), typeof(BankEntryPostingLine) })
        {
            if (type.IsAssignableTo(typeof(Command)))
            {
                problems.AddRange(Problems(type.Name, type.GetCustomAttributes<LabelAttribute>(inherit: false)));
            }

            foreach (var parameter in type.GetConstructors().Single().GetParameters().Where(p => p.Name != nameof(Command.CommandId)))
            {
                problems.AddRange(Problems($"{type.Name}.{parameter.Name}", parameter.GetCustomAttributes<LabelAttribute>()));
            }
        }

        Assert.Empty(problems);
        Assert.Equal(
            ("Post bank entry to account", "Kirjenda pangakanne kontole"),
            (Text(typeof(PostBankEntryToAccount), "en"), Text(typeof(PostBankEntryToAccount), "et")));
    }

    [Fact]
    public void BW80_the_new_commands_are_mcp_tools_with_their_titles_and_take_payment_post_without_step_up()
    {
        // [SCENARIO] BW80
        var contracts = Contracts();
        var tools = contracts.ToMcpTools()["tools"]!.AsArray().Select(t => t!.AsObject()).ToDictionary(t => (string)t["name"]!, StringComparer.Ordinal);

        Assert.Equal("Post bank entry to account", (string?)tools["bank_entry_post_to_account"]["title"]);
        Assert.Equal("Reverse bank entry posting", (string?)tools["bank_entry_reverse_posting"]["title"]);
        Assert.Equal("Reject match proposal", (string?)tools["bank_entry_reject_proposal"]["title"]);
        var marked = ModuleCatalog.Build(Server.Distribution.Modules()).Commands.Where(c => RequiresRecentSignInAttribute.IsOn(c.Key)).Select(c => c.Value).ToArray();
        Assert.DoesNotContain(marked, NewCommands.Contains);
    }

    [Fact]
    public void BW80_the_ui_metadata_makes_the_posting_line_fields_pickers_and_money()
    {
        // [SCENARIO] BW80
        var ui = Contracts().ToUiMetadata();
        var command = UiCommand(ui, "bank-entry.post-to-account");
        var properties = command["schema"]!["properties"]!.AsObject();
        var line = properties["lines"]!["items"]!["properties"]!.AsObject();

        Assert.Equal("Kirjenda pangakanne kontole", (string?)command["labels"]!["et"]);
        Assert.Equal("posting-account", (string?)line["account"]!["x-reference"]);
        Assert.Equal("tax-category", (string?)line["taxCategory"]!["x-reference"]);
        Assert.True((bool?)line["amount"]!["x-money"]);
        Assert.Equal("vendor", (string?)properties["vendorId"]!["x-reference"]);
        Assert.Equal("customer", (string?)properties["customerId"]!["x-reference"]);
        Assert.Equal(["commandId", "entryId", "lines"], command["schema"]!["required"]!.AsArray().Select(r => (string)r!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void BW81_the_new_events_are_labelled_in_estonian()
    {
        // [SCENARIO] BW81
        var ui = Contracts().ToUiMetadata();
        var events = ui["events"]!.AsArray().Select(e => e!.AsObject()).ToDictionary(e => (string)e["name"]!, StringComparer.Ordinal);

        Assert.Equal("Pangakanne kirjendatud kontole", (string?)events["bank.entry-posted-to-account"]["labels"]!["et"]);
        Assert.Equal("Pangakande kirjendus tühistatud", (string?)events["bank.entry-posting-reversed"]["labels"]!["et"]);
        Assert.Equal("Sobitamise ettepanek tagasi lükatud", (string?)events["bank.entry-proposal-rejected"]["labels"]!["et"]);
    }

    [Fact]
    public void BW42_the_entry_list_metadata_has_a_booking_date_and_an_amount_range_and_status_options()
    {
        // [SCENARIO] BW42 / model "Amount ranges": the UI metadata lists the amount range like a date range.
        var ui = Contracts().ToUiMetadata();
        var query = ui["queries"]!.AsArray().Select(q => q!.AsObject()).Single(q => (string?)q["name"] == BankReadNames.EntryList);

        Assert.Equal(BankReadNames.Entry, (string?)query["entity"]);
        Assert.Equal(["amount", "bookingDate"], query["ranges"]!.AsArray().Select(r => (string)r!).Order(StringComparer.Ordinal));
        Assert.Equal("-bookingDate", (string?)query["defaultSort"]);
        var status = query["columns"]!.AsArray().Select(c => c!.AsObject()).Single(c => (string?)c["name"] == "status");
        Assert.Contains("Kirjendatud kontole", status.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void BW51_the_payment_file_record_metadata_offers_the_download_hidden_when_cancelled()
    {
        // [SCENARIO] BW51 / model "Downloads on records"
        var ui = Contracts().ToUiMetadata();
        var record = ui["records"]!.AsArray().Select(r => r!.AsObject()).Single(r => (string?)r["entity"] == BankReadNames.PaymentFile);

        var download = Assert.Single(record["downloads"]!.AsArray())!.AsObject();
        Assert.Equal("/bank/payment-files/{id}", (string?)download["route"]);
        Assert.Equal(("Download pain.001", "Laadi alla pain.001"), ((string?)download["label"]!["en"], (string?)download["label"]!["et"]));
        Assert.Equal(("status", "cancelled"), ((string?)download["hideWhen"]!["field"], (string?)download["hideWhen"]!["equals"]));
    }

    [Fact]
    public void QueryDefinition_accepts_an_amount_range_on_a_decimal_member()
    {
        // [SCENARIO] Model "Amount ranges" (amends list-usability LU3: [RangeFilter] was dates only).
        var query = QueryDefinition.For<BankEntryListRow>("test.bank-entries", "bank-entry", (_, _, _) => Task.FromResult(new QueryPage([], null)));

        Assert.Equal(["amount", "bookingDate"], query.Ranges.Order(StringComparer.Ordinal));
    }

    private static string? Text(Type type, string language) =>
        type.GetCustomAttributes<LabelAttribute>(inherit: false).SingleOrDefault(l => l.Language == language)?.Text;

    private static IEnumerable<string> Problems(string owner, IEnumerable<LabelAttribute> labels)
    {
        var list = labels.ToArray();
        foreach (var language in new[] { "en", "et" })
        {
            var count = list.Count(l => l.Language == language && !string.IsNullOrWhiteSpace(l.Text));
            if (count != 1)
            {
                yield return $"{owner}: {count} '{language}' labels";
            }
        }
    }
}
