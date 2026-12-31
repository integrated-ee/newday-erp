using Microsoft.Extensions.Configuration;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>What decision 37 of docs/specs/e-invoice-channel-seams.md leaves open about how the setting is read; the rest is in <see cref="RequiredChannelsTests"/>.</summary>
public sealed class RequiredChannelsSettingTests
{
    private static IReadOnlyList<string> Read(string value) =>
        EInvoiceRequiredChannels.From(new ConfigurationBuilder().AddInMemoryCollection([KeyValuePair.Create<string, string?>(EInvoiceRequiredChannels.Key, value)]).Build());

    [Theory]
    [InlineData(" ")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void Spaces_only_are_refused_like_separators_without_a_code(string value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Read(value));
        Assert.Contains(EInvoiceRequiredChannels.Key, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_code_written_twice_counts_once_and_is_named_once()
    {
        var required = Read("toy, other,toy , Toy");
        Assert.Equal(["toy", "other", "Toy"], required);

        var error = Assert.Throws<InvalidOperationException>(() => EInvoiceRequiredChannels.CheckStart(required, [], allowLive: false));
        Assert.Equal(2, error.Message.Split("'toy'").Length);
    }
}
