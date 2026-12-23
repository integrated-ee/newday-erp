using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NewDay.Host;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The exceptions of the pack update worker counted per tenant, company, pack and version, in memory
/// (docs/specs/auto-pack-updates.md section 6): at the third the worker records a refusal. A failure of the moment is not counted
/// (<see cref="SubscriberFailures.Passes"/>, #1061). A restart starts again.
/// </summary>
public sealed class PackUpdateFailures
{
    /// <summary>How many exceptions a version gets before the worker records <c>countrypack.additions-failed</c>.</summary>
    public const int Tries = 3;

    private readonly ConcurrentDictionary<(TenantId Tenant, CompanyId Company, string Pack, int Version), int> _counts = new();

    /// <summary>Counts one more exception and returns the count.</summary>
    internal int Add(TenantId tenant, CompanyId company, string pack, int version) =>
        _counts.AddOrUpdate((tenant, company, pack, version), 1, (_, n) => n + 1);

    /// <summary>Forgets the count of a version that is done.</summary>
    internal void Clear(TenantId tenant, CompanyId company, string pack, int version) =>
        _counts.TryRemove((tenant, company, pack, version), out _);
}

/// <summary>
/// One tick of the pack update worker for one tenant (docs/specs/auto-pack-updates.md sections 4 and 6): for every company
/// with an applied pack that is behind the installed version and whose automatic update of that version neither committed
/// nor was refused, it submits <c>countrypack.apply-additions</c> as an add-only plan of the system actor
/// <see cref="SetupPacks.UpdateActor"/>, with ids derived from tenant, company, pack and version only. A typed refusal is
/// recorded once with <c>countrypack.record-additions-refusal</c>; an exception is tried again on later ticks and recorded
/// at the third, not counting failures of the moment. The edge: it does I/O through the kernel and the state store and decides
/// nothing a handler decides.
/// </summary>
public sealed partial class PackUpdateRunner
{
    /// <summary>Applied pack streams read per page.</summary>
    private const int PageSize = 500;

    private readonly IKernel _kernel;
    private readonly IStateStore _states;
    private readonly ModuleCatalog _catalog;
    private readonly TimeProvider _time;
    private readonly PackUpdateFailures _failures;
    private readonly ILogger _logger;

