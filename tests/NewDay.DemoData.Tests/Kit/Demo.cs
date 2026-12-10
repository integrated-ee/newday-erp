using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The options and calendar facts of docs/specs/demo-data.md section 9: "the small run" is
/// <c>--scenario projects-company@2 --scale small --months 3 --seed 406 --today 2026-12-04 --company-name "Testimise Konsult OÜ"</c>
/// on <c>memory</c>, so Start is 1 Sep 2026.
/// </summary>
internal static class Demo
{
    public const string Scenario = "projects-company@2"; // #508: people@2, projects@2
    public const string CompanyName = "Testimise Konsult OÜ";
    public static readonly DateOnly Today = new(2026, 12, 4);
    public static readonly DateOnly Start = new(2026, 9, 1);

    /// <summary>The system date the tests run the generator under: later than every Today they use.</summary>
    public static readonly DateOnly SystemDate = new(2026, 12, 10);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static DemoOptions SmallRun(
        long seed = 406,
        string companyName = CompanyName,
        DateOnly? today = null,
        int parallel = 4,
        bool checkSimulate = false) => new()
        {
            Target = DemoTargetKind.Memory,
            Scenario = Scenario,
            Scale = DemoScale.Small,
            Months = 3,
            Seed = seed,
            Today = today ?? Today,
            CompanyName = companyName,
            Parallel = parallel,
            CheckSimulate = checkSimulate,
        };

    /// <summary>A system clock fixed at noon UTC of <paramref name="date"/>, in UTC.</summary>
    public static TimeProvider SystemClock(DateOnly date) => new FixedClock(new DateTimeOffset(date.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero));

    /// <summary>Runs <paramref name="options"/> on <paramref name="target"/> (a fresh one when null), recording every send.</summary>
    /// <param name="options">The options.</param>
    /// <param name="target">The target; null for a fresh in-memory database.</param>
    /// <param name="intercept">A fault or observer inside the recorder (it sees the plan the engine sent; the recorder keeps the engine's plan and the result).</param>
    /// <param name="systemDate">The system date; null for <see cref="SystemDate"/>.</param>
    /// <param name="cancellationToken">Passed to the engine.</param>
    /// <param name="permuteWave">Reorders each wave of plans before it is sent (DD11); null for the engine's order.</param>
    /// <param name="configure">Changes the settings further (catalog, environment variables).</param>
    public static async Task<RecordedRun> RunAsync(
        DemoOptions options,
        MemoryTarget? target = null,
        DemoPlanInterceptor? intercept = null,
        DateOnly? systemDate = null,
        CancellationToken? cancellationToken = null,
        Func<IReadOnlyList<DemoPlan>, IReadOnlyList<DemoPlan>>? permuteWave = null,
        Func<DemoRunSettings, DemoRunSettings>? configure = null)
    {
        target ??= new MemoryTarget();
        var settings = Settings(systemDate);
        if (permuteWave is not null)
        {
            settings = settings with { PermuteWave = permuteWave };
        }

        if (configure is not null)
        {
            settings = configure(settings);
        }

        var (report, sends) = await RecordAsync(options, target, settings, intercept, cancellationToken ?? Ct);
        return new RecordedRun(target, options, report, sends);
    }

    /// <summary>
    /// The settings every test run starts from: the system clock fixed at <paramref name="systemDate"/> (null for
    /// <see cref="SystemDate"/>), and no environment variable set, so a developer's own <c>NEWDAY_TOKEN</c> or
    /// <c>DOTNET_ENVIRONMENT</c> never leaks into a test.
    /// </summary>
    public static DemoRunSettings Settings(DateOnly? systemDate = null, IReadOnlyDictionary<string, string>? environment = null) => new()
    {
        SystemClock = SystemClock(systemDate ?? SystemDate),
        EnvironmentVariables = name => environment is not null && environment.TryGetValue(name, out var value) ? value : null,
    };

    /// <summary>Runs <paramref name="options"/> on any target with <paramref name="settings"/>, recording every send (simulations included).</summary>
    /// <param name="options">The options.</param>
    /// <param name="target">The target.</param>
    /// <param name="settings">The settings; their own interceptor, if any, is replaced by the recorder around <paramref name="intercept"/>.</param>
    /// <param name="intercept">A fault or observer inside the recorder.</param>
    /// <param name="cancellationToken">Passed to the engine.</param>
    public static async Task<(DemoRunReport Report, IReadOnlyList<Sent> Sends)> RecordAsync(
        DemoOptions options,
        DemoTarget target,
        DemoRunSettings settings,
        DemoPlanInterceptor? intercept = null,
        CancellationToken? cancellationToken = null)
    {
        var memory = target as MemoryTarget;
        var sends = new List<Sent>();
        var gate = new Lock();
        async Task<ExecutionResult> Record(DemoPlan plan, ExecutionMode mode, DemoPlanSender next, CancellationToken ct)
        {
            var before = mode == ExecutionMode.Simulate && memory is not null ? Counts.Of(memory.Kernel) : null;
            var result = intercept is null ? await next(plan, mode, ct) : await intercept(plan, mode, next, ct);
            var after = mode == ExecutionMode.Simulate && memory is not null ? Counts.Of(memory.Kernel) : null;
            lock (gate)
            {
                sends.Add(new Sent(sends.Count, plan, mode, result, before, after));
            }

            return result;
        }

        var report = await DemoGenerator.GenerateAsync(options, target, settings with { Intercept = Record }, cancellationToken ?? Ct);
        return (report, sends);
    }

