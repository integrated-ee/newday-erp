using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.EInvoicing;
using NewDay.Server;
using static NewDay.Host.Tests.AdditionalModules.AdditionalModulesKit;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 22 Dec 2026, decision 37, on the server that ships, in Staging on a
/// database of its own: a server that is meant to have a connection does not start without it (ES106 to ES108, ES110 to
/// ES115). <c>migrate</c> is in <see cref="RequiredChannelsMigrateTests"/>, the rules one by one in RequiredChannelsTests of
/// the e-invoicing module. Needs Docker.
/// </summary>
public sealed class RequiredChannelsStartTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Key = "EInvoicing:RequiredChannels";

    private const string AllowLive = "--EInvoicing:AllowLive=true";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ES106_the_server_does_not_start_without_the_module_that_connects_a_required_channel()
    {
        // [SCENARIO] ES106, without the toy module.
        AssertRefused(await StartAsync(null, $"--{Key}=toy"), "'toy'");
    }

    [Fact]
    public async Task ES106_the_server_starts_with_the_connection()
    {
        // [SCENARIO] ES106, with the toy module and its Toy:Key.
        AssertStarted(await StartAsync(new ToyRequiredModule(), $"--{Key}=toy"));
    }

    [Fact]
    public async Task A_module_that_names_the_channel_but_registers_no_connection_does_not_count_at_start()
    {
        // [SCENARIO] Decision 37: at start a registered connection counts. ConnectsChannels only says what the build contains.
        AssertRefused(await StartAsync(new ToyRequiredModule(connects: false), $"--{Key}=toy"), "'toy'");
    }

    [Fact]
    public async Task ES107_the_local_operator_does_not_count()
    {
        // [SCENARIO] ES107: it delivers nothing. The control: without the setting the same server starts.
        const string local = "--EInvoicing:UseLocalOperator=true";
        AssertStarted(await StartAsync(null, local));

        AssertRefused(await StartAsync(null, local, $"--{Key}={EstonianOperator.ChannelCode}"), $"'{EstonianOperator.ChannelCode}'", "'local'");
    }

    [Fact]
    public async Task ES108_only_the_missing_code_is_named()
    {
        // [SCENARIO] ES108.
        var start = await StartAsync(new ToyRequiredModule(), $"--{Key}= toy , other ");

        AssertRefused(start, "'other'");
        Assert.False(HasWord(start.Failure!.Message, "toy"), start.Failure.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ES110_sub_keys_stop_the_start(bool withToy)
    {
        // [SCENARIO] ES110. Also with the connection: the setting is wrong whatever is connected.
        AssertRefused(await StartAsync(withToy ? new ToyRequiredModule() : null, $"--{Key}:0=toy"), "comma");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ES111_without_required_channels_the_server_starts_without_a_connection(string? value)
    {
        // [SCENARIO] ES111: as today.
        AssertStarted(await StartAsync(null, value is null ? [] : [$"--{Key}={value}"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ES112_separators_without_a_code_stop_the_start(bool withToy)
    {
        // [SCENARIO] ES112.
        AssertRefused(await StartAsync(withToy ? new ToyRequiredModule() : null, $"--{Key}= , "));
    }

    [Fact]
    public async Task ES113_ES115_a_live_server_does_not_start_with_a_test_connection_and_nothing_ran()
    {
        // [SCENARIO] ES113's first case and ES115: AssertRefused looks at the module's hosted service and the channel's calls.
        AssertRefused(await StartAsync(new ToyRequiredModule(EInvoiceEnvironments.Test), $"--{Key}=toy", AllowLive), "'toy'", "'test'");
    }

    [Fact]
    public async Task ES113_a_live_server_starts_with_a_live_connection()
    {
        // [SCENARIO] ES113's second case.
        AssertStarted(await StartAsync(new ToyRequiredModule(EInvoiceEnvironments.Live), $"--{Key}=toy", AllowLive));
    }

    [Theory]
    [InlineData("toy", EInvoiceEnvironments.Test)]
    [InlineData(null, EInvoiceEnvironments.Test)]
    [InlineData("toy", EInvoiceEnvironments.Live)]
    public async Task ES114_the_start_logs_what_is_required_and_what_is_connected(string? required, string environment)
    {
        // [SCENARIO] ES114, and once more with `live`, so the environment is the connection's own.
        string[] settings = [.. required is null ? [] : new[] { $"--{Key}={required}" }, .. environment == EInvoiceEnvironments.Live ? [AllowLive] : Array.Empty<string>()];

        var start = await StartAsync(new ToyRequiredModule(environment), settings);

        AssertStarted(start);
        AssertLogged(start, Key, required ?? "none");
        AssertLogged(start, CountedToyChannel.ChannelCode, environment);
    }

    [Fact]
    public async Task ES114_a_server_that_requires_and_connects_nothing_says_so_too()
    {
        // [SCENARIO] Decision 37: "every start logs the required codes, or that there are none".
        var start = await StartAsync(null);

        AssertStarted(start);
        AssertLogged(start, Key, "none");
    }

    // ---- Starting --------------------------------------------------------------------------------------------------------

    private sealed record Start(Exception? Failure, StartProbeModule Probe, ToyRequiredModule? Toy);

    /// <summary>Builds and starts the server, and stops it again. The spec does not say which of the two finds the problem.</summary>
    private async Task<Start> StartAsync(ToyRequiredModule? toy, params string[] settings)
    {
        var probe = new StartProbeModule();
        IModule[] additional = toy is null ? [probe] : [probe, toy];
        var args = Staging(
            await postgres.CreateDatabaseAsync(),
            [
                .. toy is null ? [] : new[] { ToyKey },
                $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-required-channels-" + Guid.NewGuid().ToString("N"))}",
                .. settings,
            ]);
        var failure = await Record.ExceptionAsync(async () =>
        {
            await using var app = ServerApp.Build(args, additional: additional);
            await app.StartAsync(Ct);
            await app.StopAsync(Ct);
        });
        return new Start(failure, probe, toy);
    }

    /// <summary>One clear error that names the setting and <paramref name="says"/>; no hosted service was started and no channel called.</summary>
    private static void AssertRefused(Start start, params string[] says)
    {
        var error = Assert.IsType<InvalidOperationException>(start.Failure);
        Assert.Contains(Key, error.Message, StringComparison.Ordinal);
        Assert.All(says, s => Assert.Contains(s, error.Message, StringComparison.Ordinal));
        Assert.Equal((0, 0, 0), (start.Probe.First.Starts, start.Toy?.HostedService.Starts ?? 0, start.Toy?.Channel.Calls ?? 0));
    }

    private static void AssertStarted(Start start)
    {
        Assert.Null(start.Failure);
        Assert.Equal((1, start.Toy is null ? 0 : 1), (start.Probe.First.Starts, start.Toy?.HostedService.Starts ?? 0));
    }

    /// <summary>One line has all of <paramref name="words"/>.</summary>
    private static void AssertLogged(Start start, params string[] words) =>
        Assert.True(
            start.Probe.Log.Lines.Any(line => words.All(w => HasWord(line, w))),
            $"No line has {string.Join(" and ", words)}:{Environment.NewLine}{string.Join(Environment.NewLine, start.Probe.Log.Lines)}");

    private static bool HasWord(string text, string word) =>
        Regex.IsMatch(text, $@"(?<![\w-]){Regex.Escape(word)}(?![\w-])", RegexOptions.CultureInvariant);
}
