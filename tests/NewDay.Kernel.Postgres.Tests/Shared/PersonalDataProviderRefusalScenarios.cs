using System.Diagnostics;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>How the provider of <see cref="PdFailingModule"/> fails.</summary>
public enum PdFailure
{
    /// <summary>It refuses with a typed error whose text, rule and args hold the person's data.</summary>
    Refuses,

    /// <summary>As <see cref="Refuses"/>, the first time only: asked again, it answers.</summary>
    RefusesOnce,

    /// <summary>The given exception comes out of its read.</summary>
    MeetsAFault,

    /// <summary>It throws an exception of its own.</summary>
    Throws,

    /// <summary>It asks a slot nobody provides.</summary>
    AsksNobody,

    /// <summary>Its answer has no list of linked subjects.</summary>
    AnswersWithoutLinks,

    /// <summary>It answers that nobody knows the subject, although the module before it does.</summary>
    DropsTheAnswer,

    /// <summary>It answers without the people that the module before it linked.</summary>
    DropsTheLinks,

    /// <summary>It answers that the subject is no natural person, although the module before it said so.</summary>
    DropsTheNaturalPerson,
}

/// <summary>A module whose <c>person-data.subjects</c> provider fails for one subject; what it says holds the person's data.</summary>
/// <param name="failure">How it fails.</param>
/// <param name="failsFor">The subject it fails for; for any other it passes on the answer before it.</param>
/// <param name="fault">What it meets with <see cref="PdFailure.MeetsAFault"/>.</param>
public sealed class PdFailingModule(PdFailure failure, PersonalDataSubject failsFor, Exception? fault = null) : IModule
{
    public const string ModuleName = "pd-failing";

    /// <summary>What the provider puts into its own error or exception.</summary>
    public static readonly string Said = $"cannot say whether {PdData.PName} <{PdData.PNewEmail}> is a person";

    public string Name => ModuleName;

    public void Register(IModuleBuilder builder) => builder.Provide(PersonalDataSlots.Subjects, new Provider(failure, failsFor, fault));

    private sealed class Provider(PdFailure failure, PersonalDataSubject failsFor, Exception? fault) : IChainedProvider<PersonalDataSubject, PersonalDataSubjectFacts?>
    {
        private bool _refused;

