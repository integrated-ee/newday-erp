using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #748, spec docs/specs/slice-4/contracts.md C54 and C68 (the record parts): the web renders the contract record's
/// billing problem from the UI metadata, so the metadata must describe <c>ContractView.BillingProblem</c>
/// (<c>ContractBillingProblemView</c>: the period, the first and latest billing date, and the errors as lines of
/// code, field, rule, args and suggested command) instead of typing it as <c>text</c>. Labels come from the C# records.
/// Both the generated metadata (what GET /contracts serves) and the checked-in contracts/ui-metadata.json (what the
/// web's tests read) are checked.
/// </summary>
public sealed class ContractBillingProblemMetadataTests
{
    private static JsonObject Generated() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata();

    private static JsonObject CheckedIn() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!.AsObject();

    private static JsonObject Metadata(string source) => source == "generated" ? Generated() : CheckedIn();

    private static JsonObject BillingProblem(JsonObject metadata)
    {
        var contract = Arr(metadata["records"]).Select(Obj).SingleOrDefault(r => Str(r["entity"]) == "contract")
            ?? throw new Xunit.Sdk.XunitException("The UI metadata has no record 'contract'.");
        return Arr(contract["fields"]).Select(Obj).SingleOrDefault(f => Str(f["name"]) == "billingProblem")
            ?? throw new Xunit.Sdk.XunitException("The contract record has no field 'billingProblem'.");
    }

    private static JsonObject[] Fields(JsonObject field, string what)
    {
        if (field["fields"] is not JsonArray fields)
        {
            throw new Xunit.Sdk.XunitException($"{what} must describe its fields (type '{field["type"]}', no \"fields\"): {field.ToJsonString()}");
        }

        return [.. fields.Select(Obj)];
    }

    private static (string En, string Et) Label(JsonObject field) => (Str(Obj(field["label"])["en"]), Str(Obj(field["label"])["et"]));

    [Theory]
    [InlineData("generated")]
    [InlineData("checked-in")]
    public void Issue748_billing_problem_is_a_structured_type_with_the_period_and_dates(string source)
    {
        var field = BillingProblem(Metadata(source));

        Assert.NotEqual("text", Str(field["type"]));
        Assert.False(Bool(field["required"]));
        Assert.Equal(("Billing problem", "Arveldamise probleem"), Label(field));

        var fields = Fields(field, "billingProblem");
        Assert.Equal(["periodStart", "periodEnd", "firstBillingDate", "latestBillingDate", "errors"], fields.Select(f => Str(f["name"])).ToArray());
        var byName = fields.ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);
        foreach (var date in new[] { "periodStart", "periodEnd", "firstBillingDate", "latestBillingDate" })
        {
            Assert.True(Str(byName[date]["type"]) == "date", $"{date} must be a date, not {byName[date]["type"]}");
        }

        Assert.Equal(("Period start", "Perioodi algus"), Label(byName["periodStart"]));
        Assert.Equal(("Period end", "Perioodi lõpp"), Label(byName["periodEnd"]));
        Assert.Equal(("First refused on", "Esmakordselt keelduti"), Label(byName["firstBillingDate"]));
        Assert.Equal(("Latest refused on", "Viimati keelduti"), Label(byName["latestBillingDate"]));
        Assert.Equal(("Errors", "Vead"), Label(byName["errors"]));
    }

    [Theory]
    [InlineData("generated")]
    [InlineData("checked-in")]
    public void Issue748_billing_problem_errors_are_lines_of_code_field_rule_args_and_suggested_command(string source)
    {
        var errors = Fields(BillingProblem(Metadata(source)), "billingProblem").Single(f => Str(f["name"]) == "errors");

        Assert.Equal("lines", Str(errors["type"]));
        var fields = Fields(errors, "billingProblem.errors");
        Assert.Equal(["code", "field", "rule", "args", "suggestedCommand"], fields.Select(f => Str(f["name"])).ToArray());
        var byName = fields.ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);
        foreach (var text in new[] { "code", "field", "rule", "suggestedCommand" })
        {
            Assert.True(Str(byName[text]["type"]) == "text", $"errors[].{text} must be text, not {byName[text]["type"]}");
        }

        Assert.True(Bool(byName["code"]["required"]), "errors[].code is always there");
        Assert.Equal(("Code", "Kood"), Label(byName["code"]));
        Assert.Equal(("Field", "Väli"), Label(byName["field"]));
        Assert.Equal(("Rule", "Reegel"), Label(byName["rule"]));
        Assert.Equal(("Arguments", "Argumendid"), Label(byName["args"]));
        Assert.Equal(("Suggested command", "Soovitatud käsk"), Label(byName["suggestedCommand"]));
    }
}
