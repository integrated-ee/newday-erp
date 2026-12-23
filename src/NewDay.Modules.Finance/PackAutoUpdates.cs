using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// What a pack step does to the company's data; decides whether the system may apply it without a person
/// (docs/specs/auto-pack-updates.md section 1). No zero member, so <c>default</c> is not a kind.
/// </summary>
public enum PackStepKind
{
    /// <summary>Creates records the company does not have; writes no stream that existed before the run.</summary>
    Additive = 1,

    /// <summary>Changes a record that exists (a flag, a rate row, a default on an existing record).</summary>
    Modifying = 2,

    /// <summary>Creates something that later acts as whoever applied it (a schedule). The system cannot own it.</summary>
    Delegating = 3,
}

/// <summary>A missing step of a pack, marked Auto (the system may apply it) or Held (it waits for a person).</summary>
/// <param name="Step">The step.</param>
/// <param name="Auto">True when the system may apply it; false when it waits for a person.</param>
public sealed record PlannedSetupStep(SetupStep Step, bool Auto);

/// <summary>
/// The one planner of both paths (docs/specs/auto-pack-updates.md section 2): the steps of a pack whose record the
/// company does not have, in pack order, each Auto or Held. Pure.
/// </summary>
public static class SetupPackPlanner
{
    /// <summary>
    /// The missing steps (<see cref="SetupStep.Exists"/> false) in pack order, each marked by the first rule that applies:
    /// a modifying or delegating step is Held; an additive step that completes a step is Held unless that step is missing
    /// and Auto; an additive step is Held when a step it requires (transitively) is missing and Held; every other missing
    /// additive step is Auto. Present steps are left out, whatever their kind.
    /// </summary>
    /// <param name="pack">The pack.</param>
    /// <param name="company">The company.</param>
    /// <param name="reads">The reads.</param>
    public static IReadOnlyList<PlannedSetupStep> Plan(SetupPack pack, CompanyId company, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(reads);
        var byKey = pack.Steps.ToDictionary(s => s.Key, StringComparer.Ordinal);
        var missing = pack.Steps.Where(s => !s.Exists(company, reads)).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        var held = pack.Steps.Where(s => missing.Contains(s.Key) && s.Kind != PackStepKind.Additive).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);

        // The rules feed each other (a held completion holds what requires it), so apply them until nothing changes.
        bool changed;
        do
        {
            changed = false;
            foreach (var step in pack.Steps)
            {
                if (!missing.Contains(step.Key) || held.Contains(step.Key))
                {
                    continue;
                }

                var completesHeld = step.Completes is { } completed && (!missing.Contains(completed) || held.Contains(completed));
                if (completesHeld || RequiredKeys(step, byKey).Any(k => missing.Contains(k) && held.Contains(k)))
                {
                    held.Add(step.Key);
                    changed = true;
                }
            }
        }
        while (changed);

        return [.. pack.Steps.Where(s => missing.Contains(s.Key)).Select(s => new PlannedSetupStep(s, !held.Contains(s.Key)))];
    }

    /// <summary>The keys a step requires, transitively (the pack refuses cycles).</summary>
    private static HashSet<string> RequiredKeys(SetupStep step, Dictionary<string, SetupStep> byKey)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(step.Requires);
        while (pending.Count > 0)
        {
            var key = pending.Pop();
            if (keys.Add(key) && byKey.TryGetValue(key, out var required))
            {
                foreach (var next in required.Requires)
                {
                    pending.Push(next);
                }
            }
        }

        return keys;
    }

    /// <summary>The contract name of a step's command, e.g. <c>account.create</c>.</summary>
    /// <param name="step">The step.</param>
    internal static string CommandName(SetupStep step)
    {
        var type = step.Create(Guid.Empty).GetType();
        return ContractNameAttribute.Of(type) ?? type.Name;
    }
}

/// <summary>
/// Applies the additive steps of the installed version of a pack the company already has (docs/specs/auto-pack-updates.md
/// section 2): the step reactor adds only the steps the planner marks Auto, with <see cref="SetupPacks.AutoStepCommandId"/>.
/// Internal; the system actor only; only as the first step of an add-only plan. The pack update worker runs it.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PackCode">The pack code.</param>
[ContractName("countrypack.apply-additions"), InternalCommand, AddOnlyPlan]
[Label("en", "Apply country pack additions"), Label("et", "Rakenda riigipaketi lisandused")]
public sealed record ApplyCountryPackAdditions(
    Guid CommandId,
    [Label("en", "Pack"), Label("et", "Pakett")] string PackCode) : Command(CommandId);

/// <summary>The additive steps of a pack version were applied; they follow in the same plan.</summary>
/// <param name="PackCode">The pack code.</param>
/// <param name="Version">The installed version the additions are of.</param>
/// <param name="Country">The country the pack is for, or null for a regional pack.</param>
/// <param name="FromVersion">The version applied in full before the run.</param>
/// <param name="Added">The pack's Auto steps counted by command (the ledger and payment follow-ups are not counted).</param>
/// <param name="Held">The keys of the steps that wait for a person; empty when the pack is now fully at <paramref name="Version"/>.</param>
[ContractName("countrypack.additions-applied")]
[Label("en", "Country pack additions applied"), Label("et", "Riigipaketi lisandused rakendatud")]
public sealed record CountryPackAdditionsApplied(
    [Label("en", "Pack"), Label("et", "Pakett")] string PackCode,
    [Label("en", "Version"), Label("et", "Versioon")] int Version,
    [Label("en", "Country"), Label("et", "Riik")] string? Country,
    [Label("en", "Previous version"), Label("et", "Eelmine versioon")] int FromVersion,
    [Label("en", "Added"), Label("et", "Lisatud")] IReadOnlyList<PackStepCount> Added,
    [Label("en", "Steps waiting for a person's decision"), Label("et", "Inimese otsust ootavad sammud")] IReadOnlyList<string> Held) : Event;

