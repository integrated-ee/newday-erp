using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/custom-fields.md</c> CF43: vendors take custom fields like customers. A person adds
/// <c>iban_checked</c> (yes-no, default false) and <c>segment</c> (option a/b) to the vendor entity; <c>vendor.create</c>
/// and <c>vendor.update</c> validate the values with typed errors on <c>custom.&lt;name&gt;</c> and store them on the
/// vendor's state; removing a field keeps them. Every command is simulated first.
/// </summary>
public sealed class VendorCustomFieldTests
{
    private static StreamId V => PurchaseStreams.Vendor(Company, VendorV);

    private static StreamId VendorFields => CustomFields.Record(Company, "vendor");

    private static CustomValues Values(string json) => CustomValues.Parse(json);

    private static AddCustomField IbanChecked() =>
        new(Id(), "vendor", "iban_checked", Labels("IBAN checked", "IBAN kontrollitud"), CustomFieldType.YesNo, Default: JsonElement.Parse("false"));

    private static AddCustomField Segment(bool required = false) =>
        new(Id(), "vendor", "segment", Labels("Segment", "Segment"), CustomFieldType.Option, required,
            Options: [new CustomFieldOption("a", Labels("A")), new CustomFieldOption("b", Labels("B"))]);

    private static Dictionary<string, string> Labels(string en, string? et = null) =>
        et is null ? new() { ["en"] = en } : new() { ["en"] = en, ["et"] = et };

    private static InMemoryKernel Books(params Command[] more) => NewKernel(null, [IbanChecked(), Segment(), .. more]);

    private static VendorState StateOfV(InMemoryKernel kernel) => Assert.IsType<VendorState>(kernel.State<VendorState>(V));

    private static string Snapshot(InMemoryKernel kernel) => KernelJson.Canonical(new
    {
        Versions = kernel.RecordVersions.Count,
        States = kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => s.Key + "@" + s.Value.Version).ToArray(),
    });

    private static ExecutionResult Run(InMemoryKernel kernel, Command command)
    {
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(before, Snapshot(kernel));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(KernelJson.Canonical(new { simulated.Errors, simulated.Records }), KernelJson.Canonical(new { executed.Errors, executed.Records }));
        if (!executed.Committed)
        {
            Assert.Equal(before, Snapshot(kernel));
        }

        return executed;
    }

    private static void AssertOnly(ExecutionResult result, string code, string field, string? rule)
    {
        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((code, field), (error.Code, error.Field));
        if (rule is not null)
        {
            Assert.Equal(rule, error.Rule);
        }
    }

    [Fact]
    public void CF43_a_vendor_created_with_values_stores_them_and_the_default()
    {
        var kernel = Books();

        var result = Run(kernel, NewVendor() with { Custom = Values("""{"segment":"b"}""") });

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        var custom = StateOfV(kernel).Custom;
        Assert.NotNull(custom);
        Assert.Equal(["iban_checked", "segment"], custom.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("b", custom["segment"].GetString());
        Assert.Equal(JsonValueKind.False, custom["iban_checked"].ValueKind);
    }

    [Fact]
    public void CF43_a_vendor_value_is_checked_against_the_vendor_fields_only()
    {
        // Purchasing alone has no customer slot: a customer field cannot even be added here.
        var kernel = Books();
        AssertOnly(Run(kernel, new AddCustomField(Id(), "customer", "region", Labels("Region"), CustomFieldType.Text)), CustomFieldErrorCodes.UnknownEntity, "entity", null);

        AssertOnly(Run(kernel, NewVendor() with { Custom = Values("""{"segment":"c"}""") }), CustomFieldErrorCodes.UnknownOption, "custom.segment", "options");
        AssertOnly(Run(kernel, NewVendor() with { Custom = Values("""{"region":"north"}""") }), CustomFieldErrorCodes.UnknownField, "custom.region", "field-defined");
        AssertOnly(Run(kernel, NewVendor() with { Custom = Values("""{"iban_checked":"yes"}""") }), CustomFieldErrorCodes.WrongType, "custom.iban_checked", "yes-no");
    }

    [Fact]
    public void CF43_an_update_changes_the_given_values_keeps_the_others_and_respects_required()
    {
        var kernel = Books(NewVendor() with { Custom = Values("""{"segment":"a","iban_checked":true}""") });

        Assert.True(Run(kernel, new UpdateVendor(Id(), VendorV, Custom: Values("""{"segment":"b"}"""))).Committed);
        Assert.Equal(("b", JsonValueKind.True), (StateOfV(kernel).Custom!["segment"].GetString(), StateOfV(kernel).Custom!["iban_checked"].ValueKind));

        Assert.True(Run(kernel, new UpdateCustomField(Id(), "vendor", "segment", Required: true)).Committed);
        AssertOnly(Run(kernel, new UpdateVendor(Id(), VendorV, Custom: Values("""{"segment":null}"""))), CustomFieldErrorCodes.ValueRequired, "custom.segment", "required");
        AssertOnly(Run(kernel, NewVendor(Guid.NewGuid())), CustomFieldErrorCodes.ValueRequired, "custom.segment", "required");
    }

    [Fact]
    public void CF43_removing_a_vendor_field_keeps_the_value_and_refuses_new_ones()
    {
        var kernel = Books(NewVendor() with { Custom = Values("""{"segment":"a"}""") });

        Assert.True(Run(kernel, new RemoveCustomField(Id(), "vendor", "segment")).Committed);
        Assert.True(Run(kernel, new UpdateVendor(Id(), VendorV, Name: "Renamed OÜ")).Committed);

        Assert.Equal("a", StateOfV(kernel).Custom!["segment"].GetString());
        AssertOnly(Run(kernel, new UpdateVendor(Id(), VendorV, Custom: Values("""{"segment":"b"}"""))), CustomFieldErrorCodes.FieldRemoved, "custom.segment", "field-active");
        Assert.True(kernel.State<CustomFieldSet>(VendorFields)!.Find("segment")!.Removed);
    }
}
