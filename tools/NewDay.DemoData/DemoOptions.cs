using System.Globalization;
using NewDay.Kernel;

namespace NewDay.DemoData;

/// <summary>Where the plans go (docs/specs/demo-data.md 1.2).</summary>
public enum DemoTargetKind
{
    /// <summary>Embedded host on the local database (D1 part 2).</summary>
    Local,

    /// <summary><c>POST {api}/plans</c> with tokens (D1 part 2).</summary>
    Api,

    /// <summary>The in-memory kernel of <c>NewDay.Kernel.Testing</c>; writes nothing anywhere.</summary>
    Memory,
}

/// <summary>The scale preset (docs/specs/demo-data.md 3.4).</summary>
public enum DemoScale
{
    /// <summary>The CI scale.</summary>
    Small,

    /// <summary>The full 40-person company.</summary>
    Standard,
}

/// <summary>The command-line verb (docs/specs/demo-data.md 8).</summary>
public enum DemoVerb
{
    /// <summary>Generate (and then verify).</summary>
    Generate,

    /// <summary>Verify only.</summary>
    Verify,

    /// <summary>List the scenarios.</summary>
    Scenarios,
}

/// <summary>
/// The run's options (docs/specs/demo-data.md 8). Defaults are the spec's. Tokens are never options: they come only
/// from the environment.
/// </summary>
public sealed record DemoOptions
{
    /// <summary><c>--target</c>; required.</summary>
    public required DemoTargetKind Target { get; init; }

    /// <summary><c>--scenario</c>, as <c>code@version</c>.</summary>
    public string Scenario { get; init; } = "projects-company@2";

    /// <summary><c>--seed</c>.</summary>
    public long Seed { get; init; } = 1;

    private readonly string? _companyName;

    /// <summary>
    /// <c>--company-name</c>: 1–100 characters, no control characters. Unless set, the scenario's default company (section
    /// 8, DD97): <c>Tähesaju Kontorikaup OÜ</c> for <c>trading-company</c>, else <c>Põhjatäht Konsultatsioonid OÜ</c>.
    /// </summary>
    public string CompanyName
    {
        get => _companyName ?? DemoCatalog.DefaultCompanyName(Scenario);
        init => _companyName = value;
    }

    /// <summary><c>--today</c>; null for the system date (<see cref="DemoRunSettings.SystemClock"/>).</summary>
    public DateOnly? Today { get; init; }

    /// <summary><c>--months</c>, 3–120.</summary>
    public int Months { get; init; } = 24;

    /// <summary><c>--scale</c>.</summary>
    public DemoScale Scale { get; init; } = DemoScale.Standard;

    /// <summary><c>--parallel</c>, 1–16: how many lanes execute at once. Never changes what is generated.</summary>
    public int Parallel { get; init; } = 4;

    /// <summary><c>--modules</c>: add-on modules as <c>code@version</c>.</summary>
    public IReadOnlyList<string> Modules { get; init; } = [];

    /// <summary><c>--connection-string</c> (local).</summary>
    public string? ConnectionString { get; init; }

    /// <summary><c>--url</c> (api).</summary>
    public Uri? Url { get; init; }

    /// <summary><c>--check-simulate</c>: simulate each plan before executing it and compare.</summary>
    public bool CheckSimulate { get; init; }

    /// <summary><c>--report</c>: where to write the run report (<see cref="DemoRunReport.ToJson"/>).</summary>
    public string? ReportPath { get; init; }
}

/// <summary>The outcome of parsing a command line: a verb and options, or a typed error.</summary>
/// <param name="Verb">The verb; null when <paramref name="Error"/> is set.</param>
/// <param name="Options">The options; null when <paramref name="Error"/> is set.</param>
/// <param name="Error">
/// The first error: <c>demo.option-required</c>, <c>demo.invalid-option</c> (rules <c>date</c>, <c>integer</c>,
/// <c>one-of</c>, <c>range</c>, <c>absolute-url</c>, <c>plain-text</c>), <c>demo.unknown-option</c>,
/// <c>demo.duplicate-option</c>; the field is the option as written, e.g. <c>--company-name</c>.
/// </param>
public sealed record DemoParsed(DemoVerb? Verb, DemoOptions? Options, TypedError? Error);