    /// <summary>"The standard run" (spec 9): the default options with Today 4 Dec 2026, so Start is 1 Dec 2024.</summary>
    public static DemoOptions StandardRun(DemoTargetKind target, string? connectionString = null) => new()
    {
        Target = target,
        Today = Today,
        ConnectionString = connectionString,
    };

    /// <summary>The local time <paramref name="hour"/>:<paramref name="minute"/> on <paramref name="date"/> in Europe/Tallinn.</summary>
    public static DateTimeOffset Tallinn(DateOnly date, int hour, int minute = 0)
    {
        var local = date.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, TallinnZone.GetUtcOffset(local));
    }

    public static DateOnly TallinnDate(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, TallinnZone).DateTime);

    public static readonly TimeZoneInfo TallinnZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Tallinn");

    /// <summary>
    /// The Estonian public holidays of 2024–2027 (the official list: 1 Jan, 24 Feb, Good Friday, Easter Sunday, 1 May,
    /// Pentecost, 23 and 24 Jun, 20 Aug, 24–26 Dec), written out by hand so the tests do not use the pack's calendar.
    /// </summary>
    public static readonly IReadOnlySet<DateOnly> Holidays = new HashSet<DateOnly>
    {
        // 2024: Easter 31 Mar, Pentecost 19 May.
        new(2024, 1, 1), new(2024, 2, 24), new(2024, 3, 29), new(2024, 3, 31), new(2024, 5, 1), new(2024, 5, 19),
        new(2024, 6, 23), new(2024, 6, 24), new(2024, 8, 20), new(2024, 12, 24), new(2024, 12, 25), new(2024, 12, 26),

        // 2025: Easter 20 Apr, Pentecost 8 Jun.
        new(2025, 1, 1), new(2025, 2, 24), new(2025, 4, 18), new(2025, 4, 20), new(2025, 5, 1), new(2025, 6, 8),
        new(2025, 6, 23), new(2025, 6, 24), new(2025, 8, 20), new(2025, 12, 24), new(2025, 12, 25), new(2025, 12, 26),

        // 2026: Easter 5 Apr, Pentecost 24 May.
        new(2026, 1, 1), new(2026, 2, 24), new(2026, 4, 3), new(2026, 4, 5), new(2026, 5, 1), new(2026, 5, 24),
        new(2026, 6, 23), new(2026, 6, 24), new(2026, 8, 20), new(2026, 12, 24), new(2026, 12, 25), new(2026, 12, 26),

        // 2027: Easter 28 Mar, Pentecost 16 May. Needed for dates after Today, such as a December order's expected date.
        new(2027, 1, 1), new(2027, 2, 24), new(2027, 3, 26), new(2027, 3, 28), new(2027, 5, 1), new(2027, 5, 16),
        new(2027, 6, 23), new(2027, 6, 24), new(2027, 8, 20), new(2027, 12, 24), new(2027, 12, 25), new(2027, 12, 26),
    };

    /// <summary>The last day <see cref="Holidays"/> covers; working-day counts past it would be wrong.</summary>
    public static readonly DateOnly HolidaysCoverTo = new(2027, 12, 31);

    public static bool IsWorkingDay(DateOnly day)
    {
        if (day.Year < 2024 || day > HolidaysCoverTo)
        {
            throw new ArgumentOutOfRangeException(nameof(day), day, "Demo.Holidays covers 2024–2027 only; add the year's holidays.");
        }

        return day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !Holidays.Contains(day);
    }

    public static IEnumerable<DateOnly> WorkingDays(DateOnly from, DateOnly to)
    {
        for (var d = from; d <= to; d = d.AddDays(1))
        {
            if (IsWorkingDay(d))
            {
                yield return d;
            }
        }
    }

    public static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string ContractName(object contract) => ContractNameAttribute.Of(contract.GetType())
        ?? throw new InvalidOperationException($"{contract.GetType().Name} has no contract name.");

    /// <summary>A command or event as its contract JSON (camelCase), for reading members by their contract names.</summary>
    public static JsonElement Json(object value) => JsonDocument.Parse(KernelJson.Serialize(value)).RootElement.Clone();

    public static string Canonical(object? value) => KernelJson.Canonical(value);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}

/// <summary>Kernel sizes before and after a send, to prove a simulation wrote nothing.</summary>
internal sealed record Counts(int Log, int Journal, int Audit, int RecordVersions)
{
    public static Counts Of(NewDay.Kernel.Testing.InMemoryKernel kernel) =>
        new(kernel.Log.Count, kernel.Journal.Count, kernel.Audit.Count, kernel.RecordVersions.Count);
}

/// <summary>One send of the engine to the target, in the order the recorder saw it.</summary>
internal sealed record Sent(int Index, DemoPlan Plan, ExecutionMode Mode, ExecutionResult Result, Counts? Before, Counts? After);
