using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Overlay.Contracts;
using Overlay.Fields;
using Overlay.Tenancy;
using Xunit.Abstractions;

namespace Overlay.Tests;

/// <summary>
/// Property test: the merged JSON Schema and the compiled validator are two outputs of one
/// field definition, so they must accept exactly the same commands. An independent JSON Schema
/// validator (NJsonSchema) checks the schema side, for thousands of random custom objects.
/// </summary>
public class OracleTests(ITestOutputHelper output)
{
    private static readonly TenantOverlay Overlay = Samples.Overlay();

    private static readonly string[] Words = ["north", "south", "red", "blue", "volume", "G4711", "A01", "x", "", "Põhi", "2027-12-31", "C00001"];

    private static JsonNode? RandomValue(Random rnd, CompiledField? field)
    {
        // Mostly values of the right shape (to probe the rules), sometimes anything at all.
        var type = field?.Definition.Type;
        if (rnd.Next(6) == 0 || type is null) type = (FieldType)rnd.Next(7);
        return type switch
        {
            FieldType.Text => rnd.Next(3) switch
            {
                0 => Words[rnd.Next(Words.Length)],
                1 => $"{(char)('A' + rnd.Next(26))}{rnd.Next(0, 9999999)}",
                _ => new string('a', rnd.Next(0, 600)),
            },
            FieldType.Number or FieldType.Money => RandomNumber(rnd),
            FieldType.Date => rnd.Next(3) switch
            {
                0 => $"{rnd.Next(1990, 2100):0000}-{rnd.Next(1, 13):00}-{rnd.Next(1, 32):00}",
                1 => $"{rnd.Next(1, 32):00}.{rnd.Next(1, 13):00}.2027",
                _ => $"2027-{rnd.Next(0, 14):00}-{rnd.Next(0, 33):00}",
            },
            FieldType.YesNo => rnd.Next(4) == 0 ? JsonValue.Create(rnd.Next(2)) : JsonValue.Create(rnd.Next(2) == 0),
            FieldType.Option => field?.Definition.Options is { Count: > 0 } o && rnd.Next(3) > 0
                ? o[rnd.Next(o.Count)].Key
                : Words[rnd.Next(Words.Length)],
            FieldType.Link => rnd.Next(4) == 0 ? "" : $"C{rnd.Next(100000):00000}",
            _ => null,
        };
    }

    private static JsonNode RandomNumber(Random rnd)
    {
        var whole = rnd.Next(5) switch
        {
            0 => rnd.Next(-10, 10),
            1 => rnd.Next(0, 400),
            2 => rnd.Next(0, 2_000_000),
            3 => rnd.NextInt64(-2_000_000_000_000_000, 2_000_000_000_000_000),
            _ => rnd.Next(0, 130),
        };
        var scale = rnd.Next(5) switch { 0 => 0, 1 => 1, 2 => 2, 3 => 3, _ => rnd.Next(0, 9) };
        var frac = scale == 0 ? "" : "." + string.Concat(Enumerable.Range(0, scale).Select(_ => rnd.Next(10).ToString(CultureInfo.InvariantCulture)));
        // Sometimes in exponent form (moderate exponents: beyond 28 digits the oracle itself rounds,
        // which the unit tests in FieldValidationTests cover instead).
        var exponent = rnd.Next(5) == 0 ? "e" + rnd.Next(-3, 4).ToString(CultureInfo.InvariantCulture) : "";
        return JsonNode.Parse(whole.ToString(CultureInfo.InvariantCulture) + frac + exponent)!;
    }

