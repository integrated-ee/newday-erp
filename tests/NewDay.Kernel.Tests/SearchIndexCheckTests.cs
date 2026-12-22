using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/global-search.md decision 3, added by the implementer: the personal-data check of a <c>search.*</c> index.
/// The entries the kernel builds hold three runes of a personal term, so no command and no stored state reaches the
/// refusal (GS57); it is asked here directly, with the keys a broken layout would write.
/// </summary>
public sealed class SearchIndexCheckTests
{
    private const string Company = "00000000-0000-0000-0000-0000000122a1";

    private static readonly StreamId Stream = StreamId.For("toy.check", Company + ":1");

    private static readonly SearchCheckState Mari = new(new Guid("00000000-0000-4000-8000-000000122003"), "Mari Mäasikas", "48001010007");

    private static TypedError? Check(string key, string partition = "starts", SearchCheckState? state = null) =>
        PersonalDataRules.CheckSearchIndex(Stream, state ?? Mari, [new ListIndexPlacement("search.toy-check", Company + "|" + partition, key)]);

    [Theory]
    [InlineData("MAR")]
    [InlineData("480")]
    [InlineData("C-0003")]
    [InlineData("4800101000")] // a letterless text counts whole only
    [InlineData("ARVE")]
    public void A_key_without_four_characters_of_a_person_s_text_passes(string key) => Assert.Null(Check(key));

    [Theory]
    [InlineData("MARI MAASIKAS")]
    [InlineData("MARI")]
    [InlineData("mäas")] // compared folded
    [InlineData("48001010007")]
    [InlineData("X 48001010007")]
    public void A_key_with_more_of_it_is_refused_without_naming_it(string key)
    {
        var error = Check(key);

        Assert.NotNull(error);
        Assert.Equal(PersonalDataErrorCodes.InListIndex, error.Code);
        Assert.Contains("search.toy-check", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(key, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Partition_labels_and_company_ids_are_not_a_person_s_text_but_the_rest_of_a_partition_is()
    {
        var named = Mari with { Name = "Codes Starts Words 0000" };

        Assert.All(new[] { "codes", "starts", "words" }, label => Assert.Null(Check("COD", label, named)));
        Assert.NotNull(Check("COD", "name:codes s|starts", named));
    }

    [Fact]
    public void Characters_are_counted_as_runes()
    {
        var wide = Mari with { Name = "\U00010330\U00010331\U00010332\U00010333" };

        Assert.Null(Check("\U00010330\U00010331\U00010332", state: wide));
        Assert.NotNull(Check("\U00010330\U00010331\U00010332\U00010333", state: wide));
    }

    /// <summary>A person of the check.</summary>
    public sealed record SearchCheckState(
        Guid PersonId,
        [PersonalData("toy-person", nameof(PersonId))] string Name,
        [PersonalData("toy-person", nameof(PersonId))] string Code);
}
