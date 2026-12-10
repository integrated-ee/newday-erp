using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>Dimensions, their values, the global dimension slots and dimension sets.</summary>
public sealed class DimensionTests
{
    private static DimensionValueRef V(string dimension, string value) => new(dimension, value);

    /// <summary>Dimensions DEPT, PROJECT, AREA with one value each; DEPT fills global slot 1 and PROJECT slot 3.</summary>
    private static Scenario WithDimensions() => WithCompany(new TestPostModule())
        .GivenExecuted(
            new CreateDimension(Id(), "DEPT", "Department"),
            new CreateDimension(Id(), "PROJECT", "Project"),
            new CreateDimension(Id(), "AREA", "Sales area"),
            new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"),
            new CreateDimensionValue(Id(), "PROJECT", "P1", "Project one"),
            new CreateDimensionValue(Id(), "AREA", "NORTH", "North"),
            new SetGlobalDimensions(Id(), "DEPT", null, "PROJECT", null));

    // --- dimension.create ---------------------------------------------------------------------

    [Fact]
    public void Creating_a_dimension_emits_DimensionCreated_in_its_stream() =>
        WithCompany()
            .When(new CreateDimension(Id(), "DEPT", "Department"))
            .ThenEventsIn(FinanceStreams.Dimension(Company, "DEPT"), new DimensionCreated("DEPT", "Department"))
            .ThenState(FinanceStreams.Dimension(Company, "DEPT"), new DimensionState("DEPT", "Department"));

    [Theory]
    [InlineData("")]
    [InlineData("dept")]
    [InlineData("DE PT")]
    [InlineData("DEPT/1")]
    [InlineData("ABCDEFGHIJ01234567890")]
    public void A_malformed_dimension_code_is_refused(string code) =>
        WithCompany()
            .When(new CreateDimension(Id(), code, "Department"))
            .ThenRefused("dimension.code-invalid", "code");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_dimension_needs_a_name(string name) =>
        WithCompany()
            .When(new CreateDimension(Id(), "DEPT", name))
            .ThenRefused("dimension.name-required", "name");

    [Fact]
    public void Creating_an_existing_dimension_is_refused() =>
        WithCompany()
            .GivenExecuted(new CreateDimension(Id(), "DEPT", "Department"))
            .When(new CreateDimension(Id(), "DEPT", "Department again"))
            .ThenRefused("dimension.duplicate", "code");

    // --- dimension.create-value ---------------------------------------------------------------

