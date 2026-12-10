using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/custom-fields.md</c> CF1-CF22: a person adds, changes and removes custom fields of an
/// entity in a company; each change is a new version of the field set record, checked against the type's rules, and
/// only a person may make it. Every command is simulated first (it must agree and change nothing).
/// </summary>
public sealed class CustomFieldDefinitionTests
{
    private static readonly CompanyId CompanyB = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    // --- CF1-CF2: adding ------------------------------------------------------------------------------------------

    [Fact]
    public void CF1_adding_a_field_saves_version_1_of_the_companys_field_set_with_the_definition()
    {
        var kernel = Books();

        var result = Ok(kernel, Region());

        var saved = Assert.Single(result.Records);
        Assert.Equal(CustomerFields, saved.Record);
        Assert.Equal(1, saved.Version);
        var set = FieldSet(kernel);
        Assert.NotNull(set);
        Assert.Equal((CustomerEntity, 1L), (set.Entity, set.Version));
        var region = Assert.Single(set.Fields);
        Assert.Equal(("region", CustomFieldType.Option, false, false), (region.Name, region.Type, region.Required, region.Removed));
        Assert.Equal(("Region", "Piirkond"), (region.Labels["en"], region.Labels["et"]));
        Assert.Equal(["north", "south"], region.Options!.Select(o => o.Key));
        Assert.Equal("Põhi", region.Options![0].Labels["et"]);
        Assert.Equal(new CustomFieldPlacement(CustomFieldGroup.Main, 10), region.Placement);
        Assert.Single(set.Active);
        Assert.Single(kernel.RecordVersions, v => v.Record == CustomerFields);
    }

    [Fact]
    public void CF2_each_type_keeps_its_rules_and_numbers_and_money_get_their_default_decimals()
    {
        var kernel = Books();

        Ok(kernel, AccountManager());
        Ok(kernel, Score());
        Ok(kernel, CreditLimit());
        Ok(kernel, ContractEnd());
        Ok(kernel, Vip());
        Ok(kernel, Parent());
        Ok(kernel, Field("weight", CustomFieldType.Number));
        Ok(kernel, Field("deposit", CustomFieldType.Money) with { Decimals = 0 });

        Assert.Equal(20, Definition(kernel, "account_manager").MaxLength);
        Assert.Null(Definition(kernel, "account_manager").Decimals);
        var score = Definition(kernel, "score");
        Assert.Equal((0m, 10m, 1), (score.Min, score.Max, score.Decimals));
        Assert.Equal(2, Definition(kernel, "credit_limit").Decimals);
        Assert.Equal(6, Definition(kernel, "weight").Decimals);
        Assert.Equal(0, Definition(kernel, "deposit").Decimals);
        Assert.Null(Definition(kernel, "contract_end").Decimals);
        Assert.Equal(JsonValueKind.False, Definition(kernel, "vip").Default!.Value.ValueKind);
        Assert.Equal(CustomerEntity, Definition(kernel, "parent").LinkTo);
        Assert.Equal(8, FieldSet(kernel)!.Version);
        Assert.Equal(
            ["account_manager", "score", "credit_limit", "contract_end", "vip", "parent", "weight", "deposit"],
            FieldSet(kernel)!.Fields.Select(f => f.Name));
    }

    // --- CF3-CF10: the definition is checked ----------------------------------------------------------------------

    [Theory]
    [InlineData("item")]
    [InlineData("customers")]
    [InlineData("")]
    public void CF3_an_entity_without_a_custom_field_slot_is_refused(string entity) =>
        Only(Refused(Books(), Region() with { Entity = entity }), CustomFieldErrorCodes.UnknownEntity, "entity");

    [Theory]
    [InlineData("Region")]
    [InlineData("1region")]
    [InlineData("re-gion")]
    [InlineData("region\n")]
    [InlineData("")]
    [InlineData("_region")]
    [InlineData("abcdefghijabcdefghijabcdefghijabcdefghijx")]
    public void CF4_a_malformed_field_name_is_refused(string name) =>
        Only(Refused(Books(), Region() with { Name = name }), CustomFieldErrorCodes.InvalidName, "name");

