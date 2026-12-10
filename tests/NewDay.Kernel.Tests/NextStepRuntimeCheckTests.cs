using CsCheck;
using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests;

/// <summary>
/// #281, spec <c>docs/specs/explain-palette-et.md</c> section 5 (N1–N7, N11): <see cref="KernelProperties.Check"/> fails when
/// a refusal suggests a command whose code has no next step in every language of the catalogue, by the code the
/// refusal carries at run time. Each fixture raises its refusal in a way the source scan of
/// <c>NextStepCoverageTests</c> does not see: a code passed through a helper, a string-literal code, a constant in a
/// class not named <c>*Errors</c>, a named or fully qualified first argument, a suggestion added to an error built
/// without one.
/// </summary>
public sealed class NextStepRuntimeCheckTests
{
    private static InMemoryKernel Kernel(Func<Poke, TypedError> refuse) => new(new FixtureModule(refuse));

    private static readonly Gen<Command> Pokes = Gen.Guid.Select(id => (Command)new Poke(id));

    private static Exception CheckFails(Func<Poke, TypedError> refuse) =>
        Assert.ThrowsAny<Exception>(() => KernelProperties.Check(() => Kernel(refuse), Pokes, iterations: 5, maxLength: 2));

    private static readonly SuggestedCommand Fix = new("fixture.poke", "Poke again.");

    // N1: a code that reaches TypedError through a helper's parameter (CommandAccess-style).
    private static TypedError Refusal(string code) => new(code, "Refused.", "id", "rule", Fix);