        public PersonalDataSubjectFacts? Provide(PersonalDataSubject request, PersonalDataSubjectFacts? previous, IReadContext reads)
        {
            if (request != failsFor)
            {
                return previous;
            }

            switch (failure)
            {
                case PdFailure.RefusesOnce when _refused:
                    return previous;
                case PdFailure.Refuses or PdFailure.RefusesOnce:
                    _refused = true;
                    throw new HookRefusedException(new TypedError("pd-failing.incomplete", Said, rule: "mari-maasikas", args: ErrorArgs.Of(("name", PdData.PName), ("provider", PdData.PNewEmail))));
                case PdFailure.MeetsAFault:
                    throw fault!;
                case PdFailure.Throws:
                    throw new InvalidOperationException(Said);
                case PdFailure.AsksNobody:
                    _ = reads.Provide(PersonalDataSlots.Retention, new RetentionRequest(reads.Context.Company, PdData.S1Date));
                    return previous;
                case PdFailure.DropsTheAnswer:
                    return null;
                case PdFailure.DropsTheLinks:
                    return previous! with { Linked = [] };
                case PdFailure.DropsTheNaturalPerson:
                    return previous! with { NaturalPerson = false };
                default:
                    return new PersonalDataSubjectFacts(true, null!);
            }
        }
    }
}

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD110-PD115 (#969) on both kernels: when a module cannot say what it knows about
/// a person, finding, erasing and exporting that person's data is refused with one typed error that names the module and
/// holds nothing of the person; nothing is left out unsaid and nothing is half done.
/// </summary>
public abstract class PersonalDataProviderRefusalScenarios(IPdReviewKernelFactory factory)
{
    private const string Code = "personal-data.provider-failed";

    private readonly PdClock _clock = new();

    /// <summary>P registered with its new e-mail, Q registered, contact C with P's new e-mail and linked to P.</summary>
    private async Task<PdKernel> StartAsync(PdFailure failure, Exception? fault = null, PersonalDataSubject? failsFor = null)
    {
        _clock.Now = PdData.Nov5;
        var kernel = await factory.StartAsync(_clock, new PdModule(withRetention: false), new PdFailingModule(failure, failsFor ?? PdModule.Subject(PdData.P), fault));
        await kernel.Under.GivenAsync(
            PdData.RegisterP(),
            new ChangePersonEmail(PdData.Id(), PdData.P, PdData.PNewEmail),
            PdData.RegisterQ(),
            new RegisterContact(PdData.Id(), PdData.C, "Mari M.", PdData.PNewEmail, [PdData.P]));
        return kernel;
    }

    private static void AssertNamesTheModuleAndNobody(TypedError error, string module = PdFailingModule.ModuleName)
    {
        Assert.Equal((Code, "provider-answers", (string?)null), (error.Code, error.Rule, error.Field));
        Assert.Contains(module, error.Message, StringComparison.Ordinal);
        Assert.Equal("person-data.subjects", error.Args?["slot"]);
        Assert.Equal(module, error.Args?["provider"]);
        AssertHoldsNobody(Canon.Json(error));
    }

    private static void AssertHoldsNobody(string text) =>
        Assert.All(
            [PdData.PName, "Mari", PdData.PNewEmail, PdData.P.ToString("D"), PdData.C.ToString("D")],
            value => Assert.DoesNotContain(value, text, StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData(PdFailure.Refuses)]
    [InlineData(PdFailure.Throws)]
    [InlineData(PdFailure.AsksNobody)]
    [InlineData(PdFailure.AnswersWithoutLinks)]
    public async Task PD110_a_search_a_module_cannot_answer_is_refused_naming_the_module(PdFailure failure)
    {
        // [SCENARIO] PD110
        await using var kernel = await StartAsync(failure);
        using var trace = new Activity("PD110").Start();

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, PdData.PNewEmail, Ct));

        AssertNamesTheModuleAndNobody(refused.Error);

        // What a log would write of it, and the trace: the module and the exception's type name.
        AssertHoldsNobody(refused.ToString());
        var traced = Assert.Single(trace.Events, e => e.Name == Code);
        Assert.Equal(["exception.type", "provider"], traced.Tags.Select(t => t.Key).Order(StringComparer.Ordinal));
        Assert.Contains(traced.Tags, t => t is { Key: "provider", Value: PdFailingModule.ModuleName });
        AssertHoldsNobody(string.Join('|', trace.Events.SelectMany(e => e.Tags).Select(t => $"{t.Key}={t.Value}")));

        // A search that does not ask about P is answered as before.
        Assert.Equal([PdModule.Subject(PdData.Q)], await kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, PdData.QPhone, Ct));
    }

    [Fact]
    public async Task PD111_a_search_is_refused_too_when_the_module_fails_only_for_a_linked_person()
    {
        // [SCENARIO] PD111: C matches by a name only C has; the provider fails for P, whom C's facts link.
        await using var kernel = await StartAsync(PdFailure.Throws);

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, "Mari M.", Ct));

        AssertNamesTheModuleAndNobody(refused.Error);
    }

    [Fact]
    public async Task PD113_a_name_that_is_no_installed_module_is_not_repeated()
    {
        // [SCENARIO] PD113
        await using var kernel = await StartAsync(PdFailure.RefusesOnce);

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, PdData.PNewEmail, Ct));

        AssertNamesTheModuleAndNobody(refused.Error, "unknown");
    }

    [Theory]
    [InlineData("cancellation")]
    [InlineData("database")]
    [InlineData("timeout")]
    [InlineData("lost key")]
    public async Task PD114_a_cancellation_a_database_error_a_timeout_and_a_lost_key_come_out_as_they_are(string kind)
    {
        // [SCENARIO] PD114
        Exception fault = kind switch
        {
            "cancellation" => new OperationCanceledException("cancelled"),
            "database" => new NpgsqlException("the connection is gone"),
            "timeout" => new TimeoutException("the database did not answer in time"),
            _ => new PersonalDataKeyMissingException("the key is gone"),
        };
        await using var kernel = await StartAsync(PdFailure.MeetsAFault, fault);
        var before = await Canon.StateAsync(kernel.Under);
        PersonalDataSubjectRef[] people = [PdData.Ref(PdData.P)];

        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, PdData.PNewEmail, Ct)));
        foreach (var command in new Command[] { new ErasePersonalData(PdData.Id(), people), new ExportPersonalData(PdData.Id(), people) })
        {
            Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => kernel.Under.ExecuteAsync(PdData.Person(_clock), command)));
        }

        Assert.Equal(before, await Canon.StateAsync(kernel.Under));
    }

    [Theory]
    [InlineData(PdFailure.Refuses)]
    [InlineData(PdFailure.Throws)]
    [InlineData(PdFailure.AsksNobody)]
    [InlineData(PdFailure.AnswersWithoutLinks)]
    public async Task PD112_erasing_and_exporting_are_refused_the_same_way_and_nothing_is_half_done(PdFailure failure)
    {
        // [SCENARIO] PD112: Q comes first and could be erased; P's provider fails.
        await using var kernel = await StartAsync(failure);
        var before = await Canon.StateAsync(kernel.Under);
        PersonalDataSubjectRef[] both = [PdData.Ref(PdData.Q), PdData.Ref(PdData.P)];

        foreach (var command in new Command[] { new ErasePersonalData(PdData.Id(), both), new ExportPersonalData(PdData.Id(), both) })
        {
            var simulated = await kernel.Kernel.SimulateAsync(PdData.Person(_clock), CommandPlan.Of(command), Ct);
            var executed = await kernel.Under.ExecuteAsync(PdData.Person(_clock), command);

            Assert.False(executed.Committed);
            AssertNamesTheModuleAndNobody(Assert.Single(executed.Errors));
            Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        }

        Assert.Equal(before, await Canon.StateAsync(kernel.Under));
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.Q, PersonalDataKeyKind.Master));
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.P, PersonalDataKeyKind.Master));
    }

    [Theory]
    [InlineData(PdFailure.DropsTheAnswer)]
    [InlineData(PdFailure.DropsTheLinks)]
    [InlineData(PdFailure.DropsTheNaturalPerson)]
    public async Task PD115_a_module_that_drops_what_an_earlier_one_answered_is_refused_and_named(PdFailure failure)
    {
        // [SCENARIO] PD115: the links are C's, the rest is P's. Without the refusal the person would be left out unsaid.
        var links = failure == PdFailure.DropsTheLinks;
        var (subject, asked, found) = links
            ? (PdModule.ContactSubject(PdData.C), new PersonalDataSubjectRef(PdModule.ContactKind, PdData.C), "Mari M.")
            : (PdModule.Subject(PdData.P), PdData.Ref(PdData.P), PdData.PNewEmail);
        await using var kernel = await StartAsync(failure, failsFor: subject);
        var before = await Canon.StateAsync(kernel.Under);

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, found, Ct));
        AssertNamesTheModuleAndNobody(refused.Error);
        AssertHoldsNobody(refused.ToString());

        foreach (var command in new Command[] { new ErasePersonalData(PdData.Id(), [asked]), new ExportPersonalData(PdData.Id(), [asked]) })
        {
            var simulated = await kernel.Kernel.SimulateAsync(PdData.Person(_clock), CommandPlan.Of(command), Ct);
            var executed = await kernel.Under.ExecuteAsync(PdData.Person(_clock), command);

            Assert.False(executed.Committed);
            AssertNamesTheModuleAndNobody(Assert.Single(executed.Errors));
            Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        }

        Assert.Equal(before, await Canon.StateAsync(kernel.Under));
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.P, PersonalDataKeyKind.Master));
    }
}

public sealed class InMemoryPersonalDataProviderRefusalScenarios() : PersonalDataProviderRefusalScenarios(new InMemoryPdReviewKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPersonalDataProviderRefusalScenarios(PostgresServer server) : PersonalDataProviderRefusalScenarios(new PostgresPdReviewKernelFactory(server));
