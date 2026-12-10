using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/custom-fields.md</c> CF23-CF42 and CF44-CF47: values in the <c>custom</c> member of
/// <c>customer.create</c>, <c>customer.update</c> and <c>sales.post-invoice</c> are validated against the company's
/// field definitions in force, with typed errors on <c>custom.&lt;name&gt;</c>; defaults fill creates; removing a
/// field never loses a stored value. Every command is simulated first (it must agree and change nothing).
/// </summary>
public sealed class CustomFieldValueTests
{
    /// <summary>The CF23 values, D's id as the parent.</summary>
    private static CustomValues Cf23Values() => CustomValues.Of(
        ("region", "north"),
        ("credit_limit", 1500.50m),
        ("contract_end", new DateOnly(2027, 6, 30)),
        ("account_manager", "Mari"),
        ("score", 7.5m),
        ("parent", CustomerD.ToString("D")));

    private static InMemoryKernel AllFields(params Command[] more) => Books([.. AllCustomerFields(), .. more]);

    // --- CF23-CF24 -------------------------------------------------------------------------------------------------

    [Fact]
    public void CF23_a_customer_created_with_valid_values_of_every_type_stores_them_and_the_defaults()
    {
        var kernel = AllFields(NewCustomer(CustomerD) with { Name = "Parent AS" });

        Ok(kernel, NewCustomerWith(Cf23Values()));

        AssertCustom(Cf23Values().With("vip", false), StateOfC(kernel).Custom);
        Assert.Equal(1500.50m, Number(StateOfC(kernel).Custom!["credit_limit"]));
        Assert.Equal("2027-06-30", StateOfC(kernel).Custom!["contract_end"].GetString());
    }

