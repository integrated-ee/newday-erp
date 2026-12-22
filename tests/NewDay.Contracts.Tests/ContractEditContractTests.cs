using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Issue #358 on the generated UI metadata, which is exactly what the web app gets from <c>GET /contracts</c> (the contract
/// half of spec services J75–J76 for projects, #352; services open question 20): the contract record carries every line
/// member <c>contract.update</c> takes, and its <i>Edit</i> action prefills the lines, the end date and the reference with
/// the description and the version, so "Change contract" opens showing the contract as it is. Before, the prefill named only
/// code, description and expectedVersion, and the Lines grid opened empty. No row in docs/specs/slice-4/contracts.md yet:
/// <list type="bullet">
/// <item><b>CE1 (metadata).</b> The record <c>contract</c>'s field <c>lines</c> has a member for every member of
/// <c>contract.update</c>'s line (description, quantity, unitPrice, productGroup, taxCategory, dimensions); its
/// <c>dimensions</c> is a list of dimension and value, labelled in English and Estonian.</item>
/// <item><b>CE2 (metadata).</b> Its action <c>contract.update</c> prefills code = <c>$self</c>, description, lines, endDate
/// and reference from the record's fields of the same names, and expectedVersion = <c>$version</c>. Every source is a field
/// of the record and every target a field of the command. (Bill from may be prefilled too, from a record field
/// <c>billFrom</c>; the issue leaves it open, ContractEditTests CE5 pins what an untouched bill-from may not do.)</item>
/// </list>
/// </summary>
public sealed class ContractEditContractTests
{
    private static JsonObject Ui() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata();

    private static JsonObject ContractRecord(JsonObject ui) => Arr(ui["records"]).Select(Obj).Single(r => Str(r["entity"]) == "contract");

    private static JsonObject UpdateCommand(JsonObject ui) => Arr(ui["commands"]).Select(Obj).Single(c => Str(c["name"]) == "contract.update");

    private static JsonObject Field(JsonObject owner, string name)
    {
        var field = Arr(owner["fields"]).Select(Obj).SingleOrDefault(f => Str(f["name"]) == name);
        Assert.True(field is not null, $"Expected the field '{name}'; there are {string.Join(", ", Arr(owner["fields"]).Select(f => Str(Obj(f)["name"])))}.");
        return field!;
    }

    /// <summary>The command's field paths (<c>description</c>, <c>lines[].taxCategory</c>, …) as the generated metadata lists them.</summary>
    private static string[] CommandPaths(JsonObject command) => [.. Arr(command["fields"]).Select(f => Str(Obj(f)["path"]))];

    private static JsonObject Edit(JsonObject ui)
    {
        var edit = Arr(ContractRecord(ui)["actions"]).Select(Obj).SingleOrDefault(a => Str(a["command"]) == "contract.update");
        Assert.True(edit is not null, "The contract record must offer Change (contract.update), spec C39.");
        return edit!;
    }

    [Fact]
    public void CE2_edit_prefills_the_lines_end_date_and_reference_with_the_code_description_and_version()
    {
        // [SCENARIO] CE2: each list and value comes from the record's field of the same name.
        var prefill = Obj(Edit(Ui())["prefill"]).ToDictionary(p => p.Key, p => Str(p.Value), StringComparer.Ordinal);
        var expected = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["code"] = "$self",
            ["description"] = "description",
            ["lines"] = "lines",
            ["endDate"] = "endDate",
            ["reference"] = "reference",
            ["expectedVersion"] = "$version",
        };

        Assert.Equal(expected, new SortedDictionary<string, string>(prefill.Where(p => p.Key != "billFrom").ToDictionary(), StringComparer.Ordinal));
        if (prefill.TryGetValue("billFrom", out var billFrom))
        {
            Assert.Equal("billFrom", billFrom);
        }
    }

    [Fact]
    public void CE2_every_prefill_source_is_a_record_field_and_every_target_a_command_field()
    {
        // A source the record does not have prefills nothing (silently); a target the command does not have is dropped.
        var ui = Ui();
        var recordFields = Arr(ContractRecord(ui)["fields"]).Select(f => Str(Obj(f)["name"])).ToHashSet(StringComparer.Ordinal);
        var commandFields = CommandPaths(UpdateCommand(ui)).Where(p => !p.Contains('[', StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);

        foreach (var (target, source) in Obj(Edit(ui)["prefill"]))
        {
            Assert.True(commandFields.Contains(target), $"Prefill target '{target}' is not a field of contract.update.");
            var from = Str(source);
            Assert.True(from.StartsWith('$') || recordFields.Contains(from), $"Prefill source '{from}' (for '{target}') is not a field of the contract record.");
        }
    }

    [Fact]
    public void CE1_the_record_lines_have_every_line_member_the_command_takes()
    {
        // [SCENARIO] CE1: the prefill copies a line member by name, so a member of contract.update's line that the record
        // line lacks (dimensions today) would reach the server as null: an unchanged Edit would drop a line's dimensions.
        var ui = Ui();
        var lines = Field(ContractRecord(ui), "lines");
        Assert.Equal("lines", Str(lines["type"]));
        var recordLineFields = Arr(lines["fields"]).Select(f => Str(Obj(f)["name"])).ToHashSet(StringComparer.Ordinal);
        const string prefix = "lines[].";
        var commandLineFields = CommandPaths(UpdateCommand(ui))
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal))
            .Select(p => p[prefix.Length..])
            .Where(p => !p.Contains('.', StringComparison.Ordinal) && !p.Contains('[', StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(["description", "dimensions", "productGroup", "quantity", "taxCategory", "unitPrice"], commandLineFields.Order(StringComparer.Ordinal).ToArray());
        Assert.All(commandLineFields, f => Assert.True(recordLineFields.Contains(f), $"The record's lines lack '{f}', which contract.update takes."));
    }

    [Fact]
    public void CE1_a_record_lines_dimensions_are_a_list_of_dimension_and_value_with_en_and_et_labels()
    {
        var dimensions = Field(Field(ContractRecord(Ui()), "lines"), "dimensions");

        Assert.Equal("lines", Str(dimensions["type"]));
        Assert.Equal(("Dimensions", "Dimensioonid"), (Str(Obj(dimensions["label"])["en"]), Str(Obj(dimensions["label"])["et"])));
        Assert.Equal(["dimension", "value"], Arr(dimensions["fields"]).Select(f => Str(Obj(f)["name"])).Order(StringComparer.Ordinal).ToArray());
        foreach (var field in Arr(dimensions["fields"]).Select(Obj))
        {
            Assert.False(string.IsNullOrWhiteSpace(Str(Obj(field["label"])["et"])), $"{Str(field["name"])} needs an Estonian label.");
        }
    }
}
