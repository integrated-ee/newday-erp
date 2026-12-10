using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> orchestrator decision 1 (CW14–CW17) and the invariant "no personal data in a
/// warning", on both kernels: a step whose warning's message or any arg contains, as whole words, a personal text with a
/// letter that the step seals is refused <c>personal-data.in-warning</c> (rule <c>no-personal-data-in-warnings</c>, no
/// field) in simulate as in execute and writes nothing; personal texts without a letter (a postal code, a phone number)
/// are not compared; a stored warning holds no personal data, so it outlives an erasure unchanged.
/// </summary>
public abstract class WarningPersonalDataScenarios(IPdKernelFactory factory)
{
    private const string Name = "Mari Maasikas";

    private const string PostalCode = "1500";

    private const string Phone = "+372 5555 1500";

    private readonly PdClock _clock = new();

    private Task<PdKernel> StartAsync()
    {
        _clock.Now = PdData.Nov5;
        return factory.StartAsync(_clock);
    }

    private static RegisterPersonWarned P(PdWarnMode mode, Guid? commandId = null) =>
        new(commandId ?? PdData.Id(), PdData.P, Name, Phone, PostalCode, mode);

    private static void AssertRefusedForPersonalData(ExecutionResult result)
    {
        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal("personal-data.in-warning", PersonalDataErrorCodes.InWarning);
        Assert.Equal((PersonalDataErrorCodes.InWarning, "no-personal-data-in-warnings", (string?)null), (error.Code, error.Rule, error.Field));
        Assert.Empty(result.Warnings);
        Assert.DoesNotContain(Name, Canon.Json(result.Errors), StringComparison.Ordinal);
    }

    private static async Task AssertNothingWrittenAsync(PdKernel kernel, Command command)
    {
        Assert.Null(await kernel.States.GetStateAsync(Ctx.Tenant, PdModule.Person(PdData.P), Ct));
        Assert.Empty(await kernel.Under.History.FindAuditAsync(Ctx.Tenant, [command.CommandId], Ct));
    }

    [Fact]
    public async Task CW14_a_warning_arg_that_repeats_the_sealed_name_is_refused_in_simulate_and_execute()
    {
        // [SCENARIO] CW14
        await using var kernel = await StartAsync();
        var command = P(PdWarnMode.NameArg);

        var simulated = await kernel.Under.SimulateAsync(command);
        var executed = await kernel.Under.ExecuteAsync(command);

        AssertRefusedForPersonalData(simulated);
        AssertRefusedForPersonalData(executed);
        await AssertNothingWrittenAsync(kernel, command);
    }

    [Fact]
    public async Task CW15_the_message_is_checked_too()
    {
        // [SCENARIO] CW15
        await using var kernel = await StartAsync();
        var command = P(PdWarnMode.NameInMessage);

        AssertRefusedForPersonalData(await kernel.Under.SimulateAsync(command));
        AssertRefusedForPersonalData(await kernel.Under.ExecuteAsync(command));
        await AssertNothingWrittenAsync(kernel, command);
    }

    [Fact]
    public async Task CW16_digits_that_equal_a_postal_code_or_phone_number_are_not_compared()
    {
        // [SCENARIO] CW16: "1500" in the message and the amount equals P's postal code and ends P's phone; neither has a
        // letter, so neither is compared.
        await using var kernel = await StartAsync();
        var command = P(PdWarnMode.NumbersOnly);

        var simulated = await kernel.Under.SimulateAsync(command);
        var executed = await kernel.Under.ExecuteAsync(command);

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        var warning = Assert.Single(executed.Warnings);
        Assert.Equal((PdModule.WarnedCode, "1500", PdData.P.ToString("D")), (warning.Code, warning.Args!["amount"], warning.Args["partyId"]));
        Assert.Equal(WarningKit.Json(executed.Warnings), WarningKit.Json(simulated.Warnings));
        Assert.Equal(WarningKit.Json(executed.Warnings), WarningKit.Json((await WarningKit.AuditAsync(kernel.Under, command.CommandId)).Warnings));
    }