    [Fact]
    public void CF4_a_name_of_40_characters_is_accepted() =>
        Ok(Books(), Region() with { Name = "abcdefghijabcdefghijabcdefghijabcdefghij" });

    [Fact]
    public void CF5_a_name_in_use_is_refused_and_a_removed_name_stays_reserved()
    {
        var kernel = Books(Region(), Vip());
        Only(Refused(kernel, Region()), CustomFieldErrorCodes.FieldExists, "name", "name-unique");

        Ok(kernel, Remove("vip"));
        Only(Refused(kernel, Vip()), CustomFieldErrorCodes.FieldExists, "name", "name-reserved");

        // The same name on another entity is another field.
        Ok(kernel, Field("region", CustomFieldType.Text, InvoiceEntity));
    }

    [Fact]
    public void CF6_the_english_label_is_required_and_every_label_must_be_valid()
    {
        var kernel = Books();
        Only(Refused(kernel, Region() with { Labels = new Dictionary<string, string> { ["et"] = "Piirkond" } }), CustomFieldErrorCodes.LabelRequired, "labels.en");
        Only(Refused(kernel, Region() with { Labels = new Dictionary<string, string> { ["en"] = "  " } }), CustomFieldErrorCodes.LabelRequired, "labels.en");
        Only(Refused(kernel, Region() with { Labels = new Dictionary<string, string> { ["en"] = new string('x', 101) } }), CustomFieldErrorCodes.InvalidLabel, "labels.en");
        Only(Refused(kernel, Region() with { Labels = new Dictionary<string, string> { ["en"] = "Region", ["EN"] = "Region" } }), CustomFieldErrorCodes.InvalidLabel, "labels.EN");

        // English alone is enough; Estonian is optional (open question 2).
        Ok(kernel, Region() with { Labels = Labels("Region") });
        Assert.False(Definition(kernel, "region").Labels.ContainsKey("et"));
    }

    public static TheoryData<string, AddCustomField> RulesNotForTheType => new()
    {
        { "maxLength", Field("f", CustomFieldType.Number) with { MaxLength = 10 } },
        { "min", Field("f", CustomFieldType.Text) with { Min = 1m } },
        { "max", Field("f", CustomFieldType.YesNo) with { Max = 1m } },
        { "options", Field("f", CustomFieldType.Text) with { Options = [Option("a", "A")] } },
        { "decimals", Field("f", CustomFieldType.Date) with { Decimals = 2 } },
        { "linkTo", Field("f", CustomFieldType.YesNo) with { LinkTo = CustomerEntity } },
        { "min", Field("f", CustomFieldType.Date) with { Min = 20260101m } },
        { "maxLength", Field("f", CustomFieldType.Option) with { Options = [Option("a", "A")], MaxLength = 5 } },
    };

    [Theory]
    [MemberData(nameof(RulesNotForTheType))]
    public void CF7_a_rule_the_type_does_not_have_is_refused_on_its_member(string member, AddCustomField command) =>
        Has(Refused(Books(), command), CustomFieldErrorCodes.RuleNotForType, member);

    public static TheoryData<string, AddCustomField> RulesOutOfRange => new()
    {
        { "min", Score() with { Min = 10m, Max = 5m } },
        { "maxLength", AccountManager(maxLength: 0) },
        { "maxLength", AccountManager(maxLength: 2001) },
        { "decimals", Score() with { Decimals = 7 } },
        { "decimals", Score() with { Decimals = -1 } },
        { "placement.order", Region() with { Placement = new CustomFieldPlacement(CustomFieldGroup.Main, 10000) } },
        { "placement.order", Region() with { Placement = new CustomFieldPlacement(CustomFieldGroup.Main, -1) } },
    };

    [Theory]
    [MemberData(nameof(RulesOutOfRange))]
    public void CF8_a_rule_value_out_of_its_range_is_refused(string member, AddCustomField command) =>
        Only(Refused(Books(), command), CustomFieldErrorCodes.InvalidRange, member);

