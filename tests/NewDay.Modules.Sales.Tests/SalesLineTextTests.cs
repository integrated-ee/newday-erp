using NewDay.Kernel;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md §4 (Sales): the display text of a sales line is <c>PersonText.Text</c> unless
/// the person text is null or the erasure placeholder, else <c>Description</c>. <see cref="SalesLineText.Display"/>
/// defines it once for the read views, documents and BT-153.
/// </summary>
public sealed class SalesLineTextTests
{
    private const string Role = "2026-11-02 Analüütik: Requirements workshop";
    private const string Name = "2026-11-02 Mari Maasikas: Requirements workshop";
    private static readonly Guid R1 = new("00000000-0000-0000-0000-0000000000a1");

    [Fact]
    public void Display_is_the_description_when_there_is_no_person_text() =>
        Assert.Equal(Role, SalesLineText.Display(Role, null));

    [Fact]
    public void Display_is_the_person_text_when_it_is_set()
    {
        Assert.Equal(Name, SalesLineText.Display(Role, new LinePersonText("resource", R1, Name)));
    }

    [Fact]
    public void Display_falls_back_to_the_description_when_the_person_text_opens_as_the_placeholder()
    {
        Assert.Equal("[erased]", ErasedPersonalData.Placeholder);
        Assert.Equal(Role, SalesLineText.Display(Role, new LinePersonText("resource", R1, ErasedPersonalData.Placeholder)));
    }

    [Fact]
    public void Display_keeps_a_person_text_that_only_contains_the_placeholder_word()
    {
        // Only the whole placeholder means erased; a text that merely mentions it is shown as it is.
        const string text = "2026-11-02 [erased] review: Requirements workshop";
        Assert.Equal(text, SalesLineText.Display(Role, new LinePersonText("resource", R1, text)));
    }
}
