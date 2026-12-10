using System.Globalization;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.DemoData;

/// <summary>One run's fixed facts: options, Today, Start, the company and the id scopes (docs/specs/demo-data.md 2.1, 2.4).</summary>
internal sealed class DemoRun
{
    public DemoRun(DemoOptions options, DateOnly today)
    {
        Options = options;
        Today = today;
        Start = new DateOnly(today.Year, today.Month, 1).AddMonths(-options.Months);
        Company = new CompanyId(DemoIds.Company(options.CompanyName));
    }

    public DemoOptions Options { get; }

    public DateOnly Today { get; }

    public DateOnly Start { get; }

    public CompanyId Company { get; }

    public TenantId Tenant { get; } = new(DevTenant.TenantId);

    public long Seed => Options.Seed;

    public string Scenario => Options.Scenario;

    public bool Small => Options.Scale == DemoScale.Small;

    /// <summary>The id of <paramref name="key"/> in <paramref name="module"/> (e.g. <c>projects@1</c>).</summary>
    public Guid Id(string module, string key) =>
        DemoIds.For(new DemoIdScope(Options.Seed, Options.CompanyName, Options.Scenario, Today, module), key);

    /// <summary>The random stream <c>{module}/{name}</c> of this run (spec 2.3), e.g. <c>projects/people</c>.</summary>
    public DemoRandom Random(string module, string name) => DemoRandom.For(Options.Seed, $"{module}/{name}");

    /// <summary>The manifest of the first plan's source (2.6).</summary>
    public string Manifest => string.Create(
        CultureInfo.InvariantCulture,
        $"{Scenario}/setup?manifest&seed={Options.Seed}&today={Today:yyyy-MM-dd}&scale={(Small ? "small" : "standard")}&months={Options.Months}");

    /// <summary>The Europe/Tallinn local time on a day as an instant.</summary>
    public static DateTimeOffset Tallinn(DateOnly date, int hour, int minute = 0)
    {
        var local = date.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, TallinnZone.GetUtcOffset(local)).ToUniversalTime();
    }

    public static readonly TimeZoneInfo TallinnZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Tallinn");
}

/// <summary>A plan as the scenario decides it; the engine gives it ids, provenance, context and its instant.</summary>
/// <param name="Key">The plan key, unique in the run.</param>
/// <param name="Lane">The lane.</param>
/// <param name="Actor">The actor of every step.</param>
/// <param name="Activity">The activity of the demo source id, e.g. <c>bank</c>.</param>
/// <param name="Reason">The reason, from a template.</param>
/// <param name="Commands">The commands; their ids are replaced by demo ids.</param>
internal sealed record PlanDraft(string Key, string Lane, DemoActorRole Actor, string Activity, string Reason, IReadOnlyList<Command> Commands)
{
    /// <summary>The module that planned it, as <c>code@version</c>.</summary>
    public string Module { get; init; } = string.Empty;

    /// <summary>True for an add-on's plan: its commands keep the ids the module gave them (<see cref="DemoModuleContext.Id"/>).</summary>
    public bool KeepIds { get; init; }

    /// <summary>The planning module's own actor entries (commands the table of 1.4 does not list); null for none.</summary>
    public IReadOnlyDictionary<string, DemoActorRole>? Actors { get; init; }
}