    [Fact]
    public void N1_a_code_passed_through_a_helper_without_a_next_step_fails_the_property_run()
    {
        var failure = CheckFails(_ => Refusal(FixtureRules.WithoutNextStep));

        Assert.Contains("fixture.without-next-step (suggests fixture.poke): no next step in en, et", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void N2_a_string_literal_code_fails_the_property_run()
    {
        var failure = CheckFails(_ => new TypedError("fixture.literal-code", "Refused.", "id", "rule", Fix));

        Assert.Contains("fixture.literal-code (suggests fixture.poke): no next step in en, et", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void N3_a_code_with_an_English_next_step_only_fails_naming_the_missing_language()
    {
        var failure = CheckFails(_ => new TypedError(code: FixtureRules.EnglishOnly, message: "Refused.", suggestion: Fix));

        Assert.Contains("fixture.english-only (suggests fixture.poke): no next step in et", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void N4_a_suggestion_added_to_an_error_built_without_one_is_checked()
    {
        var failure = CheckFails(_ => WithSuggestion(new global::NewDay.Kernel.TypedError(FixtureRules.WithoutNextStep, "Refused."), Fix));

        Assert.Contains("fixture.without-next-step (suggests fixture.poke)", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void N5_a_code_with_en_and_et_next_steps_in_a_class_of_any_name_passes_however_it_is_raised()
    {
        // Through a helper, as a literal: the code value is what counts, not how the source spells it.
        var kernel = Kernel(_ => Refusal("fixture.covered"));
        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(new Poke(Guid.NewGuid())));
        Assert.Equal("fixture.covered", Assert.Single(result.Errors).Code);
        Assert.NotNull(Assert.Single(result.Errors).Suggestion);

        KernelProperties.Check(() => Kernel(_ => Refusal("fixture.covered")), Pokes, iterations: 5, maxLength: 2);
    }

    [Fact]
    public void N6_a_refusal_without_a_suggestion_needs_no_next_step()
    {
        KernelProperties.Check(() => Kernel(_ => new TypedError("fixture.literal-code", "Refused.", "id", "rule")), Pokes, iterations: 5, maxLength: 2);
    }

    [Fact]
    public void N7_a_next_step_on_a_constant_without_a_message_does_not_count_as_the_generator_leaves_it_out()
    {
        var failure = CheckFails(_ => Refusal(FixtureRules.NextStepWithoutMessage));

        Assert.Contains("fixture.next-step-without-message (suggests fixture.poke): no next step in en, et", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void N11_a_refusal_with_a_suggestion_in_a_sync_reactors_follow_up_step_fails_the_property_run()
    {
        // The first step succeeds; its event's sync reactor issues a follow-up command, and that step is refused.
        var kernel = new InMemoryKernel(new FollowUpModule());
        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(new Start(Guid.NewGuid())));
        Assert.True(result.Steps.Count == 2, string.Join("; ", result.Steps.SelectMany(s => s.Errors).Select(e => e.Code + ": " + e.Message)));
        Assert.True(result.Steps[0].Succeeded);
        Assert.Equal("fixture-follow.refused", Assert.Single(result.Steps[1].Errors).Code);

        var failure = Assert.ThrowsAny<Exception>(() => KernelProperties.Check(
            () => new InMemoryKernel(new FollowUpModule()), Gen.Guid.Select(id => (Command)new Start(id)), iterations: 5, maxLength: 2));

        Assert.Contains("fixture-follow.refused (suggests fixture-follow.start): no next step in en, et", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_check_reads_the_codes_of_the_kernel_itself()
    {
        // period.not-open is the kernel's own code with a suggestion; a kernel with no module still knows its next steps.
        var catalog = NextStepCatalog.For(ModuleCatalog.Build([]));

        Assert.Equal(["en", "et"], catalog.Languages);
        Assert.Empty(catalog.MissingLanguages(PeriodErrorCodes.NotOpen));
        Assert.Equal(["en", "et"], catalog.MissingLanguages("fixture.covered"));
    }

    [Fact]
    public void The_catalogue_of_an_installed_module_holds_its_codes_with_the_languages_they_have()
    {
        var catalog = NextStepCatalog.For(ModuleCatalog.Build([new FixtureModule(_ => Refusal(FixtureTexts.Covered))]));

        Assert.Empty(catalog.MissingLanguages(FixtureTexts.Covered));
        Assert.Equal(["et"], catalog.MissingLanguages(FixtureRules.EnglishOnly));
        Assert.Equal(["en", "et"], catalog.MissingLanguages(FixtureRules.WithoutNextStep));
        Assert.Equal(["en", "et"], catalog.MissingLanguages(FixtureTexts.Fact)); // a fact code is not an error code
        Assert.Equal(["en", "et"], catalog.MissingLanguages(FixtureRules.NextStepWithoutMessage));
    }

    [Fact]
    public void Missing_lists_each_code_once_and_skips_errors_without_a_suggestion()
    {
        var catalog = NextStepCatalog.For(ModuleCatalog.Build([new FixtureModule(_ => Refusal(FixtureTexts.Covered))]));

        var missing = catalog.Missing(
        [
            Refusal(FixtureRules.WithoutNextStep),
            Refusal(FixtureRules.WithoutNextStep),
            new TypedError("fixture.literal-code", "No suggestion."),
            Refusal(FixtureTexts.Covered),
            Refusal(FixtureRules.EnglishOnly),
        ]);

        Assert.Equal(
            ["fixture.without-next-step (suggests fixture.poke): no next step in en, et", "fixture.english-only (suggests fixture.poke): no next step in et"],
            missing);
    }

    // N4: the shape of a helper that adds a suggestion to an error someone else built.
    private static TypedError WithSuggestion(TypedError error, SuggestedCommand suggestion) =>
        new(error.Code, error.Message, error.Field, error.Rule, suggestion, error.Args);
}

[ContractName("fixture.poke")]
public sealed record Poke(Guid CommandId) : Command(CommandId);

/// <summary>A module whose one command is always refused, with the error the test gives.</summary>
public sealed class FixtureModule(Func<Poke, TypedError> refuse) : IModule
{
    public string Name => "fixture";

    public void Register(IModuleBuilder builder) =>
        builder.Handle<Poke>((c, _) => Decision.Refuse(refuse(c)));
}

/// <summary>Codes in a class not named <c>*Errors</c>, with texts but not every next step.</summary>
public static class FixtureRules
{
    [Text("en", "Refused.")]
    [Text("et", "Keeldutud.")]
    public const string WithoutNextStep = "fixture.without-next-step";

    [Text("en", "Refused.")]
    [Text("et", "Keeldutud.")]
    [NextStep("en", "Poke again.")]
    public const string EnglishOnly = "fixture.english-only";

    [NextStep("en", "Poke again.")]
    [NextStep("et", "Torka uuesti.")]
    public const string NextStepWithoutMessage = "fixture.next-step-without-message";
}

/// <summary>A covered code and a fact code, in a class named for neither.</summary>
public static class FixtureTexts
{
    [Text("en", "Refused.")]
    [Text("et", "Keeldutud.")]
    [NextStep("en", "Poke again.")]
    [NextStep("et", "Torka uuesti.")]
    public const string Covered = "fixture.covered";

    [Text("en", "Pokes")]
    [Text("et", "Torked")]
    [NextStep("en", "Poke again.")]
    [NextStep("et", "Torka uuesti.")]
    [FactKind(FactKind.Number)]
    public const string Fact = "fixture.pokes";
}

[ContractName("fixture-follow.start")]
public sealed record Start(Guid CommandId) : Command(CommandId);

[ContractName("fixture-follow.finish")]
public sealed record Finish(Guid CommandId) : Command(CommandId);

[ContractName("fixture-follow.started")]
public sealed record Started(Guid FollowUpId) : Event;

/// <summary>A module whose <see cref="Start"/> succeeds and whose sync reactor's follow-up <see cref="Finish"/> is refused with a suggestion.</summary>
public sealed class FollowUpModule : IModule
{
    public string Name => "fixture-follow";

    public void Register(IModuleBuilder builder) => builder
        .Event<Started>()
        .Projection<Started>("fixture-follow.run", (_, e) => e as Started)
        .Handle<Start>((c, _) => Decision.Emit(StreamId.For("fixture-follow.run", c.CommandId.ToString()), new Started(FollowUpId(c.CommandId))))
        .Handle<Finish>((_, _) => Decision.Refuse(new TypedError("fixture-follow.refused", "Refused.", suggestion: new SuggestedCommand("fixture-follow.start", "Start again."))))
        .React(new FinishAfterStart());

    /// <summary>The follow-up's id, derived from the command's so a retry gives the same one.</summary>
    private static Guid FollowUpId(Guid commandId)
    {
        var bytes = commandId.ToByteArray();
        bytes[0] ^= 0xFF;
        return new Guid(bytes);
    }

    private sealed class FinishAfterStart : ISyncReactor<Started>
    {
        public IEnumerable<Command> React(Started @event, IReadContext reads) => [new Finish(@event.FollowUpId)];
    }
}
