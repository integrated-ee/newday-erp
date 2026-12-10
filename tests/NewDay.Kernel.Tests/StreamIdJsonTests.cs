using System.Text.Json;

namespace NewDay.Kernel.Tests;

/// <summary>
/// <see cref="KernelJson"/> reads and writes a <see cref="StreamId"/> as an object and as a dictionary key; bad input is a
/// <see cref="JsonException"/> (review of #521, m1), so the host answers 400, never 500.
/// </summary>
public sealed class StreamIdJsonTests
{
    [Fact]
    public void A_stream_id_round_trips_as_a_value_and_as_a_dictionary_key()
    {
        var id = StreamId.For("warn-account", "A-1");
        var map = new Dictionary<StreamId, int> { [id] = 1 };

        var value = JsonSerializer.Serialize(id, KernelJson.Options);
        var keyed = JsonSerializer.Serialize(map, KernelJson.Options);

        Assert.Equal("""{"category":"warn-account","key":"A-1"}""", value);
        Assert.Equal("""{"warn-account/A-1":1}""", keyed);
        Assert.Equal(id, JsonSerializer.Deserialize<StreamId>(value, KernelJson.Options));
        Assert.Equal(map, JsonSerializer.Deserialize<Dictionary<StreamId, int>>(keyed, KernelJson.Options));
    }

    [Theory]
    [InlineData("\"warn-account/A-1\"")]
    [InlineData("""{"category":"warn-account"}""")]
    [InlineData("""{"category":1,"key":"A-1"}""")]
    [InlineData("""{"category":{"x":1},"key":"A-1"}""")]
    [InlineData("""{"category":"Not Valid","key":"A-1"}""")]
    [InlineData("""{"category":"warn-account","key":"a/b"}""")]
    [InlineData("""{"category":"warn-account","key":"A-1","other":"x"}""")]
    public void A_malformed_stream_id_is_a_json_exception(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<StreamId>(json, KernelJson.Options));

    [Theory]
    [InlineData("""{"no-slash":1}""")]
    [InlineData("""{"Bad Category/A-1":1}""")]
    public void A_malformed_stream_id_key_is_a_json_exception(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Dictionary<StreamId, int>>(json, KernelJson.Options));
}
