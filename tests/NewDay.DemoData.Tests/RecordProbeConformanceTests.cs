using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.DemoData.Tests;

/// <summary>
/// #745 "keep observable behaviour identical" over every real record type: in each generated company (projects,
/// trading, manufacturing), for every record of every installed record type, and for spellings of its id a caller may
/// send (as linked, upper and lower case, a GUID-shaped id also in "N" format, URI-escaped, in the stream key form of
/// this company and of another, and an id that does not exist), the record registry's existence probe (<see cref="RecordReadDefinition.LocateAsync"/>) names
/// exactly the stream the full read's snapshot names, or null where the read finds nothing. The probe runs on a scope
/// with only the state store: read models, explain and committed reads throw, so a probe that runs the full read (or
/// any of its slots) fails here; a probe of a type that declares no Locate reads at most two single state rows (the
/// id's key form, raw or escaped) and scans nothing.
/// </summary>
internal static class RecordProbeConformance
{
    /// <summary>The most records checked per record type, first in key order.</summary>
    private const int PerType = 40;

    /// <summary>
    /// The most single state rows the default probe (no declared Locate) may read for one id: the id's stream key form
    /// may be the id itself or its escaped form (RecordLink.Of unescapes once), so up to two candidates; never a scan.
    /// </summary>
    private const int MaxKeyFormRows = 2;

    public static async Task CheckAsync(RecordedRun run, int minimumTypesFound)
    {
        Assert.Equal(DemoRunStatus.Complete, run.Report.Status);
        var kernel = run.Kernel;
        var catalog = kernel.Catalog;
        var tenant = run.Target.Tenant;
        var company = run.Audit.GroupBy(a => a.Company).OrderByDescending(g => g.Count()).First().Key;
        var otherCompany = new CompanyId(new Guid("0b0b0b0b-0000-4000-8000-00000000000b"));
        var oracle = new ReadScope(tenant, company, kernel, kernel, kernel.Explainer()) { Committed = kernel, Services = new CatalogServices(catalog) };
        var counting = new CountingStateStore(kernel);
        var probeScope = new ReadScope(tenant, company, counting, Throwing<IReadModelStore>(), Throwing<IExplainService>()) { Committed = Throwing<ICommittedReads>() };

        var mismatches = new List<(string Entity, string Text)>();
        var typesFound = new HashSet<string>(StringComparer.Ordinal);
        foreach (var record in catalog.RecordReads)
        {
            var rows = await kernel.ListStatesAsync(tenant, record.Category, company.Value.ToString("D") + ":", null, PerType, Demo.Ct);
            foreach (var row in rows)
            {
                var id = RecordLink.Of(row.Stream, catalog.RecordReads)!.Id;
                foreach (var asked in Spellings(id, company, otherCompany))
                {
                    RecordSnapshot? read;
                    try
                    {
                        read = await record.Read(oracle, asked, Demo.Ct);
                    }
#pragma warning disable CA1031 // A read that fails on an odd spelling has no answer to compare with; skip that spelling.
                    catch (Exception)
#pragma warning restore CA1031
                    {
                        continue;
                    }

                    counting.Reset();
                    StreamId? located;
                    try
                    {
                        located = await record.LocateAsync(probeScope, asked, Demo.Ct);
                    }
#pragma warning disable CA1031 // Any failure of the probe is a mismatch to report with the others.
                    catch (Exception e)
#pragma warning restore CA1031
                    {
                        mismatches.Add((record.Entity, $"{record.Entity}/{asked}: the probe threw {e.GetType().Name}: {e.Message}"));
                        continue;
                    }

                    if (read?.Stream != located)
                    {
                        mismatches.Add((record.Entity, $"{record.Entity}/{asked}: the read names {read?.Stream.ToString() ?? "nothing"}, the probe {located?.ToString() ?? "nothing"}"));
                    }
                    else if (record.Locate is null && (counting.GetCalls is < 1 or > MaxKeyFormRows || counting.CategoryRows != 0 || counting.IndexCalls != 0))
                    {
                        mismatches.Add((record.Entity, $"{record.Entity}/{asked}: a key-form probe must read one or two state rows (the id's key form, raw or escaped) and scan nothing; it read {counting.GetCalls} rows, {counting.CategoryRows} category rows, {counting.IndexCalls} index pages"));
                    }

                    if (located is not null)
                    {
                        typesFound.Add(record.Entity);
                    }
                }
            }
        }

        Assert.True(mismatches.Count == 0, $"{mismatches.Count} probe answers differ from the full read, by record type (count, then examples):\n" + string.Join("\n", mismatches
            .GroupBy(m => m.Entity, StringComparer.Ordinal)
            .Select(g => $"{g.Key} ({g.Count()}):\n    " + string.Join("\n    ", g.Select(m => m.Text).Take(3)))));
        Assert.True(typesFound.Count >= minimumTypesFound, $"Only {typesFound.Count} record types were located ({string.Join(", ", typesFound.Order(StringComparer.Ordinal))}); expected at least {minimumTypesFound}.");
    }

    /// <summary>The spellings of a record's id a caller may send.</summary>
    private static IEnumerable<string> Spellings(string id, CompanyId company, CompanyId other)
    {
        string[] all =
        [
            id,
            id.ToUpperInvariant(),
            id.ToLowerInvariant(),
            Uri.EscapeDataString(id),
            company.Value.ToString("D") + ":" + id,
            other.Value.ToString("D") + ":" + id,
            id + "-404",
        ];

        // Review M1: every GUID-shaped id is also asked in upper case (above) and in "N" format, whatever the type says
        // about GuidIds: a type that keys free-form ids as sent must not find them, one whose read parses GUIDs must.
        return (Guid.TryParse(id, out var guid) ? all.Append(guid.ToString("N")) : all).Distinct(StringComparer.Ordinal);
    }

    private static T Throwing<T>()
        where T : class => DispatchProxy.Create<T, ThrowingProxy>();

    /// <summary>The host's services as the read endpoints give them: the installed modules.</summary>
    private sealed class CatalogServices(ModuleCatalog catalog) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(ModuleCatalog) ? catalog : null;
    }
}

/// <summary>Any call fails: a probe must not use read models, explain or committed reads.</summary>
public class ThrowingProxy : DispatchProxy
{
    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        throw new InvalidOperationException($"An existence probe called {targetMethod?.DeclaringType?.Name}.{targetMethod?.Name}; it must read state rows only (#745).");
}

[Collection(SmallRunGroup.Name)]
public sealed class ProjectsRecordProbeConformanceTests(SmallRunFixture fixture)
{
    [Fact]
    public Task Every_record_of_the_projects_company_is_located_where_its_read_finds_it() =>
        RecordProbeConformance.CheckAsync(fixture.Run, minimumTypesFound: 30);
}

[Collection(TradingRunGroup.Name)]
public sealed class TradingRecordProbeConformanceTests(TradingRunFixture fixture)
{
    [Fact]
    public Task Every_record_of_the_trading_company_is_located_where_its_read_finds_it() =>
        RecordProbeConformance.CheckAsync(fixture.Run, minimumTypesFound: 25);
}

[Collection(ManufacturingRunGroup.Name)]
public sealed class ManufacturingRecordProbeConformanceTests(ManufacturingRunFixture fixture)
{
    [Fact]
    public Task Every_record_of_the_manufacturing_company_is_located_where_its_read_finds_it() =>
        RecordProbeConformance.CheckAsync(fixture.Run, minimumTypesFound: 25);
}
