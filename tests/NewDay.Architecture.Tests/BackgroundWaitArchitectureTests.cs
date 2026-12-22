using System.Text.RegularExpressions;

namespace NewDay.Architecture.Tests;

/// <summary>
/// MF373 (docs/specs/manufacturing.md, A1, "The host"; #951): a background service reads how long it waits through <c>PassInterval</c>,
/// which bounds it, and into a field, so that a wrong value keeps the server from starting. The scan finds the other ways to read a time
/// from the configuration under <c>src/</c> (as a <c>TimeSpan</c>, by parsing one, or as a number whose key names a time) and a
/// <c>PassInterval</c> that sets no field.
/// </summary>
public sealed partial class BackgroundWaitArchitectureTests
{
    /// <summary>The files that may read a time in another way.</summary>
    private static readonly Dictionary<string, string> Exceptions = new(StringComparer.Ordinal)
    {
        ["NewDay.Host/DatabaseStartCheck.cs"] = "how long the start waits for the migrated database; no service waits for it",
        ["NewDay.Host/PassInterval.cs"] = "the bounds themselves",
        ["NewDay.Host/ProjectionModes.cs"] = "how long a command-line check stays after its answer",
        ["NewDay.Modules.Finance/FinanceServer.cs"] = "a value that is negative or no time does not stop the server (M6 of PackUpdateHostTests)",
    };

    [Fact]
    public void MF373_a_background_service_reads_its_waits_through_PassInterval_and_when_it_is_made()
    {
        var found = Repo.ProductProjects.SelectMany(Repo.SourceFiles).Where(f => f.EndsWith(".cs", StringComparison.Ordinal))
            .SelectMany(f => UnboundedOrLate().Matches(File.ReadAllText(f))
                .Select(m => (File: Path.GetRelativePath(Path.Combine(Repo.Root, "src"), f).Replace('\\', '/'), Read: m.Value)))
            .ToArray();

        var others = found.Where(r => !Exceptions.ContainsKey(r.File)).Select(r => $"{r.File}: {r.Read}").ToArray();
        Assert.True(others.Length == 0, "Set a field with PassInterval instead, or say in the list above why this is no wait of a background service: " + string.Join(", ", others));
        Assert.Equal(Exceptions.Keys.Order(StringComparer.Ordinal), found.Select(r => r.File).Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("var every = configuration?.GetValue<TimeSpan?>(PollKey) ?? Default;", true)]
    [InlineData("if (TimeSpan.TryParse(configuration[PollKey], CultureInfo.InvariantCulture, out var every))", true)]
    [InlineData("var seconds = configuration?.GetValue<int?>(Worker.TickSecondsKey) ?? 60;", true)]
    [InlineData("var every = TimeSpan.FromHours(configuration.GetValue(\"Work:EveryHours\", 24));", true)]
    [InlineData("var every = PassInterval.Of(configuration, PollKey, Default);", true)]
    [InlineData("using var timer = new PeriodicTimer(PassInterval.OrOff(configuration, PassKey, Default));", true)]
    [InlineData("private readonly TimeSpan _poll = PassInterval.Of(services.GetService<IConfiguration>(), PollKey, Default);", false)]
    [InlineData("_tick = PassInterval.Of(services.GetService<IConfiguration>(), TickSecondsKey, 60, TimeSpan.FromSeconds(1));", false)]
    [InlineData("var attempts = configuration?.GetValue<int?>(MaxAttemptsKey) ?? 5;", false)]
    public void MF373_the_scan_finds_a_wait_without_bounds_and_one_that_is_read_late(string line, bool found) =>
        Assert.Equal(found, UnboundedOrLate().IsMatch(line));

    [GeneratedRegex("""Get(Value)?<TimeSpan\??>\(|TimeSpan\.(Try)?Parse(Exact)?\(|GetValue(<\w+\??>)?\(\s*[\w.:"]*(Interval|Delay|Wait|Seconds|Minutes|Hours|Days)\w*|(?<!\b_\w+\s*=\s*)PassInterval\.\w+\(""", RegexOptions.CultureInvariant)]
    private static partial Regex UnboundedOrLate();
}