    [Fact]
    public void CF8_the_edges_of_the_ranges_are_accepted()
    {
        var kernel = Books();
        Ok(kernel, AccountManager(maxLength: 1));
        Ok(kernel, Field("notes", CustomFieldType.Text) with { MaxLength = 2000 });
        Ok(kernel, Score() with { Min = 5m, Max = 5m, Decimals = 0 });
        Ok(kernel, Field("ratio", CustomFieldType.Number) with { Decimals = 6, Placement = new CustomFieldPlacement(CustomFieldGroup.More, 9999) });
    }

    [Fact]
    public void CF9_options_must_be_given_well_formed_unique_and_labelled_and_a_link_needs_a_record_entity()
    {
        var kernel = Books();
        Only(Refused(kernel, Region() with { Options = null }), CustomFieldErrorCodes.OptionsRequired, "options");
        Only(Refused(kernel, Region() with { Options = [] }), CustomFieldErrorCodes.OptionsRequired, "options");
        Only(Refused(kernel, Region() with { Options = [Option("North", "North")] }), CustomFieldErrorCodes.InvalidOption, "options[0].key");
        Only(Refused(kernel, Region() with { Options = [Option("north", "North"), Option("north", "Up")] }), CustomFieldErrorCodes.InvalidOption, "options[1].key");
        Only(Refused(kernel, Region() with { Options = [new CustomFieldOption("north", new Dictionary<string, string> { ["et"] = "Põhi" })] }), CustomFieldErrorCodes.InvalidOption, "options[0].labels.en");
        Only(Refused(kernel, Parent() with { LinkTo = null }), CustomFieldErrorCodes.LinkTargetUnknown, "linkTo");
        Only(Refused(kernel, Parent() with { LinkTo = "nothing" }), CustomFieldErrorCodes.LinkTargetUnknown, "linkTo");

        // Keys may hold digits, '-' and '_' and start with a digit.
        Ok(kernel, Region() with { Options = [Option("1st", "First"), Option("north-east", "North-east"), Option("n_w", "North-west")] });
    }

    public static TheoryData<string, AddCustomField> InvalidDefaults => new()
    {
        { "options", Region() with { Default = J("\"west\"") } },
        { "max", Score() with { Default = J("11") } },
        { "decimals", Score() with { Default = J("1.25") } },
        { "date", ContractEnd() with { Default = J("\"2026-02-30\"") } },
        { "yes-no", Vip() with { Default = J("\"yes\"") } },
        { "max-length", AccountManager() with { Default = J("\"" + new string('m', 21) + "\"") } },
        { "number", Score() with { Default = J("\"5\"") } },
    };

    [Theory]
    [MemberData(nameof(InvalidDefaults))]
    public void CF10_a_default_that_is_not_a_valid_value_of_the_field_is_refused(string rule, AddCustomField command) =>
        Only(Refused(Books(), command), CustomFieldErrorCodes.InvalidDefault, "default", rule);

    [Fact]
    public void CF10_a_valid_default_is_kept()
    {
        var kernel = Books(Region() with { Default = J("\"south\"") }, Score() with { Default = J("7.5") });

        Assert.Equal("south", Definition(kernel, "region").Default!.Value.GetString());
        Assert.Equal(7.5m, Definition(kernel, "score").Default!.Value.GetDecimal());
    }

    // --- CF11: only a person --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public void CF11_only_a_person_adds_changes_or_removes_a_field(ActorKind kind)
    {
        var kernel = Books(Vip());

        foreach (Command command in new Command[] { Region(), Change("vip") with { Required = true }, Remove("vip") })
        {
            var error = Only(Refused(kernel, As(kind), command), CustomFieldErrorCodes.NeedsPerson, null, "person-required");
            Assert.Null(error.Suggestion);
        }

        // An agent acting on a person's behalf is still an agent.
        Only(Refused(kernel, TestContexts.AgentForUser, Region()), CustomFieldErrorCodes.NeedsPerson, null, "person-required");
        Assert.Equal(1, FieldSet(kernel)!.Version);
    }

    // --- CF12-CF13 ------------------------------------------------------------------------------------------------

