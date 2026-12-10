using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/custom-fields.md</c> CF58-CF63, from the review of #36: numbers are checked on the raw
/// JSON token (decision 13) and definitions have size limits (decision 2). Every command is simulated first.
/// </summary>
public sealed class CustomFieldReviewTests
{
    private static AddCustomField Whole() => Field("whole", CustomFieldType.Number) with { Decimals = 0 };

    private static AddCustomField Big() => Field("big", CustomFieldType.Number);

    /// <summary>A kernel with the number fields of CF58.</summary>
    private static InMemoryKernel Numbers() => Books(CreditLimit(), Score(), Whole(), Big());

    // --- CF58-CF59: numbers on the raw token ----------------------------------------------------------------------

    [Theory]
    [InlineData("whole", "1e-30", "schema.value-too-many-decimals", "decimals")]
    [InlineData("credit_limit", "1000000.0000000000000000000000000001", "schema.value-too-many-decimals", "decimals")]
    [InlineData("big", "1234567890123456789012345678901", "schema.value-wrong-type", "number")]
    [InlineData("big", "1e40", "schema.value-wrong-type", "number")]
    [InlineData("score", "2.5E-1", "schema.value-too-many-decimals", "decimals")]
    [InlineData("score", "1.5e1", "schema.value-out-of-range", "max")]
    [InlineData("whole", "1.000000000000000000000000000000001", "schema.value-too-many-decimals", "decimals")]
    public void CF58_numbers_are_checked_on_the_raw_token_never_after_rounding(string name, string token, string code, string rule)
    {
        var kernel = Numbers();

        Only(Refused(kernel, NewCustomerWith(V($$"""{"{{name}}":{{token}}}"""))), code, "custom." + name, rule);
    }

    [Fact]
    public void CF59_an_exponent_and_trailing_zeros_are_read_exactly_and_stored_as_the_normalized_decimal()
    {
        var kernel = Numbers();

        Ok(kernel, NewCustomerWith(V("""{"credit_limit":1E2,"score":7.50,"whole":3.000,"big":1234567890123456789012345678}""")));

        var custom = StateOfC(kernel).Custom!;
        Assert.Equal("100", custom["credit_limit"].GetRawText());
        Assert.Equal(7.5m, Number(custom["score"]));
        Assert.Equal(3m, Number(custom["whole"]));
        Assert.Equal(1234567890123456789012345678m, Number(custom["big"]));
        Assert.DoesNotContain("E", custom["credit_limit"].GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CF59_a_default_is_read_on_the_raw_token_too()
    {
        var kernel = Books();

        Only(Refused(kernel, Whole() with { Default = J("1e-30") }), CustomFieldErrorCodes.InvalidDefault, "default", "decimals");
        Ok(kernel, Whole() with { Default = J("2E1") });
        Ok(kernel, NewCustomerWith(null));

        Assert.Equal(20m, Number(StateOfC(kernel).Custom!["whole"]));
    }

    // --- CF60-CF63: size limits -------------------------------------------------------------------------------------

    private static CustomFieldOption[] Options(int count, int labelLength = 10, bool estonian = false) =>
        [.. Enumerable.Range(0, count).Select(i =>
        {
            var key = "o" + i.ToString(CultureInfo.InvariantCulture);
            var text = (key + new string('x', labelLength))[..labelLength];
            return Option(key, text, estonian ? text : null);
        })];

    private static Dictionary<string, string> Languages(int count) =>
        Enumerable.Range(0, count).Select(i => i == 0 ? "en" : "l" + (char)('a' + (i / 26)) + (char)('a' + (i % 26)))
            .ToDictionary(l => l, l => "Label " + l, StringComparer.Ordinal);

    [Fact]
    public void CF60_an_option_list_takes_at_most_200_options_on_add_and_on_change()
    {
        var kernel = Books();

        Only(Refused(kernel, Region() with { Options = Options(201) }), CustomFieldErrorCodes.TooManyOptions, "options", "max-options");
        Ok(kernel, Region() with { Options = Options(200) });
        Assert.Equal(200, Definition(kernel, "region").Options!.Count);

        Only(Refused(kernel, Change("region") with { Options = Options(201) }), CustomFieldErrorCodes.TooManyOptions, "options", "max-options");
    }

    [Fact]
    public void CF61_labels_take_at_most_20_languages_for_the_field_and_for_each_option()
    {
        var kernel = Books();
        Assert.Equal(21, Languages(21).Keys.Distinct().Count());

        Only(Refused(kernel, Region() with { Labels = Languages(21) }), CustomFieldErrorCodes.TooManyLabels, "labels", "max-languages");
        Only(Refused(kernel, Region() with { Options = [new CustomFieldOption("north", Languages(21))] }), CustomFieldErrorCodes.TooManyLabels, "options[0].labels", "max-languages");
        Ok(kernel, Region() with { Labels = Languages(20), Options = [new CustomFieldOption("north", Languages(20))] });

        Only(Refused(kernel, Change("region") with { Labels = Languages(21) }), CustomFieldErrorCodes.TooManyLabels, "labels", "max-languages");
    }

    [Fact]
    public void CF62_an_option_label_takes_at_most_100_characters()
    {
        var kernel = Books();

        Only(Refused(kernel, Region() with { Options = [Option("north", new string('n', 101))] }), CustomFieldErrorCodes.InvalidLabel, "options[0].labels.en");
        Ok(kernel, Region() with { Options = [Option("north", new string('n', 100))], Labels = Labels(new string('r', 100)) });
    }

    [Fact]
    public void CF63_a_field_set_never_grows_past_64_KiB()
    {
        // Each field: 200 options with 100-character English labels, about 25 KiB as JSON.
        var kernel = Books();
        AddCustomField Big(string name) => Field(name, CustomFieldType.Option) with { Options = Options(200, labelLength: 100) };

        Ok(kernel, Big("first"));
        Ok(kernel, Big("second"));

        Only(Refused(kernel, Big("third")), CustomFieldErrorCodes.FieldSetTooLarge, "name", "field-set-size");
        Only(Refused(kernel, Change("second") with { Options = Options(200, labelLength: 100, estonian: true) }), CustomFieldErrorCodes.FieldSetTooLarge, "name", "field-set-size");

        Assert.True(KernelJson.Serialize(FieldSet(kernel)).Length <= CustomFields.MaxFieldSetBytes);

        // Another entity has its own budget.
        Ok(kernel, Big("third") with { Entity = InvoiceEntity });
    }
}