    [Fact]
    public void Creating_a_dimension_value_emits_DimensionValueCreated_in_its_stream() =>
        WithCompany()
            .GivenExecuted(new CreateDimension(Id(), "DEPT", "Department"))
            .When(new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"))
            .ThenEventsIn(FinanceStreams.DimensionValue(Company, "DEPT", "SALES"), new DimensionValueCreated("DEPT", "SALES", "Sales"))
            .ThenState(FinanceStreams.DimensionValue(Company, "DEPT", "SALES"), new DimensionValueState("DEPT", "SALES", "Sales"));

    [Fact]
    public void A_value_of_a_missing_dimension_is_refused_and_suggests_creating_the_dimension()
    {
        var result = WithCompany()
            .When(new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"))
            .ThenRefused("dimension.not-found", "dimensionCode");

        Assert.Equal("dimension.create", Error(result, "dimension.not-found").Suggestion?.Command);
    }

    [Fact]
    public void A_value_code_used_twice_in_one_dimension_is_refused() =>
        WithCompany()
            .GivenExecuted(new CreateDimension(Id(), "DEPT", "Department"), new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"))
            .When(new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales again"))
            .ThenRefused("dimension.value-duplicate", "code");

    [Fact]
    public void The_same_value_code_may_exist_in_two_dimensions() =>
        WithCompany()
            .GivenExecuted(
                new CreateDimension(Id(), "DEPT", "Department"),
                new CreateDimension(Id(), "AREA", "Area"),
                new CreateDimensionValue(Id(), "DEPT", "NORTH", "North office"))
            .When(new CreateDimensionValue(Id(), "AREA", "NORTH", "North"))
            .ThenEvents(new DimensionValueCreated("AREA", "NORTH", "North"));

    [Theory]
    [InlineData("")]
    [InlineData("sales")]
    [InlineData("SA LES")]
    public void A_malformed_value_code_is_refused(string code) =>
        WithCompany()
            .GivenExecuted(new CreateDimension(Id(), "DEPT", "Department"))
            .When(new CreateDimensionValue(Id(), "DEPT", code, "Sales"))
            .ThenRefused("dimension.code-invalid", "code");

    // --- dimension.set-global -----------------------------------------------------------------

    [Fact]
    public void Setting_the_global_dimensions_emits_the_four_slots() =>
        WithCompany()
            .GivenExecuted(new CreateDimension(Id(), "DEPT", "Department"), new CreateDimension(Id(), "PROJECT", "Project"))
            .When(new SetGlobalDimensions(Id(), "DEPT", null, "PROJECT", null))
            .ThenEventsIn(FinanceStreams.GlobalDimensions(Company), new GlobalDimensionsSet("DEPT", null, "PROJECT", null))
            .ThenState(FinanceStreams.GlobalDimensions(Company), new GlobalDimensionsState("DEPT", null, "PROJECT", null));

    [Fact]
    public void Setting_the_global_dimensions_again_replaces_the_previous_choice() =>
        WithCompany()
            .GivenExecuted(
                new CreateDimension(Id(), "DEPT", "Department"),
                new CreateDimension(Id(), "PROJECT", "Project"),
                new SetGlobalDimensions(Id(), "DEPT", null, "PROJECT", null))
            .When(new SetGlobalDimensions(Id(), "PROJECT", null, null, null))
            .ThenState(FinanceStreams.GlobalDimensions(Company), new GlobalDimensionsState("PROJECT", null, null, null));

    [Theory]
    [InlineData(1, "global1")]
    [InlineData(2, "global2")]
    [InlineData(3, "global3")]
    [InlineData(4, "global4")]
    public void A_global_slot_naming_a_missing_dimension_is_refused_on_that_slot(int slot, string field) =>
        WithCompany()
            .GivenExecuted(new CreateDimension(Id(), "DEPT", "Department"))
            .When(new SetGlobalDimensions(
                Id(),
                slot == 1 ? "NOPE" : null,
                slot == 2 ? "NOPE" : null,
                slot == 3 ? "NOPE" : null,
                slot == 4 ? "NOPE" : null))
            .ThenRefused("dimension.not-found", field);

    [Fact]
    public void One_dimension_in_two_global_slots_is_refused_on_the_later_slot() =>
        WithCompany()
            .GivenExecuted(new CreateDimension(Id(), "DEPT", "Department"))
            .When(new SetGlobalDimensions(Id(), "DEPT", null, "DEPT", null))
            .ThenRefused("dimension.global-duplicate", "global3");

    // --- DimensionSets.IdOf (pure) ------------------------------------------------------------

    [Fact]
    public void The_empty_dimension_set_has_id_0() =>
        Assert.Equal(0L, DimensionSets.IdOf([]));

    [Fact]
    public void A_non_empty_dimension_set_has_a_positive_id() =>
        Assert.True(DimensionSets.IdOf([V("DEPT", "SALES")]) > 0);

    [Fact]
    public void The_dimension_set_id_does_not_depend_on_the_order_of_the_values() =>
        Assert.Equal(
            DimensionSets.IdOf([V("DEPT", "SALES"), V("PROJECT", "P1"), V("AREA", "NORTH")]),
            DimensionSets.IdOf([V("AREA", "NORTH"), V("DEPT", "SALES"), V("PROJECT", "P1")]));

    [Fact]
    public void Different_dimension_sets_get_different_ids()
    {
        DimensionValueRef[][] sets =
        [
            [V("A", "1")],
            [V("A", "2")],
            [V("B", "1")],
            [V("A", "1"), V("B", "1")],
            [V("A", "1"), V("B", "2")],
            [V("A", "2"), V("B", "1")],
            [V("AB", "C")],
            [V("A", "BC")],
            [V("A", "B"), V("C", "D")],
            [V("A", "BC"), V("D", "E")],
        ];

        var ids = sets.Select(s => DimensionSets.IdOf(s)).ToArray();

        Assert.All(ids, id => Assert.True(id > 0));
        Assert.Equal(ids.Length, ids.Distinct().Count());
    }

    [Fact]
    public void A_dimension_twice_in_one_set_is_rejected() =>
        Assert.ThrowsAny<ArgumentException>(() => DimensionSets.IdOf([V("DEPT", "SALES"), V("DEPT", "SERVICE")]));

    // --- DimensionSets.Resolve (through a posting-style handler) ------------------------------

    [Fact]
    public void Resolving_no_values_gives_no_dimensions_and_registers_nothing() =>
        WithDimensions()
            .When(new ResolveDimensions(Id(), []))
            .ThenEvents(new DimensionsResolved(new Dimensions(null, null, null, null, 0), Registered: false));

    [Fact]
    public void Resolving_values_fills_the_global_slots_and_registers_a_new_set_ordered_by_dimension_code()
    {
        DimensionValueRef[] values = [V("PROJECT", "P1"), V("DEPT", "SALES"), V("AREA", "NORTH")];
        var id = DimensionSets.IdOf(values);

        WithDimensions()
            .When(new ResolveDimensions(Id(), values))
            .ThenEventsIn(
                FinanceStreams.DimensionSet(Company, id),
                new DimensionSetRegistered(id, [V("AREA", "NORTH"), V("DEPT", "SALES"), V("PROJECT", "P1")]))
            .ThenState(FinanceStreams.DimensionSet(Company, id), new DimensionSetState(id, [V("AREA", "NORTH"), V("DEPT", "SALES"), V("PROJECT", "P1")]));
    }

    [Fact]
    public void The_resolved_line_dimensions_carry_the_global_values_and_the_set_id()
    {
        DimensionValueRef[] values = [V("PROJECT", "P1"), V("DEPT", "SALES"), V("AREA", "NORTH")];
        var id = DimensionSets.IdOf(values);

        var result = WithDimensions().When(new ResolveDimensions(Id(), values));

        var resolved = Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<DimensionsResolved>());
        Assert.Equal(new DimensionsResolved(new Dimensions("SALES", null, "P1", null, id), Registered: true), resolved);
    }

    [Fact]
    public void A_set_already_registered_is_not_registered_again_whatever_the_order_of_its_values()
    {
        DimensionValueRef[] first = [V("PROJECT", "P1"), V("DEPT", "SALES"), V("AREA", "NORTH")];
        DimensionValueRef[] again = [V("AREA", "NORTH"), V("PROJECT", "P1"), V("DEPT", "SALES")];
        var id = DimensionSets.IdOf(first);

        WithDimensions()
            .GivenExecuted(new ResolveDimensions(Id(), first))
            .When(new ResolveDimensions(Id(), again))
            .ThenEvents(new DimensionsResolved(new Dimensions("SALES", null, "P1", null, id), Registered: false));
    }

    [Fact]
    public void Without_global_dimension_setup_the_slots_stay_empty_but_the_set_id_is_kept()
    {
        DimensionValueRef[] values = [V("AREA", "NORTH")];

        WithCompany(new TestPostModule())
            .GivenExecuted(new CreateDimension(Id(), "AREA", "Sales area"), new CreateDimensionValue(Id(), "AREA", "NORTH", "North"))
            .When(new ResolveDimensions(Id(), values))
            .ThenEvents(
                new DimensionsResolved(new Dimensions(null, null, null, null, DimensionSets.IdOf(values)), Registered: true),
                new DimensionSetRegistered(DimensionSets.IdOf(values), values));
    }

    [Fact]
    public void An_unknown_dimension_is_refused_at_its_position_in_the_values() =>
        WithDimensions()
            .When(new ResolveDimensions(Id(), [V("DEPT", "SALES"), V("COLOUR", "RED")]))
            .ThenRefused("dimension.not-found", "lines[0].dimensions[1]");

    [Fact]
    public void An_unknown_value_is_refused_at_its_position_in_the_values() =>
        WithDimensions()
            .When(new ResolveDimensions(Id(), [V("DEPT", "NOPE")]))
            .ThenRefused("dimension.value-not-found", "lines[0].dimensions[0]");

    [Fact]
    public void A_dimension_given_twice_is_refused_at_the_second_occurrence() =>
        WithDimensions()
            .When(new ResolveDimensions(Id(), [V("DEPT", "SALES"), V("AREA", "NORTH"), V("DEPT", "SALES")]))
            .ThenRefused("dimension.set-duplicate-dimension", "lines[0].dimensions[2]");
}