/// <summary>The command line (docs/specs/demo-data.md 8): a small hand-written parser.</summary>
public static class DemoCommandLine
{
    /// <summary>Parses <c>verb [options]</c>.</summary>
    /// <param name="args">The arguments after <c>--</c>.</param>
    public static DemoParsed Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0)
        {
            return Fail(DemoErrors.Required("verb", "Name a verb: generate, verify or scenarios."));
        }

        DemoVerb? verb = args[0] switch
        {
            "generate" => DemoVerb.Generate,
            "verify" => DemoVerb.Verify,
            "scenarios" => DemoVerb.Scenarios,
            _ => null,
        };
        if (verb is null)
        {
            return Fail(DemoErrors.Invalid("verb", "one-of", "The verb is generate, verify or scenarios."));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        DemoTargetKind? target = null;
        var options = new DemoOptions { Target = DemoTargetKind.Memory };
        for (var i = 1; i < args.Count; i++)
        {
            var name = args[i];
            if (!Known.Contains(name))
            {
                return Fail(new TypedError("demo.unknown-option", $"Unknown option {name}. Tokens come only from the environment.", name, "known-option"));
            }

            if (!seen.Add(name))
            {
                return Fail(new TypedError("demo.duplicate-option", $"The option {name} is given twice.", name, "once"));
            }

            if (name == "--check-simulate")
            {
                options = options with { CheckSimulate = true };
                continue;
            }

            if (i + 1 >= args.Count)
            {
                return Fail(DemoErrors.Required(name, $"The option {name} needs a value."));
            }

            var value = args[++i];
            switch (name)
            {
                case "--target":
                    target = value switch
                    {
                        "local" => DemoTargetKind.Local,
                        "api" => DemoTargetKind.Api,
                        "memory" => DemoTargetKind.Memory,
                        _ => null,
                    };
                    if (target is null)
                    {
                        return Fail(DemoErrors.Invalid(name, "one-of", "The target is local, api or memory."));
                    }

                    break;
                case "--scenario":
                    options = options with { Scenario = value.Contains('@', StringComparison.Ordinal) ? value : DemoCatalog.Default.Latest(value) };
                    break;
                case "--seed":
                    if (!long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seed))
                    {
                        return Fail(DemoErrors.Invalid(name, "integer", "The seed is a whole number."));
                    }

                    options = options with { Seed = seed };
                    break;
                case "--company-name":
                    options = options with { CompanyName = value };
                    break;
                case "--today":
                    if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var today))
                    {
                        return Fail(DemoErrors.Invalid(name, "date", "Today is a date as yyyy-MM-dd."));
                    }

                    options = options with { Today = today };
                    break;
                case "--months":
                    if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var months))
                    {
                        return Fail(DemoErrors.Invalid(name, "integer", "The months are a whole number."));
                    }

                    options = options with { Months = months };
                    break;
                case "--scale":
                    DemoScale? scale = value switch { "small" => DemoScale.Small, "standard" => DemoScale.Standard, _ => null };
                    if (scale is null)
                    {
                        return Fail(DemoErrors.Invalid(name, "one-of", "The scale is small or standard."));
                    }

                    options = options with { Scale = scale.Value };
                    break;
                case "--parallel":
                    if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parallel))
                    {
                        return Fail(DemoErrors.Invalid(name, "integer", "The parallelism is a whole number."));
                    }

                    options = options with { Parallel = parallel };
                    break;
                case "--modules":
                    options = options with { Modules = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) };
                    break;
                case "--connection-string":
                    options = options with { ConnectionString = value };
                    break;
                case "--url":
                    if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
                    {
                        return Fail(DemoErrors.Invalid(name, "absolute-url", "The URL is an absolute http or https address."));
                    }

                    options = options with { Url = url };
                    break;
                case "--report":
                    options = options with { ReportPath = value };
                    break;
                default:
                    return Fail(new TypedError("demo.unknown-option", $"Unknown option {name}.", name, "known-option"));
            }
        }

        if (target is null)
        {
            return Fail(DemoErrors.Required("--target", "Name the target: --target local, api or memory."));
        }

        // Without --company-name the company is the scenario's default (section 8, DD97; DemoOptions.CompanyName).
        options = options with { Target = target.Value };

        if (verb == DemoVerb.Verify && options.Target == DemoTargetKind.Memory)
        {
            return Fail(DemoErrors.Invalid("--target", "memory-needs-generate", "A fresh in-memory kernel holds nothing to verify; run generate --target memory, which verifies at the end."));
        }

        return DemoErrors.Validate(options) is { } error ? Fail(error) : new DemoParsed(verb, options, null);
    }

    /// <summary>Runs the tool; returns the process exit code (0 on success).</summary>
    /// <param name="args">The arguments.</param>
    public static async Task<int> MainAsync(string[] args)
    {
        var parsed = Parse(args);
        if (parsed.Error is { } error)
        {
            await Console.Error.WriteLineAsync($"{error.Code} {error.Field}: {error.Message}").ConfigureAwait(false);
            return 2;
        }

        var options = parsed.Options!;
        if (parsed.Verb == DemoVerb.Scenarios)
        {
            foreach (var scenario in DemoCatalog.Default.Scenarios)
            {
                Console.WriteLine($"{DemoCatalog.Name(scenario.Code, scenario.Version)}: {string.Join(", ", scenario.Modules)} (scales: small, standard)");
            }

            return 0;
        }

        if (options.Target == DemoTargetKind.Api)
        {
            await Console.Error.WriteLineAsync("demo.target-unavailable: the api target comes later in D1 part 2; use --target memory or local.").ConfigureAwait(false);
            return 2;
        }

        if (options.Target == DemoTargetKind.Local && parsed.Verb == DemoVerb.Verify)
        {
            await Console.Error.WriteLineAsync("demo.target-unavailable: verify on local comes later in D1 part 2.").ConfigureAwait(false);
            return 2;
        }

        var connectionString = options.ConnectionString ?? Environment.GetEnvironmentVariable("NEWDAY_CONNECTION_STRING");
        if (options.Target == DemoTargetKind.Local && string.IsNullOrWhiteSpace(connectionString))
        {
            await Console.Error.WriteLineAsync("demo.option-required --connection-string: give the local database's connection string, or set NEWDAY_CONNECTION_STRING.").ConfigureAwait(false);
            return 2;
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        await using var local = options.Target == DemoTargetKind.Local ? new LocalTarget(connectionString!) : null;
        DemoTarget target = local is not null ? local : new MemoryTarget();
        if (parsed.Verb == DemoVerb.Verify)
        {
            var verified = await DemoGenerator.VerifyAsync(options, target, null, cancel.Token).ConfigureAwait(false);
            foreach (var check in verified.Checks)
            {
                Console.WriteLine($"{check.Id}: {check.Status} {string.Join("; ", check.Findings)}");
            }

            return verified.Passed ? 0 : 1;
        }

        var report = await DemoGenerator.GenerateAsync(options, target, null, cancel.Token).ConfigureAwait(false);
        if (options.ReportPath is { } path)
        {
            await File.WriteAllTextAsync(path, report.ToJson(), cancel.Token).ConfigureAwait(false);
        }

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{report.Status}: {report.PlansSent} plans, {report.Steps} steps in {report.Timings?.Total.TotalSeconds:0.0} s"));
        if (report.Error is { } failure)
        {
            Console.WriteLine(KernelJson.Canonical(failure));
        }

        foreach (var check in report.Verification?.Checks ?? [])
        {
            Console.WriteLine($"{check.Id}: {check.Status} {string.Join("; ", check.Findings)}");
        }

        if (report.Timings is { } timings)
        {
            WriteTimings(timings);
        }

        // A failed check fails the run on every target, V5 on local included (#581). A local run that has no verification
        // (none was read back) is judged by its status alone.
        return report.Status == DemoRunStatus.Complete && (report.Verification?.Passed ?? options.Target == DemoTargetKind.Local) ? 0 : 1;
    }

    private static void WriteTimings(DemoTimings timings)
    {
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {timings.PlansPerSecond:0.0} plans/s, {timings.StepsPerSecond:0.0} steps/s"));
        foreach (var stage in timings.Stages)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  stage {stage.Name}: {stage.Elapsed.TotalSeconds:0.00} s"));
        }

        foreach (var lane in timings.Lanes)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  lane {lane.Name}: {lane.Elapsed.TotalSeconds:0.00} s"));
        }

        foreach (var plan in timings.SlowestPlans)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  slow plan {plan.PlanKey}: {plan.Elapsed.TotalMilliseconds:0} ms"));
        }
    }

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "--scenario", "--target", "--seed", "--company-name", "--today", "--months", "--scale", "--parallel", "--modules",
        "--connection-string", "--url", "--check-simulate", "--report",
    };

    private static DemoParsed Fail(TypedError error) => new(null, null, error);
}