    [Fact]
    public void CF24_a_value_for_a_field_the_entity_does_not_have_is_refused()
    {
        var kernel = Books();
        var error = Only(Refused(kernel, NewCustomerWith(V("""{"region":"north"}"""))), CustomFieldErrorCodes.UnknownField, "custom.region", "field-defined");
        Assert.Equal("schema.add-field", error.Suggestion?.Command);

        // A field of another entity or another company is no field of this one.
        Ok(kernel, ProjectCode() with { Name = "region" });
        Only(Refused(kernel, NewCustomerWith(V("""{"region":"north"}"""))), CustomFieldErrorCodes.UnknownField, "custom.region", "field-defined");
        Ok(kernel, TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")) }, Region());
        Only(Refused(kernel, NewCustomerWith(V("""{"region":"north"}"""))), CustomFieldErrorCodes.UnknownField, "custom.region", "field-defined");
    }

    [Fact]
    public void CF24_no_custom_member_and_an_empty_one_are_the_same_and_need_no_fields()
    {
        var kernel = Books();

        Ok(kernel, NewCustomerWith(null));
        Ok(kernel, NewCustomerWith(CustomValues.Empty, CustomerD));

        AssertCustom(null, StateOfC(kernel).Custom);
        AssertCustom(null, kernel.State<CustomerState>(SalesStreams.Customer(Company, CustomerD))!.Custom);
    }

    // --- CF25-CF27: types and rules --------------------------------------------------------------------------------

    [Theory]
    [InlineData("region", "1", "option")]
    [InlineData("region", "true", "option")]
    [InlineData("credit_limit", "\"1500\"", "money")]
    [InlineData("contract_end", "\"2027-02-30\"", "date")]
    [InlineData("contract_end", "\"30.06.2027\"", "date")]
    [InlineData("contract_end", "\"2027-6-30\"", "date")]
    [InlineData("contract_end", "20270630", "date")]
    [InlineData("contract_end", "\"2027-06-30T00:00:00Z\"", "date")]
    [InlineData("vip", "\"true\"", "yes-no")]
    [InlineData("vip", "1", "yes-no")]
    [InlineData("account_manager", "5", "text")]
    [InlineData("account_manager", "[\"Mari\"]", "text")]
    [InlineData("score", "true", "number")]
    [InlineData("score", "\"7.5\"", "number")]
    [InlineData("score", "{\"value\":7}", "number")]
    [InlineData("parent", "42", "link")]
    [InlineData("parent", "\"a/b\"", "link")]
    public void CF25_a_value_of_the_wrong_type_or_form_is_refused_on_its_field(string name, string json, string rule)
    {
        var kernel = AllFields();
        var errors = Refused(kernel, NewCustomerWith(V($$"""{"{{name}}":{{json}}}""")));
        Only(errors, CustomFieldErrorCodes.WrongType, "custom." + name, rule);
    }

    [Fact]
    public void CF25_a_link_longer_than_100_characters_is_refused_and_one_of_100_is_accepted()
    {
        var kernel = AllFields();
        Only(Refused(kernel, NewCustomerWith(CustomValues.Of(("parent", new string('x', 101))))), CustomFieldErrorCodes.WrongType, "custom.parent", "link");
        Ok(kernel, NewCustomerWith(CustomValues.Of(("parent", new string('x', 100)))));
    }

    [Theory]
    [InlineData("credit_limit", "-1", "schema.value-out-of-range", "min")]
    [InlineData("credit_limit", "-0.01", "schema.value-out-of-range", "min")]
    [InlineData("credit_limit", "1000000.01", "schema.value-out-of-range", "max")]
    [InlineData("score", "10.5", "schema.value-out-of-range", "max")]
    [InlineData("credit_limit", "10.005", "schema.value-too-many-decimals", "decimals")]
    [InlineData("score", "7.25", "schema.value-too-many-decimals", "decimals")]
    [InlineData("region", "\"west\"", "schema.value-unknown-option", "options")]
    [InlineData("region", "\"North\"", "schema.value-unknown-option", "options")]
    [InlineData("account_manager", "\"Mari-Liis Maasikas-Ka\"", "schema.value-too-long", "max-length")]
    public void CF26_a_value_that_breaks_a_rule_is_refused_with_the_rule(string name, string json, string code, string rule)
    {
        var kernel = AllFields();
        Only(Refused(kernel, NewCustomerWith(V($$"""{"{{name}}":{{json}}}"""))), code, "custom." + name, rule);
    }

    [Fact]
    public void CF27_the_edges_are_accepted_decimals_count_on_the_value_and_length_in_code_points()
    {
        var kernel = AllFields();

        // 20 code points, one of them an emoji (two UTF-16 units): within maxLength 20.
        var manager = "Mari Maasikas 12345" + char.ConvertFromUtf32(0x1F600);
        Assert.Equal(20, manager.EnumerateRunes().Count());
        Ok(kernel, NewCustomerWith(V($$"""{"credit_limit":10.50,"score":10,"account_manager":"{{manager}}"}""")));
        Ok(kernel, NewCustomerWith(V("""{"credit_limit":0,"score":0.0,"contract_end":"2028-02-29"}"""), CustomerD));

        Assert.Equal(10.5m, Number(StateOfC(kernel).Custom!["credit_limit"]));
    }

    // --- CF28-CF31: required, defaults, every error -------------------------------------------------------------------

    [Fact]
    public void CF28_a_required_field_without_default_must_be_given_on_create()
    {
        var kernel = Books(Region(required: true));

        Only(Refused(kernel, NewCustomerWith(null)), CustomFieldErrorCodes.ValueRequired, "custom.region", "required");
        Only(Refused(kernel, NewCustomerWith(V("""{"region":null}"""))), CustomFieldErrorCodes.ValueRequired, "custom.region", "required");
        Ok(kernel, NewCustomerWith(V("""{"region":"south"}""")));
    }

    [Fact]
    public void CF28_an_empty_text_counts_as_no_value()
    {
        var kernel = Books(AccountManager() with { Required = true });

        Only(Refused(kernel, NewCustomerWith(V("""{"account_manager":""}"""))), CustomFieldErrorCodes.ValueRequired, "custom.account_manager", "required");
    }

    [Fact]
    public void CF29_a_required_field_with_a_default_gets_the_default()
    {
        var kernel = Books(Vip(required: true));

        Ok(kernel, NewCustomerWith(null));

        AssertCustom(V("""{"vip":false}"""), StateOfC(kernel).Custom);
    }

    [Fact]
    public void CF30_a_given_value_wins_over_the_default_and_null_gets_the_default()
    {
        var kernel = Books(Vip(), Region() with { Default = J("\"north\"") });

        Ok(kernel, NewCustomerWith(V("""{"vip":true,"region":null}""")));

        AssertCustom(V("""{"vip":true,"region":"north"}"""), StateOfC(kernel).Custom);
    }

    [Fact]
    public void CF31_every_broken_value_is_reported_at_once()
    {
        var kernel = AllFields(Region(required: true) with { Name = "segment" });

        var errors = Refused(kernel, NewCustomerWith(V("""{"credit_limit":-5,"vip":"no","colour":"red"}""")));

        Has(errors, CustomFieldErrorCodes.OutOfRange, "custom.credit_limit", "min");
        Has(errors, CustomFieldErrorCodes.WrongType, "custom.vip", "yes-no");
        Has(errors, CustomFieldErrorCodes.UnknownField, "custom.colour", "field-defined");
        Has(errors, CustomFieldErrorCodes.ValueRequired, "custom.segment", "required");
        Assert.Equal(4, errors.Count);
    }

    // --- CF32-CF38: removed fields, updates, tightened rules -------------------------------------------------------

    [Fact]
    public void CF32_a_removed_field_takes_no_new_value()
    {
        var kernel = Books(Region(), Remove("region"));

        Only(Refused(kernel, NewCustomerWith(V("""{"region":"north"}"""))), CustomFieldErrorCodes.FieldRemoved, "custom.region", "field-active");
    }

    [Fact]
    public void CF33_an_update_changes_the_given_keys_and_keeps_the_others()
    {
        var kernel = AllFields(NewCustomerWith(V("""{"region":"north","credit_limit":1500}""")));

        var result = Ok(kernel, ChangeC(V("""{"credit_limit":2000}""")));

        Assert.Equal(2, Assert.Single(result.Records).Version);
        AssertCustom(V("""{"region":"north","credit_limit":2000,"vip":false}"""), StateOfC(kernel).Custom);
        Assert.Equal(CustomerName, StateOfC(kernel).Name);
    }

    [Fact]
    public void CF33_an_update_checks_the_values_it_gives()
    {
        var kernel = AllFields(NewCustomerWith(V("""{"region":"north"}""")));

        Only(Refused(kernel, ChangeC(V("""{"region":"west"}"""))), CustomFieldErrorCodes.UnknownOption, "custom.region", "options");
        Only(Refused(kernel, ChangeC(V("""{"colour":"red"}"""))), CustomFieldErrorCodes.UnknownField, "custom.colour", "field-defined");
        Only(Refused(kernel, ChangeC(V("""{"score":"high"}"""))), CustomFieldErrorCodes.WrongType, "custom.score", "number");
    }

    [Fact]
    public void CF34_an_update_with_null_clears_the_value()
    {
        var kernel = AllFields(NewCustomerWith(V("""{"region":"north","account_manager":"Mari"}""")));

        Ok(kernel, ChangeC(V("""{"region":null,"account_manager":""}""")));

        Assert.False(StateOfC(kernel).Custom?.ContainsKey("region") ?? false, "region was cleared");
        Assert.False(StateOfC(kernel).Custom?.ContainsKey("account_manager") ?? false, "an empty text clears too");
        Assert.Equal(2, StateOfC(kernel).Version);
    }

    [Fact]
    public void CF35_an_update_that_gives_the_stored_values_saves_nothing()
    {
        var kernel = AllFields(NewCustomerWith(V("""{"region":"north","credit_limit":1500.5}""")));

        var result = Ok(kernel, ChangeC(V("""{"region":"north","credit_limit":1500.50}""")));

        Assert.Empty(result.Records);
        Assert.Equal(1, StateOfC(kernel).Version);
    }

    [Fact]
    public void CF36_a_field_made_required_later_is_not_demanded_of_existing_records()
    {
        var kernel = AllFields(NewCustomerWith(null), Change("region") with { Required = true });

        Ok(kernel, ChangeC(name: "Acme AS"));
        Ok(kernel, ChangeC(V("""{"credit_limit":5}""")));

        Assert.Equal(3, StateOfC(kernel).Version);
        Assert.False(StateOfC(kernel).Custom!.ContainsKey("region"));

        // A new customer must give it.
        Only(Refused(kernel, NewCustomerWith(null, CustomerD)), CustomFieldErrorCodes.ValueRequired, "custom.region", "required");
    }

    [Fact]
    public void CF37_an_update_cannot_clear_a_required_field()
    {
        var kernel = AllFields(NewCustomerWith(V("""{"region":"north"}""")), Change("region") with { Required = true });

        Only(Refused(kernel, ChangeC(V("""{"region":null}"""))), CustomFieldErrorCodes.ValueRequired, "custom.region", "required");
    }

    [Fact]
    public void CF38_a_tightened_rule_applies_to_new_values_only()
    {
        var kernel = AllFields(NewCustomerWith(V("""{"account_manager":"Mari Maasikas","score":7.5}""")));
        Ok(kernel, Change("account_manager") with { MaxLength = Optional.Of(5) }, Change("score") with { Decimals = 0, Max = Optional.Of(5m) });

        Ok(kernel, ChangeC(name: "Acme AS"));
        Ok(kernel, ChangeC(V("""{"region":"south"}""")));

        Assert.Equal("Mari Maasikas", StateOfC(kernel).Custom!["account_manager"].GetString());
        Assert.Equal(7.5m, Number(StateOfC(kernel).Custom!["score"]));
        Only(Refused(kernel, ChangeC(V("""{"account_manager":"Mari Maasikas"}"""))), CustomFieldErrorCodes.TooLong, "custom.account_manager", "max-length");
        Only(Refused(kernel, ChangeC(V("""{"score":4.5}"""))), CustomFieldErrorCodes.TooManyDecimals, "custom.score", "decimals");
    }

    // --- CF39: the field set is in the read set ---------------------------------------------------------------------

    [Fact]
    public void CF39_every_command_with_a_slot_reads_its_entitys_field_set()
    {
        var kernel = AllFields(ProjectCode());

        var create = Ok(kernel, NewCustomerWith(V("""{"region":"north"}""")));
        var update = Ok(kernel, ChangeC(V("""{"region":"south"}""")));
        var invoice = Ok(kernel, InvoiceWith(V("""{"project_code":"P-7"}""")));

        AssertReads(create, CustomerFields, 7);
        AssertReads(update, CustomerFields, 7);
        AssertReads(invoice, InvoiceFields, 1);
    }

    [Fact]
    public void CF39_a_command_reads_the_field_set_even_when_the_company_has_none()
    {
        // The absence is read too, so a field added concurrently reruns the command.
        var result = Ok(Books(), NewCustomerWith(null));

        AssertReads(result, CustomerFields, 0);
    }

    private static void AssertReads(ExecutionResult result, StreamId fieldSet, long version)
    {
        var read = result.Steps[0].Reads.OfType<VersionRead>().FirstOrDefault(r => r.Stream == fieldSet);
        Assert.True(read is not null, $"{result.Steps[0].Command.GetType().Name} must read {fieldSet}; it read {string.Join(", ", result.Steps[0].Reads.Select(r => r.ToString()))}.");
        Assert.Equal(version, read.Version);
    }

    // --- CF40-CF42 -------------------------------------------------------------------------------------------------

    [Fact]
    public void CF40_removing_a_field_keeps_every_stored_value_in_the_state_and_the_history()
    {
        var kernel = AllFields(NewCustomerWith(V("""{"region":"north","credit_limit":1500}""")));
        Ok(kernel, ChangeC(V("""{"credit_limit":2500}""")));

        Ok(kernel, Remove("region"));
        Ok(kernel, ChangeC(name: "Acme AS"));
        Ok(kernel, ChangeC(V("""{"credit_limit":3000}""")));

        Assert.Equal("north", StateOfC(kernel).Custom!["region"].GetString());
        Assert.Equal(3000m, Number(StateOfC(kernel).Custom!["credit_limit"]));
        var versions = kernel.RecordVersions.Where(v => v.Record == C).OrderBy(v => v.Version).Select(v => Assert.IsType<CustomerState>(v.State)).ToArray();
        Assert.Equal(4, versions.Length);
        Assert.All(versions, v => Assert.Equal("north", v.Custom!["region"].GetString()));
        Assert.Equal([1500m, 2500m, 2500m, 3000m], versions.Select(v => Number(v.Custom!["credit_limit"])));
    }

    [Fact]
    public void CF41_restoring_a_version_brings_back_its_custom_values_as_they_were()
    {
        var kernel = AllFields(NewCustomerWith(V("""{"region":"north","account_manager":"Mari Maasikas"}""")));
        Ok(kernel, ChangeC(V("""{"region":"south"}""")));
        Ok(kernel, Change("account_manager") with { MaxLength = Optional.Of(5) }, Remove("region"));

        Ok(kernel, new RestoreCustomerVersion(Id(), CustomerC, 1));

        Assert.Equal(3, StateOfC(kernel).Version);
        Assert.Equal("north", StateOfC(kernel).Custom!["region"].GetString());
        Assert.Equal("Mari Maasikas", StateOfC(kernel).Custom!["account_manager"].GetString());
    }

    [Fact]
    public void CF42_a_later_step_of_a_plan_sees_a_field_an_earlier_step_added()
    {
        var kernel = Books();

        Only(Refused(kernel, Region(required: true), NewCustomerWith(null)), CustomFieldErrorCodes.ValueRequired, "custom.region", "required");
        Assert.Null(FieldSet(kernel));

        Ok(kernel, Region(required: true), NewCustomerWith(V("""{"region":"south"}""")));
        Assert.Equal("south", StateOfC(kernel).Custom!["region"].GetString());
        Assert.Equal(1, FieldSet(kernel)!.Version);
    }

    // --- CF44-CF46: sales invoices ----------------------------------------------------------------------------------

    [Fact]
    public void CF44_a_posted_invoice_carries_its_custom_values_in_the_event_and_the_state()
    {
        var kernel = Books(NewCustomer(), ProjectCode(), CostCenter() with { Default = J("\"ops\"") });

        var result = Ok(kernel, InvoiceWith(V("""{"project_code":"P-7"}""")));

        var posted = Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
        AssertCustom(V("""{"project_code":"P-7","cost_center":"ops"}"""), posted.Custom);
        var state = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, posted.No));
        AssertCustom(V("""{"project_code":"P-7","cost_center":"ops"}"""), state!.Invoice.Custom);
    }

    [Fact]
    public void CF45_an_invoice_refused_for_its_custom_values_draws_no_number_and_posts_nothing()
    {
        var kernel = Books(NewCustomer(), ProjectCode(), CostCenter());

        Only(Refused(kernel, InvoiceWith(null)), CustomFieldErrorCodes.ValueRequired, "custom.project_code", "required");
        Only(Refused(kernel, InvoiceWith(V("""{"project_code":"P-7","cost_center":"it"}"""))), CustomFieldErrorCodes.UnknownOption, "custom.cost_center", "options");
        Only(Refused(kernel, InvoiceWith(V("""{"project_code":"P-7","region":"north"}"""))), CustomFieldErrorCodes.UnknownField, "custom.region", "field-defined");

        var posted = Ok(kernel, InvoiceWith(V("""{"project_code":"P-7"}""")));
        Assert.Equal(["SI-1"], posted.Numbers.Select(n => n.Value));
        Assert.Single(kernel.Journal, e => e.Entry.DocumentNo == "SI-1");
    }

    [Fact]
    public void CF46_an_invoice_keeps_its_values_after_the_field_is_removed_and_through_replay()
    {
        var kernel = Books(NewCustomer(), ProjectCode());
        var posted = Assert.Single(Ok(kernel, InvoiceWith(V("""{"project_code":"P-7"}"""))).Events.Select(e => e.Event).OfType<SalesInvoicePosted>());

        Ok(kernel, Remove("project_code", InvoiceEntity));
        Ok(kernel, InvoiceWith(null));
        ReplayAssert.RebuildsIdenticalState(kernel);

        var replayed = kernel.Replay().State<SalesInvoiceState>(SalesStreams.Invoice(Company, posted.No));
        AssertCustom(V("""{"project_code":"P-7"}"""), replayed!.Invoice.Custom);
        Only(Refused(kernel, InvoiceWith(V("""{"project_code":"P-8"}"""))), CustomFieldErrorCodes.FieldRemoved, "custom.project_code", "field-active");
    }

    [Fact]
    public void CF46_a_credit_memo_leaves_the_invoices_values_as_they_were()
    {
        var kernel = Books(NewCustomer(), ProjectCode());
        Ok(kernel, InvoiceWith(V("""{"project_code":"P-7"}""")));

        Ok(kernel, CreditMemo("SI-1", Nov5));

        AssertCustom(V("""{"project_code":"P-7"}"""), kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice.Custom);
    }

    // --- CF47: idempotent retries -----------------------------------------------------------------------------------

    [Fact]
    public void CF47_a_retry_returns_the_stored_result_and_other_values_under_the_same_id_are_refused()
    {
        var kernel = AllFields();
        var create = NewCustomerWith(V("""{"region":"north"}"""));
        Ok(kernel, create);

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(create));
        Assert.True(retry.Duplicate && retry.Succeeded);
        Assert.Single(kernel.RecordVersions, v => v.Record == C);

        var reused = kernel.Execute(TestContexts.Default, CommandPlan.Of(create with { Custom = V("""{"region":"south"}""") }));
        Assert.Contains(reused.Errors, e => e.Code == KernelErrorCodes.CommandIdReused);
        Assert.Equal("north", StateOfC(kernel).Custom!["region"].GetString());
    }

    [Fact]
    public void CF47_a_retried_field_add_is_the_same_field()
    {
        var kernel = Books();
        var add = Region();
        Ok(kernel, add);

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(add));

        Assert.True(retry.Duplicate && retry.Succeeded);
        Assert.Equal(1, FieldSet(kernel)!.Version);
        Assert.Single(FieldSet(kernel)!.Fields);
    }

    [Fact]
    public void Values_are_stored_as_json_inside_the_customer_state()
    {
        // Decision "Model": no table changes; the values are a "custom" object in the state's JSON.
        var kernel = AllFields(NewCustomerWith(V("""{"region":"north","vip":true}""")));

        var json = JsonElement.Parse(KernelJson.Serialize(StateOfC(kernel)));

        Assert.Equal("north", json.GetProperty("custom").GetProperty("region").GetString());
        Assert.True(json.GetProperty("custom").GetProperty("vip").GetBoolean());
        AssertCustom(StateOfC(kernel).Custom, JsonSerializer.Deserialize<CustomerState>(json.GetRawText(), KernelJson.Options)!.Custom);
    }
}
