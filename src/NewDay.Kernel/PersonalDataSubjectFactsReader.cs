using System.Data.Common;
using System.Diagnostics;

namespace NewDay.Kernel;

/// <summary>
/// Asks <see cref="PersonalDataSlots.Subjects"/> what the modules know about a person, for finding, erasing and exporting
/// personal data. A module that cannot answer refuses the whole request (spec personal-data PD110-PD112, #969): leaving its
/// part out would give an incomplete copy or erasure that looks complete.
/// </summary>
internal static class PersonalDataSubjectFactsReader
{
    /// <summary>
    /// The subjects among <paramref name="matches"/> that the providers know, and those their facts link that the providers
    /// know too, ordered by text form (decisions 12 (x) and 12 (aa), PD78, PD81, PD82).
    /// </summary>
    /// <param name="reads">The read context of the company the search runs in.</param>
    /// <param name="matches">The subjects a stored text names.</param>
    /// <exception cref="QueryRefusedException">A provider cannot answer.</exception>
    public static IReadOnlyList<PersonalDataSubject> Known(RecordingReadContext reads, IEnumerable<PersonalDataSubject> matches)
    {
        var found = new HashSet<PersonalDataSubject>();
        try
        {
            foreach (var subject in matches)
            {
                if (Ask(reads, subject) is not { } facts)
                {
                    continue;
                }

                found.Add(subject);
                found.UnionWith(facts.Linked.Where(l => Ask(reads, l) is not null));
            }
        }
        catch (HookRefusedException e)
        {
            throw new QueryRefusedException(e.Error);
        }

        return [.. found.OrderBy(s => s.ToString(), StringComparer.Ordinal)];
    }

    /// <summary>What the providers say about <paramref name="subject"/>; null when none knows it.</summary>
    /// <param name="reads">The read context.</param>
    /// <param name="subject">The subject.</param>
    /// <exception cref="HookRefusedException">
    /// A provider cannot answer: <see cref="PersonalDataErrorCodes.ProviderFailed"/>, which refuses a command.
    /// </exception>
    public static PersonalDataSubjectFacts? Ask(IReadContext reads, PersonalDataSubject subject)
    {
        try
        {
            var facts = reads.Provide(PersonalDataSlots.Subjects, subject);
            if (Usable(facts))
            {
                return facts;
            }
        }
        catch (Exception e) when (IsProviders(e))
        {
            throw new HookRefusedException(Refusal(reads, subject, e));
        }

        throw new HookRefusedException(Refusal(reads, subject, null));
    }

    /// <summary>A plugin's answer can lack the list although the type says it is there.</summary>
    private static bool Usable(PersonalDataSubjectFacts? facts) => facts is not { Linked: null };

    /// <summary>False for what is not the provider's doing: the kernel's own signals, a database that fails and a lost key.</summary>
    private static bool IsProviders(Exception e) =>
        e is not (StreamNotLoadedException or PlanFootprintExceededException or OperationCanceledException or OutOfMemoryException or DbException or PersonalDataKeyMissingException);

    /// <summary>
    /// The refusal, naming the module. What the provider says itself (text, rule, args, exception) stays out, of the error and
    /// of the trace: it may hold the person's data.
    /// </summary>
    private static TypedError Refusal(IReadContext reads, PersonalDataSubject subject, Exception? failure)
    {
        var provider = reads is RecordingReadContext { Catalog: var catalog }
            ? FailingModule(catalog, reads, subject) ?? NamedModule(catalog, failure) ?? "unknown"
            : "unknown";

        // For whoever looks for the cause: the exception's type only, never its text or stack.
        Activity.Current?.AddEvent(new ActivityEvent(
            PersonalDataErrorCodes.ProviderFailed,
            tags: new ActivityTagsCollection { ["provider"] = provider, ["exception.type"] = failure?.GetType().Name ?? "none" }));
        return new TypedError(
            PersonalDataErrorCodes.ProviderFailed,
            $"The module {provider} could not say what it knows about a person ({PersonalDataSlots.Subjects.Name}), so nothing was found, exported or erased.",
            rule: "provider-answers",
            args: ErrorArgs.Of(("slot", PersonalDataSlots.Subjects.Name), ("provider", provider)));
    }

    /// <summary>
    /// The module whose provider fails, found by asking them again one by one: they are pure, so the same one fails. Null when
    /// each answers and the kernel refused an answer, whose error then names the module.
    /// </summary>
    private static string? FailingModule(ModuleCatalog catalog, IReadContext reads, PersonalDataSubject subject)
    {
        var providers = catalog.SlotProviders(PersonalDataSlots.Subjects.Name, SlotMode.Chained);
        var facts = PersonalDataSlots.Subjects.Initial(subject);
        for (var i = 0; i < providers.Count; i++)
        {
            try
            {
                facts = ((IChainedProvider<PersonalDataSubject, PersonalDataSubjectFacts?>)providers[i]).Provide(subject, facts, reads);
            }
            catch (Exception e) when (IsProviders(e))
            {
                return catalog.SlotProviderModule(PersonalDataSlots.Subjects.Name, i);
            }

            if (!Usable(facts))
            {
                return catalog.SlotProviderModule(PersonalDataSlots.Subjects.Name, i);
            }
        }

        return null;
    }

    /// <summary>The module a refusal of the kernel names; null when it is no installed module's name, which could be anything.</summary>
    private static string? NamedModule(ModuleCatalog catalog, Exception? failure) =>
        failure is HookRefusedException { Error.Args: { } args } && args.TryGetValue("provider", out var name) && catalog.Modules.Contains(name, StringComparer.Ordinal) ? name : null;
}
