using System.Text;
using PluginSpike.Host;

namespace PluginSpike.Tests;

/// <summary>Both validator plugins (Rust and JS) return the same typed result for the same 2 KB command.</summary>
public class ValidatorTests
{
    private static readonly (string Scenario, string[] Codes)[] Scenarios =
    [
        ("valid", []),
        ("unknown customer", ["PARTY_NOT_FOUND"]),
        ("blocked customer", ["PARTY_BLOCKED"]),
        ("wrong currency", ["CURRENCY_MISMATCH"]),
        ("due before invoice", ["DUE_BEFORE_INVOICE"]),
        ("no lines", ["NO_LINES"]),
        ("zero quantity", ["INVALID_QUANTITY"]),
        ("wrong line amount", ["AMOUNT_MISMATCH"]),
        ("over credit limit", ["CREDIT_LIMIT_EXCEEDED"]),
        ("negative price rounding half a cent", ["NEGATIVE_PRICE"]),
    ];

    public static TheoryData<string, string, string[]> Cases()
    {
        var data = new TheoryData<string, string, string[]>();
        foreach (var file in new[] { Hosts.Rust, Hosts.Js })
        {
            foreach (var (scenario, codes) in Scenarios)
            {
                data.Add(file, scenario, codes);
            }
        }

        return data;
    }

    private static SalesInvoice InvoiceFor(string name)
    {
        var valid = SampleData.Invoice();
        var lines = valid.Lines.ToList();
        return name switch
        {
            "valid" => valid,
            "unknown customer" => valid with { CustomerId = "C-9999" },
            "blocked customer" => valid with { CustomerId = "C-2002" },
            "wrong currency" => valid with { Currency = "USD" },
            "due before invoice" => valid with { DueDate = valid.InvoiceDate.AddDays(-1) },
            "no lines" => valid with { Lines = [] },
            "zero quantity" => valid with { Lines = [lines[0] with { Quantity = 0m, Amount = 0m }, .. lines.Skip(1)] },
            "wrong line amount" => valid with { Lines = [lines[0] with { Amount = lines[0].Amount + 0.01m }, .. lines.Skip(1)] },
            "over credit limit" => valid with { Lines = [.. lines, SampleData.Line(7, "ITM-900", "Glulam beam 140x405, 12 m", 10m, 1_800m, 0m, "construction")] },
            // -0.125 rounds to -0.13 in C# (away from zero); both plugins must round it the same way.
            "negative price rounding half a cent" => valid with { Lines = [lines[0] with { Quantity = 1m, UnitPrice = -0.125m, DiscountPct = 0m, Amount = -0.13m }, .. lines.Skip(1)] },
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Validator_returns_the_expected_typed_errors(string file, string scenario, string[] expectedCodes)
    {
        using var host = Hosts.Create(file);

        var result = host.Validate(SampleData.ToJson(InvoiceFor(scenario)));

        Assert.True(result.Ok, result.Error?.ToString());
        Assert.Equal(expectedCodes, result.Value!.Errors.Select(e => e.Code));
        Assert.Equal(expectedCodes.Length == 0, result.Value.Valid);
        Assert.All(result.Value.Errors, e => Assert.False(string.IsNullOrWhiteSpace(e.Field)));
    }

    [Fact]
    public void Rust_and_js_validators_agree_on_every_field_of_every_error()
    {
        using var rust = Hosts.Create(Hosts.Rust);
        using var js = Hosts.Create(Hosts.Js);

        foreach (var (scenario, _) in Scenarios)
        {
            var json = SampleData.ToJson(InvoiceFor(scenario));
            var r = rust.Validate(json);
            var j = js.Validate(json);
            Assert.True(r.Ok && j.Ok, scenario);
            Assert.Equal(r.Value!.Valid, j.Value!.Valid);
            Assert.Equal(r.Value.Errors, j.Value.Errors);
        }
    }

    [Fact]
    public void Credit_limit_error_names_the_limit_and_suggests_the_next_command()
    {
        using var host = Hosts.Create(Hosts.Rust);
        var invoice = InvoiceFor("over credit limit");

        var error = Assert.Single(host.Validate(SampleData.ToJson(invoice)).Value!.Errors);

        Assert.Equal(new ValidationError("CREDIT_LIMIT_EXCEEDED", "lines", "limit EUR 20000.00, used EUR 22839.33", "sales.request-credit-approval"), error);
    }

    [Theory]
    [MemberData(nameof(Hosts.Validators), MemberType = typeof(Hosts))]
    public void Known_gap_float_money_flags_a_correct_line_with_a_six_decimal_unit_price(string file)
    {
        // Unit costs carry 6 decimals. 1 x 1.005 is 1.01 in C# decimal, but 1.005 * 100 is
        // 100.4999... as a double, so both plugins compute 1.00 and report a mismatch on a correct
        // line. The reason to give partner plugins money as strings or minor units.
        using var host = Hosts.Create(file);
        var valid = SampleData.Invoice();
        var invoice = valid with { Lines = [SampleData.Line(1, "ITM-1", "Washer M8", 1m, 1.005m, 0m, "fixings"), .. valid.Lines.Skip(1)] };
        Assert.Equal(1.01m, invoice.Lines[0].Amount);

        var result = host.Validate(SampleData.ToJson(invoice));

        Assert.Equal("AMOUNT_MISMATCH", Assert.Single(result.Value!.Errors).Code);
    }

    [Fact]
    public void The_command_is_about_2_KB_of_JSON()
    {
        var bytes = Encoding.UTF8.GetByteCount(SampleData.ToJson(SampleData.Invoice()));

        Assert.InRange(bytes, 1_900, 2_300);
    }
}