    [Fact]
    public async Task CW17_after_P_is_erased_the_stored_warning_is_unchanged_and_a_retry_returns_it()
    {
        // [SCENARIO] CW17
        await using var kernel = await StartAsync();
        var command = P(PdWarnMode.NumbersOnly);
        var committed = await kernel.Under.ExecuteAsync(command);
        Assert.True(committed.Committed, Canon.Json(committed.Errors));
        var before = WarningKit.Json((await WarningKit.AuditAsync(kernel.Under, command.CommandId)).Warnings);

        _clock.Now = PdData.InRetention;
        var erased = await kernel.Under.ExecuteAsync(PdData.Person(_clock), PdData.Erase(PdData.P));
        Assert.True(erased.Committed, Canon.Json(erased.Errors));

        Assert.Equal(before, WarningKit.Json((await WarningKit.AuditAsync(kernel.Under, command.CommandId)).Warnings));
        var retried = await kernel.Under.ExecuteAsync(command);
        Assert.True(retried.Duplicate);
        Assert.Equal(before, WarningKit.Json(retried.Warnings));
        Assert.Equal(PdData.P.ToString("D"), Assert.Single(retried.Warnings).Args!["partyId"]);
    }

    // --- invariant: no personal data in a warning -----------------------------------------------------------------------

    private static readonly string[] Syllables = ["ma", "ri", "kas", "tõ", "nu", "jaa", "pä", "le", "öö", "sik"];

    /// <summary>A name of two words of two to three syllables each: always longer than the sort-key prefix, always with letters.</summary>
    private static readonly Gen<string> Names =
        Gen.Select(Gen.OneOf(Syllables).Array[2, 3], Gen.OneOf(Syllables).Array[2, 3], (a, b) => Capital(string.Concat(a)) + " " + Capital(string.Concat(b)));

    private static string Capital(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    /// <summary>The modes the guard refuses: the name as whole words in the message or an arg.</summary>
    private static bool Refused(PdWarnMode mode) => mode is PdWarnMode.NameArg or PdWarnMode.NameInMessage or PdWarnMode.Greeting;

    private async Task RunAsync(string name, string postalCode, string phone, PdWarnMode mode, Dictionary<PdWarnMode, int> reached)
    {
        await using var kernel = await StartAsync();
        var command = new RegisterPersonWarned(PdData.Id(), PdData.P, name, phone, postalCode, mode);

        var simulated = await kernel.Under.SimulateAsync(command);
        var executed = await kernel.Under.ExecuteAsync(command);

        Assert.Equal(!Refused(mode), executed.Committed);
        Assert.Equal(executed.Succeeded, simulated.Succeeded);
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        if (Refused(mode))
        {
            AssertRefusedForPersonalData(executed);
            await AssertNothingWrittenAsync(kernel, command);
        }
        else
        {
            var audit = await WarningKit.AuditAsync(kernel.Under, command.CommandId);
            Assert.Equal(WarningKit.Json(executed.Warnings), WarningKit.Json(audit.Warnings));
            Assert.Single(audit.Warnings);
        }

        reached[mode] = reached.GetValueOrDefault(mode) + 1;
    }

    [Fact]
    public async Task A_step_commits_exactly_when_no_warning_holds_a_sealed_text_with_a_letter()
    {
        // [SCENARIO] Invariant "no personal data in a warning": random persons and fixture warnings that do or do not
        // repeat a sealed text. Every mode runs once first, so the coverage does not depend on the seed.
        var reached = new Dictionary<PdWarnMode, int>();
        foreach (var mode in Enum.GetValues<PdWarnMode>())
        {
            await RunAsync(Name, PostalCode, Phone, mode, reached);
        }

        Assert.Equal(Enum.GetValues<PdWarnMode>().Length, reached.Count);

        await Gen.Select(Names, Gen.Int[1000, 99999], Gen.Int[1000000, 9999999], Gen.Enum<PdWarnMode>())
            .SampleAsync(
                async t => await RunAsync(t.Item1, t.Item2.ToString(System.Globalization.CultureInfo.InvariantCulture), "+372 " + t.Item3.ToString(System.Globalization.CultureInfo.InvariantCulture), t.Item4, reached),
                iter: Iterations,
                threads: 1);
    }

    /// <summary>How many random persons the property tries.</summary>
    protected abstract int Iterations { get; }
}

public sealed class InMemoryWarningPersonalDataScenarios() : WarningPersonalDataScenarios(new InMemoryPdKernelFactory())
{
    protected override int Iterations => 60;
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresWarningPersonalDataScenarios(PostgresServer server) : WarningPersonalDataScenarios(new PostgresPdKernelFactory(server))
{
    protected override int Iterations => 6;
}
