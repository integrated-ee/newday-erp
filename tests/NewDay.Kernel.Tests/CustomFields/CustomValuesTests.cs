using System.Text.Json;

namespace NewDay.Kernel.Tests.CustomFields;

/// <summary>
/// The value type behind every <c>custom</c> member (spec <c>docs/specs/slice-4/custom-fields.md</c>, "Model"): a plain
/// JSON object in and out, immutable, equal by content with numbers compared by value, so an update that gives the
/// stored values again changes nothing (CF35) and a stored state reads back equal.
/// </summary>
public sealed class CustomValuesTests
{
    private sealed record Holder(string Name, CustomValues? Custom = null);

    [Fact]
    public void It_reads_and_writes_a_plain_json_object_with_keys_in_ordinal_order()
    {
        var values = CustomValues.Parse("""{"region":"north","credit_limit":1500.50,"vip":false,"note":null}""");

        Assert.Equal("""{"credit_limit":1500.50,"note":null,"region":"north","vip":false}""", values.ToString());
        Assert.Equal(["credit_limit", "note", "region", "vip"], values.Keys);
        Assert.Equal(1500.50m, values["credit_limit"].GetDecimal());
    }

    [Fact]
    public void Equal_values_are_equal_with_numbers_compared_by_value()
    {
        Assert.Equal(CustomValues.Parse("""{"a":1.5,"b":"x"}"""), CustomValues.Parse("""{"b":"x","a":1.50}"""));
        Assert.True(CustomValues.Parse("""{"a":1.5}""").Equals(CustomValues.Of(("a", 1.50m))));
        Assert.True(CustomValues.Parse("""{"a":1E2}""").Equals(CustomValues.Parse("""{"a":100.0}""")), "an exponent form equals its plain value");
        Assert.False(CustomValues.Parse("""{"a":1.5}""").Equals(CustomValues.Parse("""{"a":"1.5"}""")));
        Assert.False(CustomValues.Parse("""{"a":1}""").Equals(CustomValues.Parse("""{"a":1,"b":null}""")));
        Assert.Equal(CustomValues.Parse("""{"a":1.5}""").GetHashCode(), CustomValues.Parse("""{"a":1.50}""").GetHashCode());
    }

    [Fact]
    public void A_record_holding_values_round_trips_through_the_kernel_json()
    {
        var holder = new Holder("C", CustomValues.Of(("region", "north"), ("contract_end", new DateOnly(2027, 6, 30)), ("vip", true), ("parent", new Guid("00000000-0000-4000-8000-00000000c0d1"))));

        var json = KernelJson.Serialize(holder);
        var back = JsonSerializer.Deserialize<Holder>(json, KernelJson.Options)!;

        Assert.Equal(holder, back);
        Assert.Contains("\"custom\":{\"contract_end\":\"2027-06-30\",\"parent\":\"00000000-0000-4000-8000-00000000c0d1\",\"region\":\"north\",\"vip\":true}", json, StringComparison.Ordinal);
        Assert.Null(JsonSerializer.Deserialize<Holder>("""{"name":"C","custom":null}""", KernelJson.Options)!.Custom);
    }

    [Fact]
    public void Malformed_input_is_refused()
    {
        Assert.ThrowsAny<JsonException>(() => CustomValues.Parse("""{"a":1,"a":2}"""));
        Assert.ThrowsAny<JsonException>(() => CustomValues.Parse("""["a"]"""));
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize<Holder>("""{"name":"C","custom":"x"}""", KernelJson.Options));
        Assert.Throws<ArgumentException>(() => CustomValues.Of(("a", 1.5d)));
    }

    [Fact]
    public void With_and_without_leave_the_original_unchanged()
    {
        var original = CustomValues.Parse("""{"a":1}""");

        var added = original.With("b", "x");
        var removed = added.Without("a");

        Assert.Equal("""{"a":1}""", original.ToString());
        Assert.Equal("""{"a":1,"b":"x"}""", added.ToString());
        Assert.Equal("""{"b":"x"}""", removed.ToString());
        Assert.Same(original, original.Without("missing"));
        Assert.Empty(CustomValues.Empty);
    }
}