/// <summary>The engine's typed errors (docs/specs/demo-data.md 14).</summary>
internal static class DemoErrors
{
    public static TypedError Required(string field, string message) => new("demo.option-required", message, field, "required");

    public static TypedError Invalid(string field, string rule, string message) => new("demo.invalid-option", message, field, rule);

    /// <summary>The checks of section 8 that hold however the options were made (command line or code).</summary>
    /// <param name="options">The options.</param>
    /// <param name="catalog">The scenarios the run may use; null for <see cref="DemoCatalog.Default"/>.</param>
    public static TypedError? Validate(DemoOptions options, DemoCatalog? catalog = null)
    {
        var name = options.CompanyName ?? string.Empty;
        if (name.Length is 0 or > 100 || name.Any(char.IsControl) || string.IsNullOrWhiteSpace(name))
        {
            return Invalid("--company-name", "plain-text", "The company name is 1–100 characters without control characters.");
        }

        if (options.Months is < 3 or > 120)
        {
            return Invalid("--months", "range", "The months are 3–120.");
        }

        if (options.Parallel is < 1 or > 16)
        {
            return Invalid("--parallel", "range", "The parallelism is 1–16.");
        }

        catalog ??= DemoCatalog.Default;
        if (catalog.FindScenario(options.Scenario) is null)
        {
            return Invalid("--scenario", "one-of", $"The scenarios are {string.Join(", ", catalog.Scenarios.Select(s => DemoCatalog.Name(s.Code, s.Version)))}.");
        }

        return null;
    }
}