    /// <summary>Creates the runner.</summary>
    /// <param name="kernel">The kernel the plans go to.</param>
    /// <param name="states">Committed state: the applied pack streams and the pack content.</param>
    /// <param name="catalog">The installed modules: the packs, their versions and dependencies.</param>
    /// <param name="time">The clock, for logging only.</param>
    /// <param name="failures">The exception counter, kept across ticks.</param>
    /// <param name="logger">The log; none when null.</param>
    public PackUpdateRunner(IKernel kernel, IStateStore states, ModuleCatalog catalog, TimeProvider time, PackUpdateFailures failures, ILogger? logger = null)
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _states = states ?? throw new ArgumentNullException(nameof(states));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _failures = failures ?? throw new ArgumentNullException(nameof(failures));
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// Runs every due pack of every company of <paramref name="tenant"/>: a company's packs in the catalog's dependency
    /// order, then by code. A failure in one company or pack does not stop the others; it is logged.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the tick.</param>
    public async Task RunAsync(TenantId tenant, CancellationToken cancellationToken = default)
    {
        var installed = _catalog.CountryPacks.Where(p => p.Version is not null).ToDictionary(p => p.Code, StringComparer.Ordinal);
        var order = DependencyOrder(installed);
        // An archived company gets nothing, not even a refusal record (spec company-archive CA41); after its unarchive
        // the next run brings it up to date.
        var companies = await AppliedAsync(tenant, cancellationToken).ConfigureAwait(false);
        foreach (var company in await CompanyArchive.LeaveArchivedOutAsync(_states, tenant, companies, c => c.Company, cancellationToken).ConfigureAwait(false))
        {
            foreach (var applied in company.Packs.OrderBy(p => order.GetValueOrDefault(p.PackCode, int.MaxValue)).ThenBy(p => p.PackCode, StringComparer.Ordinal))
            {
                if (!installed.TryGetValue(applied.PackCode, out var pack)
                    || pack.Version is not { } version
                    || applied.Version >= version
                    || applied.Auto?.Version >= version)
                {
                    continue;
                }

                try
                {
                    await UpdateAsync(tenant, company.Company, applied, version, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
                {
                    // Nothing was written; the version stays due for the next tick, up to the third exception that counts.
                    LogFailed(_logger, applied.PackCode, version, company.Company.Value, _time.GetUtcNow(), e);
                }
            }
        }
    }

    /// <summary>Submits the additions of one pack version and records a typed refusal; an exception is counted.</summary>
    private async Task UpdateAsync(TenantId tenant, CompanyId company, AppliedSetupPackState applied, int version, CancellationToken cancellationToken)
    {
        var code = applied.PackCode;
        var context = Context(tenant, company, code, applied.Version, version);
        var plan = new CommandPlan(Id(tenant, company, code, version, "plan"), [new ApplyCountryPackAdditions(Id(tenant, company, code, version, "command"), code)])
        {
            AddOnly = true,
        };

        ExecutionResult result;
        try
        {
            result = await _kernel.ExecuteAsync(context, plan, cancellationToken).ConfigureAwait(false);

            // kernel.locks-exhausted is of the moment (period-close decision 18): thrown, not recorded as the version's refusal.
            TransientResultException.ThrowIfTransient(result);
        }
        catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // A failure of the moment says nothing about the pack: the version stays due, and the next tick tries it (#1061).
            if (SubscriberFailures.Passes(e) || _failures.Add(tenant, company, code, version) < PackUpdateFailures.Tries)
            {
                throw;
            }

            // The third exception of this version in this process: record it, without its text (it may hold anything).
            LogFailed(_logger, code, version, company.Value, _time.GetUtcNow(), e);
            await RecordRefusalAsync(context, code, version, [new PackRefusalReason(FinanceErrors.SetupPackAdditionsFailed, null, null, null)], cancellationToken).ConfigureAwait(false);
            _failures.Clear(tenant, company, code, version);
            return;
        }

        _failures.Clear(tenant, company, code, version);
        if (result.Succeeded || Done(result))
        {
            // Committed now, earlier (a duplicate) or by another server, or a person applied the pack meanwhile.
            LogApplied(_logger, code, applied.Version, version, company.Value, result.Duplicate || !result.Succeeded);
            return;
        }

        var refused = result.Steps.LastOrDefault(s => s.Errors.Count > 0);
        var key = refused is null || refused.Command is ApplyCountryPackAdditions ? null : await StepKeyAsync(context, code, version, refused.Command.CommandId, cancellationToken).ConfigureAwait(false);
        var reasons = (refused?.Errors ?? result.Errors).Select(e => new PackRefusalReason(e.Code, e.Field, e.Rule, key)).ToArray();
        await RecordRefusalAsync(context, code, version, reasons, cancellationToken).ConfigureAwait(false);
    }

    private async Task RecordRefusalAsync(CommandContext context, string code, int version, IReadOnlyList<PackRefusalReason> reasons, CancellationToken cancellationToken)
    {
        var id = Id(context.Tenant, context.Company, code, version, "refused");
        var result = await _kernel.ExecuteAsync(context, CommandPlan.Of(new RecordCountryPackAdditionsRefusal(id, code, version, reasons)), cancellationToken).ConfigureAwait(false);
        if (result.Succeeded || Done(result))
        {
            // A refusal recorded after a person applied the version, or after the additions committed, is moot (ruling M6).
            LogRefused(_logger, code, version, context.Company.Value, string.Join(", ", reasons.Select(r => r.Code)), !result.Succeeded);
            return;
        }

        LogRefusalNotRecorded(_logger, code, version, context.Company.Value, string.Join(", ", result.Errors.Select(e => e.Code)));
    }

    /// <summary>True when the refusal says the version is done: applied by a person, or its additions already applied.</summary>
    private static bool Done(ExecutionResult result) =>
        result.Errors.Count > 0
        && result.Errors.All(e => e.Code is FinanceErrors.SetupPackAlreadyApplied or FinanceErrors.SetupPackAdditionsAlreadyApplied);

    /// <summary>
    /// The key of the pack step whose automatic command id is <paramref name="commandId"/>: a step of the pack, or the
    /// ledger and payment follow-ups; null when none matches.
    /// </summary>
    private async Task<string?> StepKeyAsync(CommandContext context, string code, int version, Guid commandId, CancellationToken cancellationToken)
    {
        var pack = await _catalog.ProvideAsync(SetupPacks.Content, new SetupPackRequest(code), context with { Provenance = null }, _states, cancellationToken).ConfigureAwait(false);
        return (pack?.Steps.Select(s => s.Key) ?? [])
            .Concat(["ledger-setup", "payment-setup"])
            .FirstOrDefault(key => SetupPacks.AutoStepCommandId(context.Tenant, context.Company, code, version, key) == commandId);
    }

    /// <summary>The worker's context: the system actor for nobody, the generated reason and the vouched country-pack source.</summary>
    private static CommandContext Context(TenantId tenant, CompanyId company, string code, int from, int version) =>
        new(
            tenant,
            company,
            SetupPacks.UpdateActor,
            Provenance: new Provenance(
                string.Create(CultureInfo.InvariantCulture, $"Country pack {code} {from} → {version}: automatic additions."),
                [new SourceReference("country-pack", string.Create(CultureInfo.InvariantCulture, $"{code}@{version}"))])
            {
                Vouched = true,
            });

    private static Guid Id(TenantId tenant, CompanyId company, string code, int version, string what) =>
        DerivedIds.For(tenant, "pack-additions", company.Value.ToString("D", CultureInfo.InvariantCulture), code, version.ToString(CultureInfo.InvariantCulture), what);

    /// <summary>Each installed pack's position: after the packs it depends on (transitively), ties by code.</summary>
    private static Dictionary<string, int> DependencyOrder(Dictionary<string, CountryPack> installed)
    {
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var code in installed.Keys.Order(StringComparer.Ordinal))
        {
            Visit(code);
        }

        return order;

        void Visit(string code)
        {
            if (order.ContainsKey(code) || !visiting.Add(code))
            {
                return; // done, or a dependency cycle (the catalog refuses those): keep the order found so far
            }

            if (installed.TryGetValue(code, out var pack))
            {
                foreach (var dependency in pack.DependsOn.Order(StringComparer.Ordinal))
                {
                    Visit(dependency);
                }
            }

            order[code] = order.Count;
        }
    }

