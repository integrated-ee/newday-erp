using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Docker.DotNet.Models;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;

namespace NewDay.Conformance.EE.Tests;

/// <summary>One message of Arelle's log.</summary>
/// <param name="Code">The message code, e.g. <c>xbrl.5.2.5.2:calcInconsistency</c>.</param>
/// <param name="Level">The level, e.g. <c>info</c>, <c>error</c>, <c>inconsistency</c>.</param>
/// <param name="Text">The text.</param>
/// <param name="Concept">The element the message is about, e.g. <c>et-gaap:Assets</c>, when the message names one.</param>
public sealed record ArelleMessage(string Code, string Level, string Text, string? Concept);

/// <summary>What Arelle said about a file.</summary>
/// <param name="Messages">Every message.</param>
/// <param name="Output">What the process wrote, for a failing test.</param>
public sealed record ArelleReport(IReadOnlyList<ArelleMessage> Messages, string Output)
{
    /// <summary>Everything that is not information: errors, warnings and calculation inconsistencies.</summary>
    public IReadOnlyList<ArelleMessage> Findings { get; } = [.. Messages.Where(m => !string.Equals(m.Level, "info", StringComparison.OrdinalIgnoreCase))];

    public override string ToString() => string.Join(Environment.NewLine, Messages.Select(m => $"{m.Level} [{m.Code}] {m.Text}")) + Environment.NewLine + Output;
}

/// <summary>
/// Arelle (pinned in <c>Arelle/requirements.txt</c>) in a container without a network, with the committed et-gaap 2026
/// package laid out in Arelle's web cache under the address it is published at, so the schema reference of a file resolves
/// to it and there is one copy of the core schema (docs/specs/annual-report.md E7). Starting it throws, so every test
/// fails, when the package is missing or is not the pinned one, or Docker is not running. It never skips.
/// </summary>
public sealed class ArelleValidator : IAsyncLifetime
{
    private const string Taxonomy = "http://xbrl.eesti.ee/taxonomy/et-gaap_2026-01-01/";

    private const string CacheFolder = "/arelle-config/arelle/cache/http/xbrl.eesti.ee/taxonomy/et-gaap_2026-01-01/";

    private const uint ArelleUser = 1000;

    /// <summary>Linux's <c>IFF_UP</c>, the lowest bit of an interface's flags.</summary>
    private const int InterfaceUp = 1;

    /// <summary>
    /// The calculation and definition linkbases of the balance sheet (role 201012) and income statement scheme 1 (role
    /// 301011). From the schema reference alone Arelle loads no linkbase and checks no calculation (E7).
    /// </summary>
    private static readonly string[] Linkbases =
    [
        Taxonomy + "et-gaap_2026-01-01/role-201000/cal_StatementOfFinancialPosition_role-201012.xml",
        Taxonomy + "et-gaap_2026-01-01/role-201000/def_StatementOfFinancialPosition_role-201012.xml",
        Taxonomy + "et-gaap_2026-01-01/role-301000/cal_IncomeStatementScheme1_role-301011.xml",
        Taxonomy + "et-gaap_2026-01-01/role-301000/def_IncomeStatementScheme1_role-301011.xml",
    ];

    private IContainer? _container;

