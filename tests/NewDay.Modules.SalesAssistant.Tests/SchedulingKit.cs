using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>Allows every principal, as identity does for the schedule's saver (in process: no scopes, trusted).</summary>
public sealed class AllowingPrincipals : ISchedulePrincipals
{
    public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
        Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
}

/// <summary>
/// The kernel's read models, except that the status of <c>sales-assistant.activity</c> reports a fold error (SA56), or
/// a version other than the definition's.
/// </summary>
/// <param name="inner">The real store.</param>
/// <param name="error">The fold error to report, or null.</param>
/// <param name="versionOffset">Added to the reported version.</param>
public sealed class BrokenActivity(IReadModelStore inner, string? error = "fold failed at position 42", int versionOffset = 0) : IReadModelStore
{
    public Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
        where TRow : class => inner.GetAsync<TRow>(model, key, cancellationToken);

    public Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
        where TRow : class => inner.ListAsync<TRow>(model, after, limit, cancellationToken);

    public async Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default)
    {
        var status = await inner.StatusAsync(model, cancellationToken).ConfigureAwait(false);
        return model == SalesAssistantReadNames.Activity ? status with { Error = error, Version = status.Version + versionOffset } : status;
    }
}

/// <summary>SA55's schedule: "Follow-ups", daily 05:00 Europe/Tallinn (03:00 UTC in December), one step <c>follow-up.record</c>.</summary>
public static class FollowUpSchedule
{
    public const string Code = "follow-ups";

    public static readonly Recurrence Daily = new("0 5 * * *", SaKit.Zone);

    public static CreateSchedule Create() => new(
        SaKit.Id(),
        Code,
        "Follow-ups",
        [new ScheduledStep("follow-up.record", JsonElement.Parse("""{"asOf":"2026-12-13","signals":[],"source":"built-in"}"""))],
        Daily,
        Reason: "Daily follow-up list");

    /// <summary>The 05:00 Tallinn occurrence of <paramref name="day"/> in UTC.</summary>
    public static DateTimeOffset Occurrence(DateOnly day) => SaKit.Utc(day, 3);

    /// <summary>A runner over the world's kernel with the module's scheduled input reading <paramref name="readModels"/>.</summary>
    public static ScheduleRunner Runner(SaWorld w, IReadModelStore? readModels = null) =>
        new(w.Kernel, w.Kernel.Catalog, w.Kernel, w.Kernel, new AllowingPrincipals(), w.Clock, [new FollowUpRecordInput(request => w.Scope(request.OccurrenceDate, readModels: readModels))]);

    /// <summary>Saves the schedule (as Eva, on 12 Dec), then runs the occurrence of <paramref name="day"/>.</summary>
    public static ScheduleRunReport RunOnce(SaWorld w, DateOnly day, IReadModelStore? readModels = null)
    {
        if (w.State<ScheduleState>(Schedules.Record(SaKit.Company, Code)) is null)
        {
            var now = w.Clock.Now;
            w.Clock.Now = SaKit.Utc(day.AddDays(-1), 10);
            w.Run(Create(), SaKit.EvaCtx);
            w.Clock.Now = now;
        }

        w.Clock.Now = Occurrence(day).AddSeconds(30);
        return Assert.Single(Runner(w, readModels).RunDueAsync(SaKit.Tenant, SaKit.Ct).GetAwaiter().GetResult());
    }
}
