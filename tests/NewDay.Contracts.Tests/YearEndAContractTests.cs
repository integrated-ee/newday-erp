using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/year-end-close.md (#71, increment A), design rule 5 (one contract): a report column's
/// <c>closingEntries</c> is a generated, optional enum field of <c>reporting.define-report</c> with the spec's labels
/// (section 9, Labels), so REST, MCP and the UI get it from the C# record. No Docker.
/// </summary>
public sealed class YearEndAContractTests
{
    private static CommandContract DefineReport() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).FindCommand("reporting.define-report")
        ?? throw new InvalidOperationException("No contract reporting.define-report.");

    [Fact]
    public void A_report_column_has_an_optional_closing_entries_enum_labelled_in_english_and_estonian()
    {
        // [SCENARIO] Model (reporting) and Labels: closingEntries (Closing entries / Sulgemiskanded), Include the default
        // (not required); a column offers exactly Include and Exclude (erratum YEE5: no Only), read Include / Exclude and
        // Arvesta / Jäta välja.
        var field = Assert.Single(DefineReport().Fields, f => f.Path == "columns[].closingEntries");

        Assert.Equal("enum", field.Kind);
        Assert.False(field.Required, "A definition without closingEntries is valid and reads as Include.");
        Assert.Equal(("Closing entries", "Sulgemiskanded"), (field.Labels["en"], field.Labels["et"]));
        Assert.NotNull(field.Options);
        Assert.Equal(new[] { "include", "exclude" }, field.Options);
        Assert.NotNull(field.OptionTexts);
        Assert.Equal(("Include", "Arvesta"), (field.OptionTexts["include"]["en"], field.OptionTexts["include"]["et"]));
        Assert.Equal(("Exclude", "Jäta välja"), (field.OptionTexts["exclude"]["en"], field.OptionTexts["exclude"]["et"]));
    }

    [Fact]
    public void YEE10_closing_entry_not_allowed_has_a_message_and_a_next_step_in_english_and_estonian()
    {
        // [SCENARIO] Errors and erratum YEE10 (review of PR #543): kernel.closing-entry-not-allowed has English and
        // Estonian texts and a next step in both ([Text], [NextStep], #272). The texts use only the error's arg
        // (command), the Estonian ones are not the English copied, and the next step is not the message again.
        var errors = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata()["messages"]?["errors"];
        var error = Assert.IsType<System.Text.Json.Nodes.JsonObject>(errors?["kernel.closing-entry-not-allowed"], exactMatch: false);

        string Text(string part, string language)
        {
            var text = (string?)error[part]?[language];
            Assert.False(string.IsNullOrWhiteSpace(text), $"kernel.closing-entry-not-allowed needs {part}.{language}.");
            return text!;
        }

        foreach (var part in new[] { "message", "nextStep" })
        {
            Assert.NotEqual(Text(part, "en"), Text(part, "et"));
            foreach (var language in new[] { "en", "et" })
            {
                var placeholders = System.Text.RegularExpressions.Regex.Matches(Text(part, language), "\\{([a-zA-Z]+)").Select(m => m.Groups[1].Value);
                Assert.All(placeholders, p => Assert.Equal("command", p));
            }
        }

        Assert.NotEqual(Text("message", "en"), Text("nextStep", "en"));
        Assert.NotEqual(Text("message", "et"), Text("nextStep", "et"));
    }
}
