using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>How the provider of <see cref="PdFailingModule"/> fails.</summary>
public enum PdFailure
{
    /// <summary>It refuses with a typed error that names a rule.</summary>
    Refuses,

    /// <summary>It throws an exception of its own.</summary>
    Throws,

    /// <summary>It asks a slot nobody provides.</summary>
    AsksNobody,

    /// <summary>Its answer has no list of linked subjects.</summary>
    AnswersWithoutLinks,
}

/// <summary>A module whose <c>person-data.subjects</c> provider fails for one subject; what it says holds the person's data.</summary>
/// <param name="failure">How it fails.</param>
/// <param name="failsFor">The subject it fails for; for any other it passes on the answer before it.</param>
public sealed class PdFailingModule(PdFailure failure, PersonalDataSubject failsFor) : IModule
{
    public const string ModuleName = "pd-failing";

    /// <summary>What the provider puts into its own error or exception.</summary>
    public static readonly string Said = $"cannot say whether {PdData.PName} <{PdData.PNewEmail}> is a person";

    public string Name => ModuleName;

    public void Register(IModuleBuilder builder) => builder.Provide(PersonalDataSlots.Subjects, new Provider(failure, failsFor));

    private sealed class Provider(PdFailure failure, PersonalDataSubject failsFor) : IChainedProvider<PersonalDataSubject, PersonalDataSubjectFacts?>
    {
        public PersonalDataSubjectFacts? Provide(PersonalDataSubject request, PersonalDataSubjectFacts? previous, IReadContext reads)
        {
            if (request != failsFor)
            {
                return previous;
            }

            switch (failure)
            {
                case PdFailure.Refuses:
                    throw new HookRefusedException(new TypedError("pd-failing.incomplete", Said, rule: "answer-complete", args: ErrorArgs.Of(("name", PdData.PName))));
                case PdFailure.Throws:
                    throw new InvalidOperationException(Said);
                case PdFailure.AsksNobody:
                    _ = reads.Provide(PersonalDataSlots.Retention, new RetentionRequest(reads.Context.Company, PdData.S1Date));
                    return previous;
                default:
                    return new PersonalDataSubjectFacts(true, null!);
            }
        }
    }
}

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD110-PD112 (#969) on both kernels: when a module cannot say what it knows about
/// a person, finding, erasing and exporting that person's data is refused with one typed error that names the module and the
/// rule and holds nothing of the person; nothing is left out unsaid and nothing is half done.
/// </summary>
public abstract class PersonalDataProviderRefusalScenarios(IPdReviewKernelFactory factory)
{
    private const string Code = "personal-data.provider-failed";

    private readonly PdClock _clock = new();

    /// <summary>P registered with its new e-mail, Q registered, contact C with P's new e-mail and linked to P.</summary>
    private async Task<PdKernel> StartAsync(PdFailure failure, PersonalDataSubject failsFor)
    {
        _clock.Now = PdData.Nov5;
        var kernel = await factory.StartAsync(_clock, new PdModule(withRetention: false), new PdFailingModule(failure, failsFor));
        await kernel.Under.GivenAsync(
            PdData.RegisterP(),
            new ChangePersonEmail(PdData.Id(), PdData.P, PdData.PNewEmail),
            PdData.RegisterQ(),
            new RegisterContact(PdData.Id(), PdData.C, "Mari M.", PdData.PNewEmail, [PdData.P]));
        return kernel;
    }

    private static string RuleOf(PdFailure failure) => failure == PdFailure.Refuses ? "answer-complete" : "provider-answers";

    private static void AssertNamesTheModuleAndNobody(TypedError error, PdFailure failure)
    {
        Assert.Equal((Code, RuleOf(failure), (string?)null), (error.Code, error.Rule, error.Field));
        Assert.Contains(PdFailingModule.ModuleName, error.Message, StringComparison.Ordinal);
        Assert.Equal("person-data.subjects", error.Args?["slot"]);
        Assert.Equal(PdFailingModule.ModuleName, error.Args?["provider"]);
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
    public async Task PD110_a_search_a_module_cannot_answer_is_refused_naming_the_module_and_the_rule(PdFailure failure)
    {
        // [SCENARIO] PD110
        await using var kernel = await StartAsync(failure, PdModule.Subject(PdData.P));

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, PdData.PNewEmail, Ct));

        AssertNamesTheModuleAndNobody(refused.Error, failure);

        // What a log would write of it.
        AssertHoldsNobody(refused.ToString());

        // A search that does not ask about P is answered as before.
        Assert.Equal([PdModule.Subject(PdData.Q)], await kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, PdData.QPhone, Ct));
    }

    [Fact]
    public async Task PD111_a_search_is_refused_too_when_the_module_fails_only_for_a_linked_person()
    {
        // [SCENARIO] PD111: C matches by a name only C has; the provider fails for P, whom C's facts link.
        await using var kernel = await StartAsync(PdFailure.Throws, PdModule.Subject(PdData.P));

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => kernel.Export.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, "Mari M.", Ct));

        AssertNamesTheModuleAndNobody(refused.Error, PdFailure.Throws);
    }

    [Theory]
    [InlineData(PdFailure.Refuses)]
    [InlineData(PdFailure.Throws)]
    [InlineData(PdFailure.AsksNobody)]
    [InlineData(PdFailure.AnswersWithoutLinks)]
    public async Task PD112_erasing_and_exporting_are_refused_the_same_way_and_nothing_is_half_done(PdFailure failure)
    {
        // [SCENARIO] PD112: Q comes first and could be erased; P's provider fails.
        await using var kernel = await StartAsync(failure, PdModule.Subject(PdData.P));
        var before = await Canon.StateAsync(kernel.Under);
        PersonalDataSubjectRef[] both = [PdData.Ref(PdData.Q), PdData.Ref(PdData.P)];

        foreach (var command in new Command[] { new ErasePersonalData(PdData.Id(), both), new ExportPersonalData(PdData.Id(), both) })
        {
            var simulated = await kernel.Kernel.SimulateAsync(PdData.Person(_clock), CommandPlan.Of(command), Ct);
            var executed = await kernel.Under.ExecuteAsync(PdData.Person(_clock), command);

            Assert.False(executed.Committed);
            AssertNamesTheModuleAndNobody(Assert.Single(executed.Errors), failure);
            Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        }

        Assert.Equal(before, await Canon.StateAsync(kernel.Under));
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.Q, PersonalDataKeyKind.Master));
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.KeyStatusAsync(PdData.P, PersonalDataKeyKind.Master));
    }
}

public sealed class InMemoryPersonalDataProviderRefusalScenarios() : PersonalDataProviderRefusalScenarios(new InMemoryPdReviewKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPersonalDataProviderRefusalScenarios(PostgresServer server) : PersonalDataProviderRefusalScenarios(new PostgresPdReviewKernelFactory(server));
