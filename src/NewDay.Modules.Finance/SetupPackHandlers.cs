using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Handlers, projection and reactor of setup packs (docs/specs/system-modules.md, docs/specs/auto-pack-updates.md).</summary>
internal static class SetupPackHandlers
{
    public static Decision Apply(ApplyCountryPack c, IReadContext reads)
    {
        if (Installed(c.PackCode, reads) is not { } pack)
        {
            return Decision.Refuse(InstalledRefusal(c.PackCode, reads));
        }

        // The plan runs only the steps for records the company does not have yet (the step reactor), so those must fit
        // in one plan besides the apply command; a larger pack is refused before anything runs.
        var missing = pack.Steps.Count(step => !step.Exists(reads.Context.Company, reads));
        if (missing > SetupPacks.MaxSteps)
        {
            return Decision.Refuse(TooLarge(pack, missing));
        }

        var stream = FinanceStreams.SetupPack(reads.Context.Company, pack.Code);
        var applied = reads.Get<AppliedSetupPackState>(stream);
        if (applied is not null && applied.Version >= pack.Version)
        {
            return Decision.Refuse(AlreadyApplied(pack, applied.Version));
        }

        return Decision.Emit(stream, new CountryPackApplied(pack.Code, pack.Version, pack.Country));
    }

    /// <summary>
    /// <c>countrypack.apply-additions</c> (spec auto-pack-updates section 2): for the system only, on a pack the company has
    /// and is behind on, once per installed version; records the planner's Auto steps by command and the Held keys.
    /// </summary>
    public static Decision ApplyAdditions(ApplyCountryPackAdditions c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.System)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.SetupPackSystemOnly,
                "Only the system applies a pack's additions; a person applies the pack with countrypack.apply.",
                rule: "system-actor"));
        }

        if (Installed(c.PackCode, reads) is not { } pack)
        {
            return Decision.Refuse(InstalledRefusal(c.PackCode, reads));
        }

        var company = reads.Context.Company;
        var stream = FinanceStreams.SetupPack(company, pack.Code);
        if (reads.Get<AppliedSetupPackState>(stream) is not { } applied)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.SetupPackNotApplied,
                $"Pack {pack.Code} was never applied to the company; its additions apply only to a pack the company has.",
                "packCode",
                "pack-applied"));
        }

        if (applied.Version >= pack.Version)
        {
            return Decision.Refuse(AlreadyApplied(pack, applied.Version));
        }

        if (AdditionsApplied(applied, pack.Version))
        {
            return Decision.Refuse(AdditionsAlreadyApplied(pack.Code, applied.Auto!.Version));
        }

        var plan = SetupPackPlanner.Plan(pack, company, reads);
        var auto = plan.Where(p => p.Auto).Select(p => p.Step).ToArray();
        if (auto.Length > SetupPacks.MaxSteps)
        {
            return Decision.Refuse(TooLarge(pack, auto.Length));
        }

        var added = auto
            .Select(SetupPackPlanner.CommandName)
            .GroupBy(name => name, StringComparer.Ordinal)
            .Select(g => new PackStepCount(g.Key, g.Count()))
            .ToArray();
        var held = plan.Where(p => !p.Auto).Select(p => p.Step.Key).ToArray();
        return Decision.Emit(stream, new CountryPackAdditionsApplied(pack.Code, pack.Version, pack.Country, applied.Version, added, held));
    }

    /// <summary>
    /// <c>countrypack.record-additions-refusal</c> (spec auto-pack-updates sections 2 and 6): for the system only; a refusal
    /// recorded after a person applied the version, or after its additions committed, never wins.
    /// </summary>
    public static Decision RecordRefusal(RecordCountryPackAdditionsRefusal c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.System)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.SetupPackSystemOnly,
                "Only the system records that a pack's automatic additions were refused.",
                rule: "system-actor"));
        }

        if (c.Reasons is not { Count: > 0 })
        {
            // A refusal without a reason would leave the admin a notice that says nothing (review m2 of #511).
            return Decision.Refuse(new TypedError(
                FinanceErrors.SetupPackRefusalReasonsRequired,
                "A refusal of a pack's automatic additions names at least one reason.",
                "reasons",
                "reasons-required"));
        }

        if (!Rules.IsCode(c.PackCode) || reads.Get<AppliedSetupPackState>(FinanceStreams.SetupPack(reads.Context.Company, c.PackCode)) is not { } applied)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.SetupPackNotApplied,
                $"Pack {c.PackCode} was never applied to the company.",
                "packCode",
                "pack-applied"));
        }

        if (applied.Version >= c.Version)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.SetupPackAlreadyApplied,
                FormattableString.Invariant($"Version {applied.Version} of pack {c.PackCode} is already applied; the refusal of version {c.Version} is moot."),
                "version",
                "pack-version-newer"));
        }

        if (AdditionsApplied(applied, c.Version))
        {
            return Decision.Refuse(AdditionsAlreadyApplied(c.PackCode, applied.Auto!.Version));
        }

        return Decision.Emit(FinanceStreams.SetupPack(reads.Context.Company, c.PackCode), new CountryPackAdditionsRefused(c.PackCode, c.Version, [.. c.Reasons ?? []]));
    }

    /// <summary><c>countrypack.acknowledge-update</c> (spec auto-pack-updates section 2): a person reads the unread notice of that version.</summary>
    public static Decision Acknowledge(AcknowledgeCountryPackUpdate c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.SetupPackPersonOnly,
                "Only a person marks a pack update as read; the notice is meant for the company's admins.",
                rule: "person-actor"));
        }

        if (!Rules.IsCode(c.PackCode)
            || reads.Get<AppliedSetupPackState>(FinanceStreams.SetupPack(reads.Context.Company, c.PackCode)) is not { Auto: { Acknowledged: false } auto }
            || auto.Version != c.Version)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.SetupPackNoUpdateToAcknowledge,
                FormattableString.Invariant($"Pack {c.PackCode} has no unread automatic update to version {c.Version}."),
                "version",
                "update-matches"));
        }

        return Decision.Emit(FinanceStreams.SetupPack(reads.Context.Company, c.PackCode), new CountryPackUpdateAcknowledged(c.PackCode, c.Version));
    }

    /// <summary>The projection table of spec auto-pack-updates section 3.</summary>
    public static AppliedSetupPackState? ApplyPack(AppliedSetupPackState? state, Event e) => e switch
    {
        CountryPackApplied a => new AppliedSetupPackState(a.PackCode, a.Version)
        {
            // A person applied what waited: the notice stays until read, with nothing left held.
            Auto = state?.Auto is { } auto && auto.Version <= a.Version ? auto with { Held = [] } : state?.Auto,
        },
        CountryPackAdditionsApplied a => Additions(state ?? new AppliedSetupPackState(a.PackCode, a.FromVersion), a),
        CountryPackAdditionsRefused r when state is not null => state with
        {
            Auto = new PackAutoUpdate(
                Open(state) is { } open ? open.FromVersion : state.Version,
                r.Version,
                Open(state)?.Added ?? [],
                [],
                [.. r.Reasons],
                false),
        },
        CountryPackUpdateAcknowledged k when state?.Auto is { } auto && auto.Version == k.Version => state with { Auto = auto with { Acknowledged = true } },
        _ => state,
    };

    private static AppliedSetupPackState Additions(AppliedSetupPackState state, CountryPackAdditionsApplied a)
    {
        var open = Open(state);
        return state with
        {
            Version = a.Held.Count == 0 ? a.Version : state.Version,
            Auto = new PackAutoUpdate(open?.FromVersion ?? a.FromVersion, a.Version, Merge(open?.Added ?? [], a.Added), [.. a.Held], [], false),
        };
    }

    /// <summary>The installed pack with this code for the company's country, or null.</summary>
    private static SetupPack? Installed(string packCode, IReadContext reads)
    {
        var pack = Rules.IsCode(packCode) ? reads.Provide(SetupPacks.Content, new SetupPackRequest(packCode)) : null;
        if (pack is null || pack.Code != packCode)
        {
            return null;
        }

        var company = reads.Get<CompanyState>(FinanceStreams.Company(reads.Context.Company));
        return company is not null && (pack.Country is null || pack.Country == company.Country) ? pack : null;
    }

    /// <summary>Why <see cref="Installed"/> found no pack: no company, no such pack, or another country's.</summary>
    private static TypedError InstalledRefusal(string packCode, IReadContext reads)
    {
        var company = reads.Get<CompanyState>(FinanceStreams.Company(reads.Context.Company));
        if (company is null)
        {
            return Rules.CompanyNotFound();
        }

        var pack = Rules.IsCode(packCode) ? reads.Provide(SetupPacks.Content, new SetupPackRequest(packCode)) : null;
        if (pack is null || pack.Code != packCode)
        {
            return new TypedError(FinanceErrors.SetupPackNotInstalled, $"No installed module supplies setup pack '{packCode}'.", "packCode", "pack-installed");
        }

        return new TypedError(
            FinanceErrors.SetupPackCountryMismatch,
            $"Pack {pack.Code} is for country {pack.Country}; the company is in {company.Country}.",
            "packCode",
            "pack-country-matches");
    }

    private static TypedError TooLarge(SetupPack pack, int count) => new(
        FinanceErrors.SetupPackTooLarge,
        FormattableString.Invariant($"Pack {pack.Code} would add {count} records; one plan takes at most {SetupPacks.MaxSteps} besides the apply command."),
        "packCode",
        "pack-fits-in-one-plan");

    private static TypedError AlreadyApplied(SetupPack pack, int applied) => new(
        FinanceErrors.SetupPackAlreadyApplied,
        FormattableString.Invariant($"Version {applied} of pack {pack.Code} is already applied; the installed version is {pack.Version}."),
        "packCode",
        "pack-version-newer");

    private static TypedError AdditionsAlreadyApplied(string packCode, int version) => new(
        FinanceErrors.SetupPackAdditionsAlreadyApplied,
        FormattableString.Invariant($"The additions of version {version} of pack {packCode} were already applied."),
        "packCode",
        "additions-version-newer");

    /// <summary>True when the additions of <paramref name="version"/> or a newer one were applied (not refused).</summary>
    private static bool AdditionsApplied(AppliedSetupPackState applied, int version) =>
        applied.Auto is { Refused.Count: 0 } auto && auto.Version >= version;

    /// <summary>The automatic update nobody has read yet, or null.</summary>
    private static PackAutoUpdate? Open(AppliedSetupPackState state) => state.Auto is { Acknowledged: false } auto ? auto : null;

    /// <summary>The counts of <paramref name="earlier"/> and <paramref name="later"/> summed per command, in first-seen order.</summary>
    private static PackStepCount[] Merge(IReadOnlyList<PackStepCount> earlier, IReadOnlyList<PackStepCount> later)
    {
        var order = new List<string>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var count in earlier.Concat(later))
        {
            if (counts.TryAdd(count.Command, count.Count))
            {
                order.Add(count.Command);
            }
            else
            {
                counts[count.Command] += count.Count;
            }
        }

        return [.. order.Select(c => new PackStepCount(c, counts[c]))];
    }

    /// <summary>
    /// Adds the pack's steps as follow-up steps of the same plan: on <see cref="CountryPackApplied"/> every step for a
    /// record the company does not have yet, with <see cref="SetupPacks.StepCommandId"/>; on
    /// <see cref="CountryPackAdditionsApplied"/> only the steps the planner marks Auto, with
    /// <see cref="SetupPacks.AutoStepCommandId"/>, after checking the planner still holds what the event recorded.
    /// </summary>
    internal sealed class StepReactor : ISyncReactor<CountryPackApplied>, ISyncReactor<CountryPackAdditionsApplied>
    {
        public IEnumerable<Command> React(CountryPackApplied @event, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(@event);
            ArgumentNullException.ThrowIfNull(reads);
            var company = reads.Context.Company;
            var pack = Pack(@event.PackCode, @event.Version, reads);
            return pack.Steps
                .Where(step => !step.Exists(company, reads))
                .Select(step => step.Create(SetupPacks.StepCommandId(reads.Context.Tenant, company, pack.Code, pack.Version, step.Key)))
                .ToArray();
        }

        public IEnumerable<Command> React(CountryPackAdditionsApplied @event, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(@event);
            ArgumentNullException.ThrowIfNull(reads);
            var company = reads.Context.Company;
            var pack = Pack(@event.PackCode, @event.Version, reads);
            var plan = SetupPackPlanner.Plan(pack, company, reads);
            if (!plan.Where(p => !p.Auto).Select(p => p.Step.Key).SequenceEqual(@event.Held, StringComparer.Ordinal))
            {
                // The handler planned on the same state in the same plan, so this is a step guard that is not pure.
                throw new InvalidOperationException($"The planner no longer holds what countrypack.additions-applied of {pack.Code} {pack.Version} recorded; setup pack steps must be pure.");
            }

            return plan
                .Where(p => p.Auto)
                .Select(p => p.Step.Create(SetupPacks.AutoStepCommandId(reads.Context.Tenant, company, pack.Code, pack.Version, p.Step.Key)))
                .ToArray();
        }

        private static SetupPack Pack(string packCode, int version, IReadContext reads)
        {
            var pack = reads.Provide(SetupPacks.Content, new SetupPackRequest(packCode));
            if (pack is null || pack.Version != version)
            {
                // The handler read the same slot in the same plan, so this is a provider that is not pure.
                throw new InvalidOperationException($"Setup pack {packCode} version {version} is no longer supplied; setup pack providers must be pure.");
            }

            return pack;
        }
    }
}
