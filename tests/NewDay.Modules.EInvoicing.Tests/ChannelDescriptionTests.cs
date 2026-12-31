using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// ADR 0066: a later module's description of a channel replaces an earlier one with the same code, for the workers
/// (<see cref="EInvoiceProviders.Of"/>) and for the handlers (<see cref="EInvoiceProviders.Slot"/>). The server is in the
/// host's AdditionalModules tests.
/// </summary>
public sealed class ChannelDescriptionTests
{
    private sealed class Describes(string name, params EInvoiceChannelInfo[] channels) : IModule, IEInvoiceProviderSource
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

        public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [];

        public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() => channels;
    }

    private static EInvoiceChannelInfo Info(string code, string environment, bool receives = true) =>
        new(code, [TestJsonFormat.FormatCode], Sends: true, Receives: receives) { Environment = environment };

    [Fact]
    public void ADR_0066_a_later_description_replaces_the_earlier_one_whole_and_keeps_its_place()
    {
        // [SCENARIO] ADR 0066 decision 1.
        var later = Info("one", "test", receives: false);

        var set = EInvoiceProviders.Of([new Describes("a", Info("one", "local"), Info("two", "local")), new Describes("b", Info("three", "live"), later)]);

        Assert.Equal([("one", "test"), ("two", "local"), ("three", "live")], set.Channels.Select(c => (c.Code, c.Environment)));
        Assert.Same(later, set.Channel("one"));
    }

    [Fact]
    public void ADR_0066_a_code_that_differs_in_case_is_another_channel()
    {
        // [SCENARIO] Codes are compared exactly, as EInvoiceProviderSet.Channel does.
        var set = EInvoiceProviders.Of([new Describes("a", Info("one", "local")), new Describes("b", Info("One", "test"))]);

        Assert.Equal([("one", "local"), ("One", "test")], set.Channels.Select(c => (c.Code, c.Environment)));
    }

    [Theory]
    [InlineData("test", "live", "live")]
    [InlineData("live", "test", "test")]
    [InlineData("test", null, "test")]
    public void ADR_0066_a_handler_records_the_environment_of_the_last_description(string second, string? third, string expected)
    {
        // [SCENARIO] ADR 0066 decisions 1 and 3: the test providers describe `fake` as local; the event has what the last module says.
        List<IModule> modules = [.. AllModules(), new Describes("test.second", Info(FakeChannel.ChannelCode, second))];
        if (third is not null)
        {
            modules.Add(new Describes("test.third", Info(FakeChannel.ChannelCode, third)));
        }

        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), new TestClock(Start));
        Given(kernel, Person, Basics(SetUp(), Si1()));

        var simulated = kernel.Simulate(SignIn(kernel, Person), CommandPlan.Of(Send()));
        var executed = RunOk(kernel, Send());

        Assert.Equal((expected, expected), (OneEvent<EInvoiceSendRequested>(simulated).Environment, OneEvent<EInvoiceSendRequested>(executed).Environment));
        Assert.Equal(expected, Assert.Single(OutboundState(kernel)!.Attempts).Environment);
        Assert.Equal(expected, EInvoiceProviders.Of(modules).Channel(FakeChannel.ChannelCode)?.Environment);
    }

    [Fact]
    public void ADR_0066_for_any_modules_each_code_is_there_once_where_it_came_first_as_it_was_said_last()
    {
        // [INVARIANT] ADR 0066 decision 1.
        var info = Gen.Select(Gen.OneOf("one", "two", "three", "four"), Gen.OneOf("local", "test", "live"), Gen.Bool, Info);
        Gen.Select(info.Array[0, 4].Array[0, 5], m => m).Sample(
            modules =>
            {
                var said = modules.SelectMany(m => m).ToArray();

                var set = EInvoiceProviders.Of([.. modules.Select((m, i) => new Describes("m" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), m))]);

                Assert.Equal(said.Select(c => c.Code).Distinct(StringComparer.Ordinal), set.Channels.Select(c => c.Code));
                Assert.All(set.Channels, c => Assert.Same(said.Last(s => s.Code == c.Code), c));
            },
            iter: 200);
    }
}