    [Fact]
    public void CF12_an_entity_takes_at_most_100_fields_removed_ones_included()
    {
        var kernel = Books();
        for (var i = 0; i < CustomFields.MaxFieldsPerEntity; i++)
        {
            Ok(kernel, Field(FormattableString.Invariant($"f{i}"), CustomFieldType.Text));
        }

        Ok(kernel, Remove("f0"), Remove("f1"));

        Only(Refused(kernel, Field("one_more", CustomFieldType.Text)), CustomFieldErrorCodes.TooManyFields, "name");
        Ok(kernel, Field("one_more", CustomFieldType.Text, InvoiceEntity));
    }

    [Fact]
    public void CF13_field_sets_are_per_company()
    {
        var kernel = Books(Region());
        var companyB = TestContexts.Default with { Company = CompanyB };

        Ok(kernel, companyB, Region() with { Options = [Option("east", "East")] });

        Assert.Equal(["north", "south"], Definition(kernel, "region").Options!.Select(o => o.Key));
        var b = kernel.State<CustomFieldSet>(CustomFields.Record(CompanyB, CustomerEntity));
        Assert.NotNull(b);
        Assert.Equal(["east"], Assert.Single(b.Fields).Options!.Select(o => o.Key));
    }

    // --- CF14-CF20: changing ---------------------------------------------------------------------------------------

    [Fact]
    public void CF14_a_change_saves_a_new_version_and_the_history_keeps_the_earlier_one()
    {
        var kernel = Books(Region());

        Ok(kernel, Change("region") with
        {
            Labels = Labels("Sales region", "Müügipiirkond"),
            Required = true,
            Placement = new CustomFieldPlacement(CustomFieldGroup.More, 50),
        });

        var region = Definition(kernel, "region");
        Assert.Equal(("Sales region", "Müügipiirkond", true), (region.Labels["en"], region.Labels["et"], region.Required));
        Assert.Equal(new CustomFieldPlacement(CustomFieldGroup.More, 50), region.Placement);
        Assert.Equal(CustomFieldType.Option, region.Type);
        Assert.Equal(["north", "south"], region.Options!.Select(o => o.Key));
        Assert.Equal(2, FieldSet(kernel)!.Version);

        var versions = kernel.RecordVersions.Where(v => v.Record == CustomerFields).OrderBy(v => v.Version).ToArray();
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        var first = Assert.IsType<CustomFieldSet>(versions[0].State).Find("region")!;
        Assert.Equal(("Region", false, 10), (first.Labels["en"], first.Required, first.Placement.Order));
    }

    [Fact]
    public void CF15_changing_a_field_that_does_not_exist_or_was_removed_is_refused()
    {
        var kernel = Books(Region(), Vip(), Remove("vip"));

        Only(Refused(kernel, Change("nothing") with { Required = true }), CustomFieldErrorCodes.FieldNotFound, "name");
        Only(Refused(kernel, Change("vip") with { Required = true }), CustomFieldErrorCodes.FieldNotFound, "name");
        Only(Refused(kernel, Change("region", InvoiceEntity) with { Required = true }), CustomFieldErrorCodes.FieldNotFound, "name");
    }

    [Fact]
    public void CF16_options_can_be_added_and_relabelled()
    {
        var kernel = Books(Region());

        Ok(kernel, Change("region") with { Options = [Option("north", "North", "Põhi"), Option("south", "Down south", "Lõuna"), Option("east", "East", "Ida")] });

        var options = Definition(kernel, "region").Options!;
        Assert.Equal(["north", "south", "east"], options.Select(o => o.Key));
        Assert.Equal("Down south", options[1].Labels["en"]);
    }

    [Fact]
    public void CF17_an_existing_option_cannot_be_removed()
    {
        var kernel = Books(Region());

        Only(Refused(kernel, Change("region") with { Options = [Option("north", "North")] }), CustomFieldErrorCodes.OptionRemoved, "options", "options-kept");
        Only(Refused(kernel, Change("region") with { Options = [Option("north", "North"), Option("west", "West")] }), CustomFieldErrorCodes.OptionRemoved, "options", "options-kept");
    }