    public async ValueTask InitializeAsync()
    {
        var folder = Directory.CreateTempSubdirectory("newday-et-gaap-").FullName;
        try
        {
            EtGaapPackage.Unpack(EtGaapPackage.CommittedPath, folder);
            var arelle = Path.Combine(EtGaapPackage.ProjectFolder, "Arelle");
            // The tag names the Dockerfile and the pins, so a changed pin builds a new image and an unchanged one needs no
            // network after the first build.
            var pins = SHA256.HashData([.. await File.ReadAllBytesAsync(Path.Combine(arelle, "Dockerfile")), .. await File.ReadAllBytesAsync(Path.Combine(arelle, "requirements.txt"))]);
            var image = new ImageFromDockerfileBuilder()
                .WithDockerfileDirectory(arelle)
                .WithName("newday-arelle-conformance:" + Convert.ToHexStringLower(pins)[..12])
                .WithImageBuildPolicy(PullPolicy.Missing)
                .WithDeleteIfExists(false)
                .WithCleanUp(false)
                .Build();
            await image.CreateAsync();

            _container = new ContainerBuilder(image)
                .WithImagePullPolicy(PullPolicy.Never)
                .WithCreateParameterModifier(p => (p.HostConfig ??= new HostConfig()).NetworkMode = "none")
                .Build();
            await _container.StartAsync();
            await _container.CopyAsync(new DirectoryInfo(folder), CacheFolder, ArelleUser, ArelleUser);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// The network interfaces of the container that are up. Docker Desktop's VM gives every container, also one without
    /// a network, tunnel devices that are down (<c>tunl0</c>, <c>gre0</c>, ...); they carry no traffic.
    /// </summary>
    public async Task<string[]> NetworkInterfacesAsync(CancellationToken cancellationToken) =>
        [.. (await ExecAsync(["sh", "-c", "grep -H . /sys/class/net/*/flags"], cancellationToken))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(':')) // /sys/class/net/lo/flags:0x9
            .Where(parts => (Convert.ToInt32(parts[1], 16) & InterfaceUp) != 0)
            .Select(parts => parts[0].Split('/')[^2])];

    /// <summary>
    /// Validates an instance: XBRL 2.1, Dimensions 1.0 and the calculation linkbases (<c>--calc c10</c>). Throws when
    /// Arelle did not load the file and the linkbases, or reported nothing without having validated, so "no findings"
    /// always means the file was checked.
    /// </summary>
    public async Task<ArelleReport> ValidateAsync(string instance, CancellationToken cancellationToken)
    {
        var name = "/work/" + Guid.NewGuid().ToString("N");
        await _container!.CopyAsync(new UTF8Encoding(false).GetBytes(instance), name + ".xbrl", ArelleUser, ArelleUser, ct: cancellationToken);
        var output = await ExecAsync(
            [
                "arelleCmdLine",
                "--internetConnectivity", "offline",
                "--xdgConfigHome", "/arelle-config",
                "--file", name + ".xbrl",
                "--import", string.Join('|', Linkbases),
                "--validate",
                "--calc", "c10",
                "--logFile", name + ".xml",
            ],
            cancellationToken);
        var log = XDocument.Parse(await ExecAsync(["cat", name + ".xml"], cancellationToken));
        var report = new ArelleReport(
            [
                .. log.Root!.Elements("entry").Select(e => new ArelleMessage(
                    (string?)e.Attribute("code") ?? "",
                    (string?)e.Attribute("level") ?? "",
                    ((string?)e.Element("message") ?? "").Trim(),
                    (string?)e.Element("message")?.Attribute("concept"))),
            ],
            output);
        // Arelle does not validate a file it could not load without errors; those errors are the findings then.
        int Said(string step) => report.Messages.Count(m => m.Level == "info" && m.Text.StartsWith($"[info] {step} in ", StringComparison.Ordinal));
        if (Said("loaded") != 1 || Said("import") != Linkbases.Length || (Said("validated") != 1 && report.Findings.Count == 0))
        {
            throw new InvalidOperationException($"Arelle did not say that it loaded the file and the linkbases and validated them:{Environment.NewLine}{report}");
        }

        return report;
    }

    private async Task<string> ExecAsync(string[] command, CancellationToken cancellationToken)
    {
        var result = await _container!.ExecAsync(command, cancellationToken);
        return result.ExitCode == 0
            ? result.Stdout
            : throw new InvalidOperationException($"{command[0]} ended with {result.ExitCode}:{Environment.NewLine}{result.Stdout}{Environment.NewLine}{result.Stderr}");
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
