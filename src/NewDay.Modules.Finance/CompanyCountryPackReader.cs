using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// A company's country and the country packs applied to it, for the System and modules page (spec
/// <c>docs/specs/system-modules.md</c> §4): the country from the company record, the applied packs from the
/// <see cref="AppliedSetupPackState"/> streams, in the order they were first applied. Reads only.
/// </summary>
public sealed class CompanyCountryPackReader : ICompanyCountryPacks
{
    /// <summary>More applied packs than any company has; a read past it is refused rather than cut short.</summary>
    private const int MaxPacks = 1000;

    /// <inheritdoc />
    public async Task<CompanyCountryPacks?> ReadAsync(ReadScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if ((await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.Company(scope.Company), cancellationToken).ConfigureAwait(false))?.State
            is not CompanyState company)
        {
            return null;
        }

        // In the order the packs were first applied: by the commit time of each pack stream's first change (its first
        // countrypack.applied), packs applied in one commit by their code, so the answer is the same on every read.
        var rows = await scope.AllStatesWithinCapAsync(FinanceStreams.SetupPackCategory, scope.CompanyPrefix, MaxPacks, cancellationToken).ConfigureAwait(false);
        var context = new CommandContext(scope.Tenant, scope.Company, new Actor("read", ActorKind.System));
        var histories = scope.Explain as IRecordHistory; // the kernel's explain service; without it, the packs stay in code order
        var committed = scope.Committed ?? scope.State as ICommittedReads ?? scope.ReadModels as ICommittedReads;
        var packs = new List<(DateTimeOffset FirstApplied, AppliedCountryPack Pack)>();
        foreach (var row in rows)
        {
            if (row.State is not AppliedSetupPackState state)
            {
                continue;
            }

            var first = DateTimeOffset.MaxValue;
            if (histories is not null
                && (await histories.GetHistoryAsync(context, new HistoryRequest(row.Stream), cancellationToken).ConfigureAwait(false)).Changes is [var change, ..])
            {
                first = change.At;
            }

            packs.Add((first, new AppliedCountryPack(state.PackCode, state.Version)
            {
                Auto = Map(state.Auto),
                HeldNow = committed is null ? null : await HeldNowAsync(committed, context, scope.Company, state, cancellationToken).ConfigureAwait(false),
            }));
        }

        var applied = packs
            .OrderBy(p => p.FirstApplied)
            .ThenBy(p => p.Pack.Code, StringComparer.Ordinal)
            .Select(p => p.Pack)
            .ToArray();
        return new CompanyCountryPacks(company.Country, applied);
    }

    /// <summary>
    /// The company's country and applied packs from stored state only: each pack's <see cref="AppliedCountryPack.Auto"/>,
    /// no <see cref="AppliedCountryPack.HeldNow"/> (the planner is not run) and no first-applied order (packs by code).
    /// For a cheap count, such as the home item of pack updates (spec auto-pack-updates section 7); the System modules
    /// page reads <see cref="ReadAsync"/>. Null when the company does not exist.
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<CompanyCountryPacks?> ReadStoredAsync(ReadScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if ((await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.Company(scope.Company), cancellationToken).ConfigureAwait(false))?.State
            is not CompanyState company)
        {
            return null;
        }

        var rows = await scope.AllStatesWithinCapAsync(FinanceStreams.SetupPackCategory, scope.CompanyPrefix, MaxPacks, cancellationToken).ConfigureAwait(false);
        var applied = rows
            .Select(r => r.State)
            .OfType<AppliedSetupPackState>()
            .OrderBy(p => p.PackCode, StringComparer.Ordinal)
            .Select(p => new AppliedCountryPack(p.PackCode, p.Version) { Auto = Map(p.Auto) })
            .ToArray();
        return new CompanyCountryPacks(company.Country, applied);
    }

    /// <summary>The kernel's view of the pack's automatic update (spec auto-pack-updates section 7).</summary>
    private static AppliedPackAutoUpdate? Map(PackAutoUpdate? auto) =>
        auto is null
            ? null
            : new AppliedPackAutoUpdate(
                auto.FromVersion,
                auto.Version,
                [.. auto.Added.Select(a => new PackAddition(a.Command, a.Count))],
                auto.Held,
                [.. auto.Refused.Select(r => new PackReason(r.Code, r.Field, r.Rule, r.StepKey))],
                auto.Acknowledged);

    /// <summary>
    /// How many missing steps of the installed version would wait for a person now: the planner run on the company's
    /// committed state (ruling minor 1), not the held keys stored with the last run. Null when the pack is not installed or
    /// is applied at or above the installed version.
    /// </summary>
    private static Task<int?> HeldNowAsync(ICommittedReads committed, CommandContext context, CompanyId company, AppliedSetupPackState state, CancellationToken cancellationToken) =>
        committed.ReadCommittedAsync<int?>(
            context,
            reads => reads.Provide(SetupPacks.Content, new SetupPackRequest(state.PackCode)) is { } pack
                     && pack.Code == state.PackCode
                     && pack.Version > state.Version
                ? SetupPackPlanner.Plan(pack, company, reads).Count(p => !p.Auto)
                : null,
            cancellationToken);
}
