using System.Text.RegularExpressions;

namespace NewDay.Architecture.Tests;

/// <summary>
/// MF373 (docs/specs/manufacturing.md, A1, "The host"; #951): a background service reads how long it waits through <c>PassInterval</c>,
/// which bounds it, and into a field, so that a wrong value keeps the server from starting. The scan finds the other ways to read a time
/// from the configuration under <c>src/</c>: as a <c>TimeSpan</c>, by parsing one, by a key that names a time, and as a number parsed
/// straight from the configuration. It also finds a <c>PassInterval</c> that sets no field.
/// </summary>
public sealed partial class BackgroundWaitArchitectureTests
{
    /// <summary>The files with places that may do it in another way: how many, so that one more in the same file is found, and why.</summary>
    private static readonly Dictionary<string, (int Places, string Why)> Exceptions = new(StringComparer.Ordinal)
    {
        ["NewDay.Host/DatabaseStartCheck.cs"] = (1, "how long the start waits for the migrated database; no service waits for it"),
        ["NewDay.Host/PassInterval.cs"] = (2, "the bounds themselves"),
        ["NewDay.Host/ProjectionModes.cs"] = (1, "how long a command-line check stays after its answer"),
        ["NewDay.Modules.Finance/FinanceServer.cs"] = (3, "CountryPacks:CheckInterval, the one exception of MF373: a negative value or no time is logged"),
    };

    [Fact]
    public void MF373_a_background_service_reads_its_waits_through_PassInterval_and_when_it_is_made()
    {
        var found = Repo.ProductProjects.SelectMany(Repo.SourceFiles).Where(f => f.EndsWith(".cs", StringComparison.Ordinal))
            .ToDictionary(
                f => Path.GetRelativePath(Path.Combine(Repo.Root, "src"), f).Replace('\\', '/'),
                f => UnboundedOrLate().Matches(File.ReadAllText(f)).Select(m => m.Value).ToArray());

        var wrong = found.Keys.Union(Exceptions.Keys, StringComparer.Ordinal)
            .Select(f => new { File = f, Places = found.GetValueOrDefault(f, []), Expected = Exceptions.GetValueOrDefault(f).Places })
            .Where(f => f.Places.Length != f.Expected)
            .Select(f => $"{f.File}, {f.Expected} expected: {string.Join(" ", f.Places)}")
            .ToArray();
        Assert.True(
            wrong.Length == 0,
            "Set a field with PassInterval instead, or say in the list above why this is no wait of a background service:\n" + string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("var every = configuration?.GetValue<TimeSpan?>(PollKey) ?? Default;", true)]
    [InlineData("if (TimeSpan.TryParse(configuration[PollKey], CultureInfo.InvariantCulture, out var every))", true)]
    [InlineData("var seconds = configuration?.GetValue<int?>(Worker.TickSecondsKey) ?? 60;", true)]
    [InlineData("var every = TimeSpan.FromHours(configuration.GetValue(\"Work:EveryHours\", 24));", true)]
    [InlineData("if (configuration?[TickSecondsKey] is { } text && int.TryParse(text, out var seconds))", true)]
    [InlineData("var hours = double.Parse(services.GetRequiredService<IConfiguration>()[\"Work:EveryHours\"]!, CultureInfo.InvariantCulture);", true)]
    [InlineData("var every = int.Parse(configuration[\"Work:Every\"]!, CultureInfo.InvariantCulture);", true)]
    [InlineData("var every = PassInterval.Of(configuration, PollKey, Default);", true)]
    [InlineData("using var timer = new PeriodicTimer(PassInterval.OrOff(configuration, PassKey, Default));", true)]
    [InlineData("private readonly TimeSpan _poll = PassInterval.Of(services.GetService<IConfiguration>(), PollKey, Default);", false)]
    [InlineData("_tick = PassInterval.Of(services.GetService<IConfiguration>(), TickSecondsKey, 60, TimeSpan.FromSeconds(1));", false)]
    [InlineData("var attempts = configuration?.GetValue<int?>(MaxAttemptsKey) ?? 5;", false)]
    [InlineData("if (configuration[SmtpPortKey] is { Length: > 0 } text && int.TryParse(text, out var port))", false)]
    public void MF373_the_scan_finds_a_wait_without_bounds_and_one_that_is_read_late(string line, bool found) =>
        Assert.Equal(found, UnboundedOrLate().IsMatch(line));

    [GeneratedRegex(
        """
        Get(Value)?<TimeSpan\??>\(
        | TimeSpan\.(Try)?Parse(Exact)?\(
        | (GetValue(<\w+\??>)?\(\s* | onfiguration(>\(\))?\??\[) [\w.:"]*(Interval|Delay|Wait|Seconds|Minutes|Hours|Days)\w*
        | \b(int|long|double|decimal)\.(Try)?Parse\([\w.<>()?!]*onfiguration\b
        | (?<!\b_\w+\s*=\s*)PassInterval\.\w+\(
        """,
        RegexOptions.CultureInvariant | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex UnboundedOrLate();
}