    /// <summary>The applied packs of the tenant, grouped by company in key order.</summary>
    private async Task<IReadOnlyList<(CompanyId Company, IReadOnlyList<AppliedSetupPackState> Packs)>> AppliedAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var companies = new List<(CompanyId, IReadOnlyList<AppliedSetupPackState>)>();
        var current = (Company: (CompanyId?)null, Packs: new List<AppliedSetupPackState>());
        string? after = null;
        while (true)
        {
            var page = await _states.ListStatesAsync(tenant, FinanceStreams.SetupPackCategory, "", after, PageSize, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                // The key is {company}:{pack} (FinanceStreams.SetupPack).
                if (row.State is not AppliedSetupPackState state || !Guid.TryParse(row.Stream.Key.Split(':')[0], CultureInfo.InvariantCulture, out var id))
                {
                    continue;
                }

                var company = new CompanyId(id);
                if (current.Company != company)
                {
                    if (current.Company is { } done)
                    {
                        companies.Add((done, current.Packs));
                    }

                    current = (company, []);
                }

                current.Packs.Add(state);
            }

            if (page.Count < PageSize)
            {
                break;
            }

            after = page[^1].Stream.Key;
        }

        if (current.Company is { } last)
        {
            companies.Add((last, current.Packs));
        }

        return companies;
    }

    [LoggerMessage(EventId = 2601, Level = LogLevel.Information, Message = "Country packs: {Pack} {From} → {Version} additions applied for company {Company} (already done: {AlreadyDone})")]
    private static partial void LogApplied(ILogger logger, string pack, int from, int version, Guid company, bool alreadyDone);

    [LoggerMessage(EventId = 2602, Level = LogLevel.Warning, Message = "Country packs: the additions of {Pack} {Version} for company {Company} were refused ({Codes}); moot: {Moot}")]
    private static partial void LogRefused(ILogger logger, string pack, int version, Guid company, string codes, bool moot);

    [LoggerMessage(EventId = 2603, Level = LogLevel.Error, Message = "Country packs: the additions of {Pack} {Version} for company {Company} failed at {At}")]
    private static partial void LogFailed(ILogger logger, string pack, int version, Guid company, DateTimeOffset at, Exception exception);

    [LoggerMessage(EventId = 2604, Level = LogLevel.Error, Message = "Country packs: the refusal of {Pack} {Version} for company {Company} could not be recorded ({Codes})")]
    private static partial void LogRefusalNotRecorded(ILogger logger, string pack, int version, Guid company, string codes);
}
