using System.Text.Json.Nodes;
using Overlay.Contracts;
using Overlay.Fields;
using Overlay.Tenancy;

namespace Overlay.Tests;

public class SchemaDeciderTests
{
    private static readonly Labels L = new("Silt", "Label");

    private static string Refusal(object command, IReadOnlyCollection<FieldDefinition>? latest = null)
    {
        var d = SchemaDecider.Decide(command, latest ?? [], 1);
        Assert.False(d.Accepted);
        return d.Errors[0].Code;
    }

    [Theory]
    [InlineData("Region")]
    [InlineData("1region")]
    [InlineData("region-code")]
    [InlineData("")]
    [InlineData("a_name_that_is_far_too_long_for_a_custom_field")]
    public void Field_names_are_lower_snake_case(string name) =>
        Assert.Equal("schema.invalid-name", Refusal(new AddField(Entities.Customer, name, L, FieldType.Text)));

    [Fact]
    public void Add_field_rules()
    {
        Assert.Equal("schema.unknown-entity", Refusal(new AddField("invoice", "x", L, FieldType.Text)));
        Assert.Equal("schema.label-required", Refusal(new AddField(Entities.Customer, "x", new("", "X"), FieldType.Text)));
        Assert.Equal("schema.options-required", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Option)));
        Assert.Equal("schema.duplicate-option", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Option,
            Options: [new("a", L), new("a", L)])));
        Assert.Equal("schema.options-not-allowed", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Text, Options: [new("a", L)])));
        Assert.Equal("schema.unknown-link-target", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Link, LinkTo: "planet")));
        Assert.Equal("schema.unknown-link-target", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Link)));
        Assert.Equal("schema.constraint-not-applicable", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Date, new FieldConstraints(MaxLength: 3))));
        Assert.Equal("schema.constraint-not-applicable", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Money, new FieldConstraints(Scale: 4))));
        Assert.Equal("schema.invalid-constraint", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Number, new FieldConstraints(Min: 5, Max: 1))));
        Assert.Equal("schema.invalid-pattern", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Text, new FieldConstraints(Pattern: "(a)\\1"))));
        Assert.Equal("schema.invalid-default", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Number, new FieldConstraints(Max: 10), Default: 11)));
        Assert.Equal("schema.invalid-default", Refusal(new AddField(Entities.Customer, "x", L, FieldType.Date, Default: "tomorrow")));
    }

    [Fact]
    public void A_field_name_can_be_added_once_per_entity()
    {
        var defs = Samples.Definitions();
        var e = SchemaDecider.Decide(new AddField(Entities.Customer, "region", L, FieldType.Text), defs, 21).Errors.Single();
        Assert.Equal(("schema.field-exists", "schema.change-field"), (e.Code, e.SuggestedCommand));
        // Same name on another entity is a different field.
        Assert.True(SchemaDecider.Decide(new AddField(Entities.Item, "region", L, FieldType.Text), defs, 21).Accepted);
    }

    [Fact]
    public void Every_change_is_a_new_version_and_the_type_cannot_change()
    {
        var v1 = Samples.Definitions([new AddField(Entities.Customer, "tier", L, FieldType.Option, Options: [new("gold", L)])]);
        var d2 = SchemaDecider.Decide(new ChangeField(Entities.Customer, "tier", Options: [new("gold", L), new("silver", L)]), v1, 2);
        Assert.True(d2.Accepted);
        Assert.Equal((2, 2L), (d2.Definition!.Version, d2.Definition.SchemaVersion));
        Assert.Equal(FieldType.Option, d2.Definition.Type);

        // Options can be added but not removed: stored values must keep their meaning.
        var e = SchemaDecider.Decide(new ChangeField(Entities.Customer, "tier", Options: [new("silver", L)]), [d2.Definition], 3).Errors.Single();
        Assert.Equal("schema.option-removed", e.Code);
    }

    [Fact]
    public void Remove_hides_the_field_and_its_name_stays_reserved_until_restored()
    {
        var v1 = Samples.Definitions([new AddField(Entities.Customer, "tier", L, FieldType.Text)]);
        var removed = SchemaDecider.Decide(new RemoveField(Entities.Customer, "tier"), v1, 2).Definition!;
        Assert.True(removed.Hidden);
        Assert.Equal(2, removed.Version);

        var latest = new[] { removed };
        var add = SchemaDecider.Decide(new AddField(Entities.Customer, "tier", L, FieldType.Number), latest, 3).Errors.Single();
        Assert.Equal(("schema.field-name-reserved", "schema.restore-field"), (add.Code, add.SuggestedCommand));
        Assert.Equal("schema.field-hidden", Refusal(new ChangeField(Entities.Customer, "tier", Labels: L), latest));
        Assert.Equal("schema.field-hidden", Refusal(new RemoveField(Entities.Customer, "tier"), latest));

        var restored = SchemaDecider.Decide(new RestoreField(Entities.Customer, "tier"), latest, 3).Definition!;
        Assert.False(restored.Hidden);
        Assert.Equal((3, FieldType.Text), (restored.Version, restored.Type));
    }

    [Fact]
    public void A_hidden_field_leaves_the_schema_and_new_values_for_it_are_refused()
    {
        var v1 = Samples.Definitions([new AddField(Entities.Item, "tier", L, FieldType.Text)]);
        var removed = SchemaDecider.Decide(new RemoveField(Entities.Item, "tier"), v1, 2).Definition!;
        var overlay = new TenantOverlay("t", 2, [removed]);

        var props = overlay.CommandSchema(typeof(CreateItem))["properties"]!["custom"]!["properties"]!.AsObject();
        Assert.Empty(props);
        var e = CommandValidator.Validate(new CreateItem("I", "d", "pcs", 1m, new JsonObject { ["tier"] = "a" }), overlay).Errors.Single();
        Assert.Equal(("custom.field-hidden", "schema.restore-field"), (e.Code, e.SuggestedCommand));
    }

    [Fact]
    public void Tightened_rules_apply_to_new_commands_only()
    {
        var v1 = Samples.Definitions([new AddField(Entities.Item, "code", L, FieldType.Text, new FieldConstraints(MaxLength: 10))]);
        var v2 = SchemaDecider.Decide(new ChangeField(Entities.Item, "code", Constraints: new FieldConstraints(MaxLength: 3)), v1, 2).Definition!;
        var cmd = new CreateItem("I", "d", "pcs", 1m, new JsonObject { ["code"] = "ABCDE" });
        Assert.True(CommandValidator.Validate(cmd, new TenantOverlay("t", 1, v1)).IsValid);
        Assert.Equal("custom.too-long", CommandValidator.Validate(cmd, new TenantOverlay("t", 2, [v2])).Errors.Single().Code);
    }

    [Fact]
    public void Latest_picks_the_highest_version_of_each_field()
    {
        var v1 = Samples.Definitions([new AddField(Entities.Item, "a", L, FieldType.Text), new AddField(Entities.Item, "b", L, FieldType.Text)]);
        var a2 = SchemaDecider.Decide(new RemoveField(Entities.Item, "a"), v1, 3).Definition!;
        var latest = SchemaDecider.Latest([.. v1, a2]);
        Assert.Equal(2, latest.Count);
        Assert.True(latest.Single(d => d.Name == "a").Hidden);
    }
}
