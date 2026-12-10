using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/custom-fields.md</c>, invariants P1-P4. Random sequences of schema commands (add, change,
/// tighten, loosen, remove) and customer and invoice commands with valid, invalid, unknown and null values, each
/// simulated before it runs. An independent oracle written from the spec decides what each command must do:
/// <list type="bullet">
/// <item>P1: a command commits only when every value it gives is valid against the field set in force before it and
/// every active required field ends with a value; and then it commits exactly the values the oracle expects (given
/// values, defaults on creates, untouched keys kept on updates). A command the oracle finds valid commits.</item>
/// <item>P2: schema commands never change a record, and an update never drops a key it does not name, so a removed
/// field's value stays in every later version.</item>
/// <item>P3: simulate equals commit at every step, and replaying the event log rebuilds identical state.</item>
/// <item>P4: invoices refused for their custom values draw no number: posted numbers are SI-1..SI-n.</item>
/// </list>
/// </summary>
public sealed partial class CustomFieldPropertyTests
{
    private static readonly string[] Names = ["region", "limit", "note", "flag", "level"];

    /// <summary>Raw JSON values per field (index by <see cref="Names"/>; the sixth list is for an unknown key).</summary>
    private static readonly string[][] Pool =
    [
        ["\"north\"", "\"south\"", "\"west\"", "1", "null", "\"\"", "\"north\"", "\"south\""],
        ["0", "999.99", "1E2", "1000.01", "-1", "10.005", "1000.0000000000000000000000000001", "null"],
        ["\"abc\"", "\"abcde\"", "\"abcdef\"", "\"\"", "5", "null", "\"ab\"", "\"x\""],
        ["true", "false", "\"true\"", "null", "1", "true", "false", "null"],
        ["0", "3.000", "4", "1.5", "2E0", "\"2\"", "1e-30", "-1"],
        ["\"red\"", "\"red\"", "\"red\"", "\"red\"", "\"red\"", "\"red\"", "\"red\"", "\"red\""],
    ];

    private static readonly string[] InvoicePool = ["\"P-1\"", "\"P-12345\"", "\"P-123456\"", "\"\"", "null", "7", "\"P-2\"", "absent"];

    private static readonly Guid[] Customers = [CustomerC, CustomerD];

    private sealed record Step(int Kind, int Field, int Value, int Customer, bool Flag);

    private static readonly Gen<Step[]> Sequences = Gen.Select(
        Gen.Int[0, 9],
        Gen.Int[0, 5],
        Gen.Int[0, 7],
        Gen.Int[0, 1],
        Gen.Bool,
        (kind, field, value, customer, flag) => new Step(kind, field, value, customer, flag)).Array[1, 24];

    private static AddCustomField AddField(int field, bool required) => Names[field % Names.Length] switch
    {
        "region" => Region(required) with { Name = "region" },
        "limit" => new AddCustomField(Id(), CustomerEntity, "limit", Labels("Limit"), CustomFieldType.Money, required, Min: 0m, Max: 1000m),
        "note" => new AddCustomField(Id(), CustomerEntity, "note", Labels("Note"), CustomFieldType.Text, required, MaxLength: 5),
        "flag" => new AddCustomField(Id(), CustomerEntity, "flag", Labels("Flag"), CustomFieldType.YesNo, required, Default: J("false")),
        _ => new AddCustomField(Id(), CustomerEntity, "level", Labels("Level"), CustomFieldType.Number, required, Min: 0m, Max: 3m, Decimals: 0),
    };

    /// <summary>Tightens (flag false) or loosens (flag true) the field's rule.</summary>
    private static UpdateCustomField Rule(int field, bool loosen) => Names[field % Names.Length] switch
    {
        "region" => Change("region") with { Options = loosen ? [Option("north", "North"), Option("south", "South"), Option("west", "West")] : null, Labels = loosen ? null : Labels("Area") },
        "limit" => Change("limit") with { Max = Optional.Of(loosen ? 1000m : 500m) },
        "note" => Change("note") with { MaxLength = Optional.Of(loosen ? 5 : 3) },
        "flag" => Change("flag") with { ClearDefault = !loosen, Default = loosen ? J("true") : null },
        _ => Change("level") with { Max = Optional.Of(loosen ? 3m : 2m) },
    };

    private static CustomValues? Values(Step step)
    {
        var name = step.Field < Names.Length ? Names[step.Field] : "colour";
        var values = CustomValues.Of((name, J(Pool[step.Field][step.Value])));
        return step.Flag ? values.With("region", J(Pool[0][step.Value])) : values;
    }

    private static Command CommandOf(Step step) => step.Kind switch
    {
        0 => AddField(step.Field, step.Flag),
        1 => Change(Names[step.Field % Names.Length]) with { Required = step.Flag },
        2 => Rule(step.Field, step.Flag),
        3 => Remove(Names[step.Field % Names.Length]),
        4 or 5 => NewCustomer(Customers[step.Customer], name: "Customer " + step.Customer.ToString(CultureInfo.InvariantCulture)) with { Custom = Values(step) },
        6 or 7 => new UpdateCustomer(Id(), Customers[step.Customer], Custom: Values(step)),
        8 => InvoiceWith(InvoicePool[step.Value] == "absent" ? null : CustomValues.Of(("project_code", J(InvoicePool[step.Value])))),
        _ => step.Flag
            ? new AddCustomField(Id(), InvoiceEntity, "project_code", Labels("Project code"), CustomFieldType.Text, Required: true, MaxLength: 6)
            : Remove("project_code", InvoiceEntity),
    };

    [Fact]
    public void P1_to_P4_values_are_always_valid_against_the_fields_in_force_and_history_is_never_lost()
    {
        Sequences.Sample(
            steps =>
            {
                var kernel = Books();
                var posted = new List<string>();
                foreach (var step in steps)
                {
                    var command = CommandOf(step);
                    var fieldsBefore = Active(kernel, CustomerEntity);
                    var invoiceFieldsBefore = Active(kernel, InvoiceEntity);
                    var customersBefore = Customers.ToDictionary(c => c, c => kernel.State<CustomerState>(SalesStreams.Customer(Company, c)));

                    var result = SimulateThenExecute(kernel, TestContexts.Default, command);

                    switch (command)
                    {
                        case AddCustomField or UpdateCustomField or RemoveCustomField:
                            // P2: a schema change never touches a record.
                            foreach (var customer in Customers)
                            {
                                Assert.Equal(Json(customersBefore[customer]), Json(kernel.State<CustomerState>(SalesStreams.Customer(Company, customer))));
                            }

                            break;
                        case CreateCustomer create:
                            CheckFull(result, fieldsBefore, create.Custom, customersBefore[create.CustomerId] is null,
                                () => kernel.State<CustomerState>(SalesStreams.Customer(Company, create.CustomerId))?.Custom);
                            break;
                        case UpdateCustomer update:
                            CheckPartial(result, fieldsBefore, update.Custom, customersBefore[update.CustomerId],
                                () => kernel.State<CustomerState>(SalesStreams.Customer(Company, update.CustomerId))?.Custom);
                            break;
                        case PostSalesInvoice invoice:
                            CheckFull(result, invoiceFieldsBefore, invoice.Custom, customersBefore[CustomerC] is not null,
                                () => result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>().SingleOrDefault()?.Custom);
                            posted.AddRange(result.Succeeded ? result.Numbers.Select(n => n.Value) : []);
                            break;
                    }
                }

                // P4: no number was drawn for a refused invoice.
                Assert.Equal(Enumerable.Range(1, posted.Count).Select(n => FormattableString.Invariant($"SI-{n}")), posted);

                // P3: replay rebuilds every stream, invoice custom values included.
                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 60,
            threads: 1,
            print: steps => Json(steps));
    }

    /// <summary>A create or a posting: refused when any value is invalid or a required field ends empty; else exactly given values plus defaults.</summary>
    private static void CheckFull(ExecutionResult result, Dictionary<string, CustomFieldDefinition>? fields, CustomValues? given, bool otherwiseValid, Func<CustomValues?> stored)
    {
        var expected = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var valid = true;
        foreach (var (name, value) in given ?? CustomValues.Empty)
        {
            if (fields is null || !fields.TryGetValue(name, out var field))
            {
                valid = false;
            }
            else if (!NoValue(field, value))
            {
                valid &= Problem(field, value) is null;
                expected[name] = value;
            }
        }

        foreach (var field in fields?.Values.ToArray() ?? [])
        {
            if (!expected.ContainsKey(field.Name) && field.Default is { } fallback)
            {
                expected[field.Name] = fallback;
            }

            valid &= !field.Required || expected.ContainsKey(field.Name);
        }

        if (!valid)
        {
            Assert.False(result.Succeeded || result.Committed, $"An invalid {Json(given)} committed against {Json(fields)}.");
            return;
        }

        if (otherwiseValid)
        {
            Assert.True(result.Succeeded, $"A valid {Json(given)} was refused against {Json(fields)}: {Json(result.Errors)}");
            AssertCustom(CustomValues.Of([.. expected.Select(e => (e.Key, (object?)e.Value))]), stored());
        }
    }

    /// <summary>An update: refused when any value given is invalid or clears a required field; else the stored values with the given ones applied.</summary>
    private static void CheckPartial(ExecutionResult result, Dictionary<string, CustomFieldDefinition>? fields, CustomValues? given, CustomerState? before, Func<CustomValues?> stored)
    {
        var expected = before?.Custom ?? CustomValues.Empty;
        var valid = true;
        foreach (var (name, value) in given ?? CustomValues.Empty)
        {
            if (fields is null || !fields.TryGetValue(name, out var field))
            {
                valid = false;
            }
            else if (NoValue(field, value))
            {
                valid &= !field.Required;
                expected = expected.Without(name);
            }
            else
            {
                valid &= Problem(field, value) is null;
                expected = expected.With(name, value);
            }
        }

        if (!valid)
        {
            Assert.False(result.Succeeded || result.Committed, $"An invalid change {Json(given)} committed against {Json(fields)}.");
            return;
        }

        if (before is not null)
        {
            Assert.True(result.Succeeded, $"A valid change {Json(given)} was refused against {Json(fields)}: {Json(result.Errors)}");

            // P2: keys the update does not name, a removed field's included, are kept.
            AssertCustom(expected, stored());
        }
    }

    private static Dictionary<string, CustomFieldDefinition>? Active(InMemoryKernel kernel, string entity) =>
        FieldSet(kernel, entity)?.Active.ToDictionary(f => f.Name, StringComparer.Ordinal);

    /// <summary>Null, and an empty text on a text field, are no value (spec decisions 4 and 8).</summary>
    private static bool NoValue(CustomFieldDefinition field, JsonElement value) =>
        value.ValueKind == JsonValueKind.Null || (field.Type == CustomFieldType.Text && value.ValueKind == JsonValueKind.String && value.GetString()!.Length == 0);

    /// <summary>The oracle: the rule a value breaks, or null when it is valid (spec decisions 3 and 7).</summary>
    private static string? Problem(CustomFieldDefinition field, JsonElement value)
    {
        switch (field.Type)
        {
            case CustomFieldType.Text:
                return value.ValueKind != JsonValueKind.String ? "text"
                    : value.GetString()!.EnumerateRunes().Count() > (field.MaxLength ?? CustomFields.MaxTextLength) ? "max-length" : null;
            case CustomFieldType.Number or CustomFieldType.Money:
                {
                    // Decision 13: kind, then decimals on the raw token, then exactness, then range on the exact value.
                    var type = field.Type == CustomFieldType.Money ? "money" : "number";
                    if (value.ValueKind != JsonValueKind.Number)
                    {
                        return type;
                    }

                    var (decimals, significant) = Token(value.GetRawText());
                    if (decimals > (field.Decimals ?? (field.Type == CustomFieldType.Money ? 2 : 6)))
                    {
                        return "decimals";
                    }

                    if (significant > 28 || !decimal.TryParse(value.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    {
                        return type;
                    }

                    return number < field.Min ? "min" : number > field.Max ? "max" : null;
                }

            case CustomFieldType.Date:
                return value.ValueKind == JsonValueKind.String && DatePattern().IsMatch(value.GetString()!)
                    && DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? null : "date";
            case CustomFieldType.YesNo:
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : "yes-no";
            case CustomFieldType.Option:
                return value.ValueKind != JsonValueKind.String ? "option"
                    : field.Options!.Any(o => o.Key == value.GetString()) ? null : "options";
            default:
                return value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= CustomFields.MaxLinkLength } link && !link.Contains('/', StringComparison.Ordinal) ? null : "link";
        }
    }

    /// <summary>The token's decimals (fraction digits without trailing zeros, minus the exponent) and significant digits.</summary>
    private static (int Decimals, int Significant) Token(string raw)
    {
        var e = raw.IndexOfAny(['e', 'E']);
        var mantissa = (e < 0 ? raw : raw[..e]).TrimStart('-', '+');
        var exponent = e < 0 ? 0 : int.Parse(raw[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var dot = mantissa.IndexOf('.', StringComparison.Ordinal);
        var whole = dot < 0 ? mantissa : mantissa[..dot];
        var fraction = (dot < 0 ? "" : mantissa[(dot + 1)..]).TrimEnd('0');
        var digits = (whole + fraction).TrimStart('0');
        return (Math.Max(0, fraction.Length - exponent), digits.Length);
    }

    [Fact]
    public void The_oracle_counts_decimals_on_the_raw_token()
    {
        var whole = new CustomFieldDefinition("w", Labels("W"), CustomFieldType.Number, false, null, 1_000_000m, null, 0, null, null, null, new CustomFieldPlacement());
        Assert.Equal("decimals", Problem(whole, J("1e-30")));
        Assert.Equal("decimals", Problem(whole, J("1000000.0000000000000000000000000001")));
        Assert.Null(Problem(whole, J("1E2")));
        Assert.Null(Problem(whole, J("3.000")));
        Assert.Equal("number", Problem(whole with { Max = null }, J("1234567890123456789012345678901")));
    }

    [Fact]
    public void The_oracle_counts_decimals_on_the_value()
    {
        var score = new CustomFieldDefinition("s", Labels("S"), CustomFieldType.Number, false, 0m, 10m, null, 1, null, null, null, new CustomFieldPlacement());
        Assert.Null(Problem(score, J("1.50")));
        Assert.Equal("decimals", Problem(score, J("1.55")));
        Assert.Equal("max", Problem(score, J("10.5")));
        Assert.Equal("number", Problem(score, J("\"1\"")));
    }

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();
}
