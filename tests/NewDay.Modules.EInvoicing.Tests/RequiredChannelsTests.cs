using CsCheck;
using Microsoft.Extensions.Configuration;
using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 22 Dec 2026, decision 37: how <c>EInvoicing:RequiredChannels</c> is
/// read, and the two checks. The server and <c>migrate</c> are in the host's AdditionalModules tests (ES106 to ES115). An
/// error quotes codes and environments like the live guard's: <c>'toy'</c>.
/// </summary>
public sealed class RequiredChannelsTests
{
    private const string Key = "EInvoicing:RequiredChannels";

    private static IConfiguration Settings(params (string Key, string? Value)[] settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, s.Value))).Build();

    private static string RefusedMessage(Action check)
    {
        var error = Assert.Throws<InvalidOperationException>(check);
        Assert.Contains(Key, error.Message, StringComparison.Ordinal);
        return error.Message;
    }

    // ---- From ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_setting_is_EInvoicing_RequiredChannels() => Assert.Equal(Key, EInvoiceRequiredChannels.Key);

    [Fact]
    public void ES111_a_setting_left_out_requires_nothing()
    {
        // [SCENARIO] ES111. The other settings of the section are not taken for sub-keys.
        Assert.Empty(EInvoiceRequiredChannels.From(Settings()));
        Assert.Empty(EInvoiceRequiredChannels.From(Settings(("EInvoicing:AllowLive", "true"), ("EInvoicing:RequiredChannelsNote", "toy"))));
    }

    [Fact]
    public void ES111_an_empty_setting_requires_nothing() => Assert.Empty(EInvoiceRequiredChannels.From(Settings((Key, ""))));

    [Theory]
    [InlineData("toy", "toy")]
    [InlineData(" toy , other ", "toy", "other")]
    [InlineData("other,toy", "other", "toy")]
    [InlineData("ee-operator,\ttoy", "ee-operator", "toy")]
    [InlineData("Toy", "Toy")]
    [InlineData("toy,", "toy")]
    [InlineData("toy,,other", "toy", "other")]
    public void ES108_the_codes_are_separated_by_commas_and_spaces_around_them_do_not_count(string value, params string[] codes)
    {
        // [SCENARIO] ES108. A separator too many beside a code is harmless: the code is still required.
        Assert.Equal(codes, EInvoiceRequiredChannels.From(Settings((Key, value))));
    }

    [Theory]
    [InlineData(" , ")]
    [InlineData(",")]
    [InlineData(",,")]
    [InlineData(",\t,")]
    public void ES112_separators_without_a_code_are_refused(string value)
    {
        // [SCENARIO] ES112: a mistake is never taken for "no check".
        RefusedMessage(() => EInvoiceRequiredChannels.From(Settings((Key, value))));
    }

    [Theory]
    [InlineData(null, "0", "toy")]
    [InlineData(null, "1", "toy")]
    [InlineData(null, "0", "")]
    [InlineData(null, "Toy", "true")]
    [InlineData("", "0", "toy")]
    [InlineData("other", "0", "toy")]
    public void ES110_sub_keys_are_refused_and_the_error_says_how_the_setting_is_written(string? value, string subKey, string subValue)
    {
        // [SCENARIO] ES110, as a list in a settings file would arrive. Also beside a value, whose code alone would be checked.
        var settings = value is null ? Settings(($"{Key}:{subKey}", subValue)) : Settings((Key, value), ($"{Key}:{subKey}", subValue));

        Assert.Contains("comma", RefusedMessage(() => EInvoiceRequiredChannels.From(settings)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void For_any_codes_and_spaces_the_codes_are_read_as_they_were_written()
    {
        // [INVARIANT] Decision 37: trimmed, in order, none lost.
        var space = Gen.OneOf("", " ", "  ", "\t");
        var part = Gen.Select(space, Gen.OneOf("toy", "other", "ee-operator", "a.b", "x1"), space, (before, code, after) => (Code: code, Text: before + code + after));
        part.Array[1, 5].Where(parts => parts.Select(p => p.Code).Distinct().Count() == parts.Length).Sample(
            parts => Assert.Equal(parts.Select(p => p.Code), EInvoiceRequiredChannels.From(Settings((Key, string.Join(',', parts.Select(p => p.Text)))))),
            iter: 200);
    }

    // ---- CheckBuild ------------------------------------------------------------------------------------------------------

    [Fact]
    public void ES109_a_code_that_a_module_connects_passes_the_check_of_the_build()
    {
        // [SCENARIO] ES109. Nothing is asked of the module besides the codes.
        EInvoiceRequiredChannels.CheckBuild(["toy", "other"], [new Plain("a"), new Connects("b", "other"), new Connects("c", "third", "toy")]);
    }

    [Fact]
    public void ES111_the_check_of_the_build_passes_when_nothing_is_required() => EInvoiceRequiredChannels.CheckBuild([], [new Plain("a")]);

    [Fact]
    public void ES109_the_check_of_the_build_names_every_code_no_module_connects_and_no_other()
    {
        // [SCENARIO] ES109.
        var message = RefusedMessage(() => EInvoiceRequiredChannels.CheckBuild(["toy", "missing-1", "missing-2"], [new Connects("a", "toy")]));

        Assert.Contains("'missing-1'", message, StringComparison.Ordinal);
        Assert.Contains("'missing-2'", message, StringComparison.Ordinal);
        Assert.DoesNotContain("'toy'", message, StringComparison.Ordinal);
    }

    [Fact]
    public void ES109_a_module_that_only_describes_the_channel_or_is_named_like_it_does_not_connect_it()
    {
        // [SCENARIO] Decision 37: "unless a module names the code in ConnectsChannels". A country pack describes a channel and
        // brings no connection.
        var modules = new IModule[] { new Describes("a", "toy"), new Plain("toy"), new Connects("b") };

        Assert.Contains("'toy'", RefusedMessage(() => EInvoiceRequiredChannels.CheckBuild(["toy"], modules)), StringComparison.Ordinal);
    }

    [Fact]
    public void A_code_that_differs_in_case_is_another_channel()
    {
        // [SCENARIO] Codes are compared exactly, as EInvoiceProviderSet.Channel does (ADR 0066).
        Assert.Contains("'Toy'", RefusedMessage(() => EInvoiceRequiredChannels.CheckBuild(["Toy"], [new Connects("a", "toy")])), StringComparison.Ordinal);
        Assert.Contains("'Toy'", RefusedMessage(() => EInvoiceRequiredChannels.CheckStart(["Toy"], [new Connection("toy", "test")], allowLive: false)), StringComparison.Ordinal);
    }

    // ---- CheckStart ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("test", false)]
    [InlineData("live", false)]
    [InlineData("live", true)]
    public void ES106_a_connection_that_counts_passes_the_check_at_start(string environment, bool allowLive)
    {
        // [SCENARIO] ES106, ES113. That `live` needs AllowLive is the live guard's business (ES2), not this check's.
        EInvoiceRequiredChannels.CheckStart(["toy"], [new Connection("fake", "local"), new Connection("toy", environment)], allowLive);
    }

    [Theory]
    [InlineData("local", false)]
    [InlineData("local", true)]
    [InlineData("test", true)]
    public void ES107_ES113_a_connection_that_does_not_count_is_refused_with_its_environment(string environment, bool allowLive)
    {
        // [SCENARIO] ES107: `local` never counts. ES113: with AllowLive neither does `test`.
        var message = RefusedMessage(() => EInvoiceRequiredChannels.CheckStart(["toy"], [new Connection("toy", environment)], allowLive));

        Assert.Contains("'toy'", message, StringComparison.Ordinal);
        Assert.Contains($"'{environment}'", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ES106_a_code_without_a_connection_is_refused(bool allowLive)
    {
        // [SCENARIO] ES106; another channel's connection does not help.
        Assert.Contains("'toy'", RefusedMessage(() => EInvoiceRequiredChannels.CheckStart(["toy"], [], allowLive)), StringComparison.Ordinal);
        Assert.Contains("'toy'", RefusedMessage(() => EInvoiceRequiredChannels.CheckStart(["toy"], [new Connection("fake", "live")], allowLive)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ES111_the_check_at_start_passes_when_nothing_is_required(bool allowLive)
    {
        // [SCENARIO] ES111: a connection that would not count is nobody's concern then.
        EInvoiceRequiredChannels.CheckStart([], [], allowLive);
        EInvoiceRequiredChannels.CheckStart([], [new Connection("toy", "local")], allowLive);
    }

    [Fact]
    public void For_any_connections_the_check_at_start_names_exactly_the_codes_without_one_that_counts()
    {
        // [INVARIANT] Decision 37, ES106 to ES108 and ES113 together.
        string[] codes = ["c-1", "c-2", "c-3", "c-4"];
        var environments = Gen.OneOf<string?>(null, "local", "test", "live").Array[codes.Length];
        Gen.Select(environments, Gen.Bool.Array[codes.Length], Gen.Bool).Sample(
            (connected, wanted, allowLive) =>
            {
                Connection[] channels = [.. codes.Zip(connected).Where(c => c.Second is not null).Select(c => new Connection(c.First, c.Second!))];
                string[] required = [.. codes.Where((_, i) => wanted[i])];
                string[] missing = [.. codes.Where((_, i) => wanted[i] && !(connected[i] is "live" || (connected[i] is "test" && !allowLive)))];

                var failure = Record.Exception(() => EInvoiceRequiredChannels.CheckStart(required, channels, allowLive));

                if (missing.Length == 0)
                {
                    Assert.Null(failure);
                    return;
                }

                var message = Assert.IsType<InvalidOperationException>(failure).Message;
                Assert.Equal(missing, codes.Where(c => message.Contains($"'{c}'", StringComparison.Ordinal)));
                Assert.All(
                    codes.Zip(connected).Where(c => c.Second is not null && missing.Contains(c.First)),
                    c => Assert.Contains($"'{c.Second}'", message, StringComparison.Ordinal));
            },
            iter: 500);
    }

    private sealed class Plain(string name) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder)
        {
        }
    }

    private sealed class Connects(string name, params string[] codes) : IModule, IEInvoiceChannelModule
    {
        public string Name => name;

        public IReadOnlyList<string> ConnectsChannels => codes;

        public void Register(IModuleBuilder builder)
        {
        }
    }

    private sealed class Describes(string name, string code) : IModule, IEInvoiceProviderSource
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

        public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [];

        public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() =>
            [new(code, [TestJsonFormat.FormatCode], Sends: true, Receives: true) { Environment = "test" }];
    }

    /// <summary>A connection the check may ask for its code and environment only.</summary>
    private sealed class Connection(string code, string environment) : IEInvoiceChannel
    {
        public string Code => code;

        public string Environment => environment;

        public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default) => throw Called();

        public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default) => throw Called();

        public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default) => throw Called();

        public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) => throw Called();

        private static NotSupportedException Called() => new("The check calls no channel.");
    }
}