    /// <summary>A value meant to pass the field's rules (the oracle decides whether it really does).</summary>
    private static JsonNode? PlausibleValue(Random rnd, CompiledField field)
    {
        var d = field.Definition;
        var c = d.Constraints;
        switch (d.Type)
        {
            case FieldType.Text:
                if (c.Pattern is not null) return $"G{rnd.Next(10, 99999)}";
                return new string((char)('a' + rnd.Next(26)), rnd.Next(0, (c.MaxLength ?? CompiledField.DefaultTextMaxLength) + 1));
            case FieldType.Number:
            case FieldType.Money:
                {
                    var scale = d.Type == FieldType.Money ? CompiledField.MoneyScale : c.Scale ?? CompiledField.DefaultNumberScale;
                    var min = c.Min ?? -1_000_000m;
                    var max = c.Max ?? 1_000_000m;
                    var value = Math.Round(min + (decimal)rnd.NextDouble() * (max - min), rnd.Next(0, scale + 1));
                    return JsonNode.Parse(Math.Clamp(value, min, max).ToString(CultureInfo.InvariantCulture));
                }
            case FieldType.Date:
                return new DateOnly(2000, 1, 1).AddDays(rnd.Next(0, 20000)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            case FieldType.YesNo:
                return rnd.Next(2) == 0;
            case FieldType.Option:
                return d.Options[rnd.Next(d.Options.Count)].Key;
            default:
                return $"C{rnd.Next(100000):00000}";
        }
    }

    private static JsonObject RandomCustom(Random rnd, EntityFields fields)
    {
        var custom = new JsonObject();
        foreach (var f in fields.Active)
        {
            var include = f.Definition.Constraints.Required ? rnd.Next(20) > 0 : rnd.Next(5) < 3;
            if (include) custom[f.Name] = rnd.Next(100) < 85 ? PlausibleValue(rnd, f) : RandomValue(rnd, f);
        }
        if (rnd.Next(20) == 0) custom["not_a_field"] = RandomValue(rnd, null);
        return custom;
    }

    [Fact]
    public async Task Compiled_validator_and_merged_schema_accept_exactly_the_same_commands()
    {
        var customerSchema = await NJsonSchema.JsonSchema.FromJsonAsync(Overlay.CommandSchema(typeof(CreateCustomer)).ToJsonString());
        var invoiceSchema = await NJsonSchema.JsonSchema.FromJsonAsync(Overlay.CommandSchema(typeof(PostSalesInvoice)).ToJsonString());
        var rnd = new Random(20261105);
        var disagreements = new List<string>();
        int accepted = 0, refused = 0;

        for (var i = 0; i < 3000; i++)
        {
            object command;
            NJsonSchema.JsonSchema schema;
            // One command in ten has no custom object at all: null, or the key left out of the JSON.
            JsonObject? Custom(EntityFields fields) => rnd.Next(10) == 0 ? null : RandomCustom(rnd, fields);
            if (i % 2 == 0)
            {
                command = new CreateCustomer($"C{i}", "Name", null, "EUR", Custom(Overlay.Entity(Entities.Customer)));
                schema = customerSchema;
            }
            else
            {
                var lines = Enumerable.Range(0, rnd.Next(1, 4))
                    .Select(_ => new SalesInvoiceLine("I", "d", 1m, 2.5m, Custom(Overlay.Entity(Entities.SalesInvoiceLine))))
                    .ToList();
                command = new PostSalesInvoice("C1", new DateOnly(2026, 11, 5), "EUR", lines, Custom(Overlay.Entity(Entities.SalesInvoice)));
                schema = invoiceSchema;
            }

            var node = JsonSerializer.SerializeToNode(command, command.GetType(), StaticSchemas.Json)!.AsObject();
            if (node["custom"] is null && rnd.Next(2) == 0) node.Remove("custom");
            var json = node.ToJsonString();
            var oracle = schema.Validate(json);
            var ours = CommandValidator.Validate(command, Overlay);
            if (ours.IsValid) accepted++; else refused++;
            if (ours.IsValid != (oracle.Count == 0))
                disagreements.Add($"{json}\n  ours: {string.Join(", ", ours.Errors.Select(e => e.Code + "@" + e.Field))}\n  oracle: {string.Join(", ", oracle.Select(e => e.Kind + "@" + e.Path))}");
        }

        Assert.True(disagreements.Count == 0, $"{disagreements.Count} disagreements, first ones:\n{string.Join("\n", disagreements.Take(5))}");
        output.WriteLine($"accepted {accepted}, refused {refused}, disagreements {disagreements.Count}");
        // Not vacuous: both outcomes were exercised plenty.
        Assert.True(accepted > 300 && refused > 300, $"accepted {accepted}, refused {refused}");
    }
}