    [Fact]
    public void CF18_a_default_is_set_cleared_and_checked_on_change()
    {
        var kernel = Books(Score());

        Ok(kernel, Change("score") with { Default = J("5") });
        Assert.Equal(5m, Definition(kernel, "score").Default!.Value.GetDecimal());

        Ok(kernel, Change("score") with { ClearDefault = true });
        Assert.Null(Definition(kernel, "score").Default);

        Only(Refused(kernel, Change("score") with { Default = J("11") }), CustomFieldErrorCodes.InvalidDefault, "default", "max");
        Only(Refused(kernel, Change("score") with { Default = J("5"), ClearDefault = true }), CustomFieldErrorCodes.InvalidDefault, "clearDefault");
    }

    [Fact]
    public void CF18_a_default_is_checked_against_the_changed_rules_of_the_same_command()
    {
        var kernel = Books(Score() with { Default = J("8") });

        // Lowering the maximum below the kept default would leave a default no create could store.
        Only(Refused(kernel, Change("score") with { Max = Optional.Of(5m) }), CustomFieldErrorCodes.InvalidDefault, "default", "max");
        Ok(kernel, Change("score") with { Max = Optional.Of(5m), Default = J("4") });
        Assert.Equal((5m, 4m), (Definition(kernel, "score").Max, Definition(kernel, "score").Default!.Value.GetDecimal()));
    }

    [Fact]
    public void CF19_a_change_that_changes_nothing_is_accepted_and_saves_nothing()
    {
        var kernel = Books(Region());

        var result = Ok(kernel, Change("region") with { Labels = Labels("Region", "Piirkond"), Placement = new CustomFieldPlacement(CustomFieldGroup.Main, 10), Required = false });

        Assert.Empty(result.Records);
        Assert.Equal(1, FieldSet(kernel)!.Version);
        Assert.Equal(1, kernel.RecordVersions.Count(v => v.Record == CustomerFields));
    }

    [Fact]
    public void CF20_rules_are_checked_against_the_type_on_change_too()
    {
        var kernel = Books(Score(), AccountManager());

        Has(Refused(kernel, Change("score") with { Options = [Option("a", "A")] }), CustomFieldErrorCodes.RuleNotForType, "options");
        Has(Refused(kernel, Change("score") with { MaxLength = Optional.Of(5) }), CustomFieldErrorCodes.RuleNotForType, "maxLength");
        Has(Refused(kernel, Change("account_manager") with { Min = Optional.Of(1m) }), CustomFieldErrorCodes.RuleNotForType, "min");
        Has(Refused(kernel, Change("score") with { Decimals = 9 }), CustomFieldErrorCodes.InvalidRange, "decimals");
        Has(Refused(kernel, Change("score") with { Min = Optional.Of(20m) }), CustomFieldErrorCodes.InvalidRange, "min");
        Has(Refused(kernel, Change("score") with { Labels = Labels("  ") }), CustomFieldErrorCodes.LabelRequired, "labels.en");

        // A rule given as null clears it.
        Ok(kernel, Change("score") with { Max = Optional.Clear<decimal?>() });
        Assert.Null(Definition(kernel, "score").Max);
        Assert.Equal(0m, Definition(kernel, "score").Min);
    }

    // --- CF21-CF22: removing ---------------------------------------------------------------------------------------

    [Fact]
    public void CF21_removing_hides_the_field_in_a_new_version_and_keeps_its_definition()
    {
        var kernel = Books(Region(), Vip());

        var result = Ok(kernel, Remove("region"));

        Assert.Equal(3, Assert.Single(result.Records).Version);
        var set = FieldSet(kernel)!;
        Assert.Equal(["region", "vip"], set.Fields.Select(f => f.Name));
        Assert.True(set.Find("region")!.Removed);
        Assert.Equal(["vip"], set.Active.Select(f => f.Name));
        Assert.Equal(["north", "south"], set.Find("region")!.Options!.Select(o => o.Key));
    }

    [Fact]
    public void CF22_removing_a_removed_or_unknown_field_is_refused()
    {
        var kernel = Books(Region(), Remove("region"));

        Only(Refused(kernel, Remove("region")), CustomFieldErrorCodes.FieldNotFound, "name");
        Only(Refused(kernel, Remove("nothing")), CustomFieldErrorCodes.FieldNotFound, "name");
    }
}