/// <summary>How many steps of one command a run adds, e.g. <c>account.create</c> × 9; in the order of first appearance in the pack.</summary>
/// <param name="Command">The command's contract name.</param>
/// <param name="Count">How many.</param>
public sealed record PackStepCount(
    [Label("en", "Command"), Label("et", "Käsk")] string Command,
    [Label("en", "Count"), Label("et", "Arv")] int Count);

/// <summary>
/// Records that the worker could not apply a version's additions; it does not try that version again
/// (docs/specs/auto-pack-updates.md section 6). Internal; the system actor only.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PackCode">The pack code.</param>
/// <param name="Version">The version whose additions were refused.</param>
/// <param name="Reasons">Why.</param>
[ContractName("countrypack.record-additions-refusal"), InternalCommand]
[Label("en", "Record country pack additions refusal"), Label("et", "Salvesta riigipaketi lisanduste tagasilükkamine")]
public sealed record RecordCountryPackAdditionsRefusal(
    Guid CommandId,
    [Label("en", "Pack"), Label("et", "Pakett")] string PackCode,
    [Label("en", "Version"), Label("et", "Versioon")] int Version,
    [Label("en", "Reasons"), Label("et", "Põhjused")] IReadOnlyList<PackRefusalReason> Reasons) : Command(CommandId);

/// <summary>The automatic additions of a pack version were refused; nothing of them was changed.</summary>
/// <param name="PackCode">The pack code.</param>
/// <param name="Version">The version.</param>
/// <param name="Reasons">Why.</param>
[ContractName("countrypack.additions-refused")]
[Label("en", "Country pack additions refused"), Label("et", "Riigipaketi lisandused tagasi lükatud")]
public sealed record CountryPackAdditionsRefused(
    [Label("en", "Pack"), Label("et", "Pakett")] string PackCode,
    [Label("en", "Version"), Label("et", "Versioon")] int Version,
    [Label("en", "Reasons"), Label("et", "Põhjused")] IReadOnlyList<PackRefusalReason> Reasons) : Event;

/// <summary>
/// A typed error of the refused run (code, field, rule and the key of the step that was refused), or the code
/// <c>countrypack.additions-failed</c> for an exception (no message: an exception's text may hold anything).
/// </summary>
/// <param name="Code">The error code.</param>
/// <param name="Field">The error's field, or null.</param>
/// <param name="Rule">The error's rule, or null.</param>
/// <param name="StepKey">The refused step's key, or null for the additions command's own error.</param>
public sealed record PackRefusalReason(
    [Label("en", "Error code"), Label("et", "Veakood")] string Code,
    [Label("en", "Field"), Label("et", "Väli")] string? Field,
    [Label("en", "Rule"), Label("et", "Reegel")] string? Rule,
    [Label("en", "Pack step"), Label("et", "Paketi samm")] string? StepKey);

/// <summary>An admin (a person) has read the notice of an automatic pack update; it clears it for the whole company.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PackCode">The pack code.</param>
/// <param name="Version">The version of the update read.</param>
[ContractName("countrypack.acknowledge-update")]
[Label("en", "Mark pack update as read"), Label("et", "Märgi paketi uuendus loetuks")]
public sealed record AcknowledgeCountryPackUpdate(
    Guid CommandId,
    [Label("en", "Pack"), Label("et", "Pakett")] string PackCode,
    [Label("en", "Version"), Label("et", "Versioon")] int Version) : Command(CommandId);

/// <summary>The notice of a pack's automatic update was marked as read.</summary>
/// <param name="PackCode">The pack code.</param>
/// <param name="Version">The version of the update.</param>
[ContractName("countrypack.update-acknowledged")]
[Label("en", "Country pack update marked as read"), Label("et", "Riigipaketi uuendus loetuks märgitud")]
public sealed record CountryPackUpdateAcknowledged(
    [Label("en", "Pack"), Label("et", "Pakett")] string PackCode,
    [Label("en", "Version"), Label("et", "Versioon")] int Version) : Event;

/// <summary>
/// The automatic updates of a pack since an admin last read the notice, merged (docs/specs/auto-pack-updates.md
/// section 3): the earliest <paramref name="FromVersion"/>, the summed additions, the last run's held keys or refusal.
/// </summary>
/// <param name="FromVersion">The version applied in full before the first unread run.</param>
/// <param name="Version">The version of the last run.</param>
/// <param name="Added">The pack's own steps the runs added, by command, counts summed, in first-seen order.</param>
/// <param name="Held">The keys the last run left for a person.</param>
/// <param name="Refused">The reasons of a refused run; empty otherwise.</param>
/// <param name="Acknowledged">True when an admin read the notice.</param>
public sealed record PackAutoUpdate(int FromVersion, int Version, IReadOnlyList<PackStepCount> Added, IReadOnlyList<string> Held, IReadOnlyList<PackRefusalReason> Refused, bool Acknowledged);
