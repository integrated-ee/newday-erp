using NewDay.Host.Identity;
using NewDay.Kernel.Testing;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The small run on <c>local</c> (docs/specs/demo-data.md 9), with <c>--parallel 8</c>, on a dev database the server
/// seeded and then stopped; followed by <c>verify</c>. Demo OÜ's data is hashed before and after. Generated once and
/// shared, read-only, by <see cref="LocalSmallRunGroup"/>. Needs Docker; skipped with <c>NEWDAY_SKIP_POSTGRES_TESTS=1</c>.
/// </summary>
public sealed class LocalSmallRunFixture : IAsyncLifetime
{
    private readonly DemoPostgres _postgres = new();
    private DevDatabase? _db;
    private TargetRun? _run;
    private DemoVerifyReport? _verify;

    internal DemoPostgres Postgres => _postgres;

    internal DevDatabase Db => _db ?? throw PostgresFixture.Unavailable();

    internal TargetRun Run => _run ?? throw PostgresFixture.Unavailable();

    internal DemoVerifyReport Verify => _verify ?? throw (_db is null ? PostgresFixture.Unavailable() : new InvalidOperationException("The local small run did not complete."));

    internal string DemoCompanyBefore { get => _db is null ? throw PostgresFixture.Unavailable() : field; private set; } = "";

    internal string DemoCompanyAfter { get; private set; } = "";

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        if (PostgresFixture.SkipRequested)
        {
            return;
        }

        _db = await DevDatabase.CreateAsync(_postgres);
        DemoCompanyBefore = await _db.CompanyHashAsync(DevTenant.DemoCompanyId);
        var target = _db.Target();
        _run = await TargetRun.RunAsync(_db.SmallRun(parallel: 8), target, Demo.Settings(), cancellationToken: CancellationToken.None);
        if (_run.Report.Status == DemoRunStatus.Complete)
        {
            _verify = await DemoGenerator.VerifyAsync(_run.Options, target, Demo.Settings(), CancellationToken.None);
        }

        DemoCompanyAfter = await _db.CompanyHashAsync(DevTenant.DemoCompanyId);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_run?.Target is IAsyncDisposable target)
        {
            await target.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }
}

/// <summary>The tests that read the shared local small run, and the memory small run to compare with (DD14).</summary>
[CollectionDefinition(Name)]
public sealed class LocalSmallRunGroup : ICollectionFixture<LocalSmallRunFixture>, ICollectionFixture<SmallRunFixture>
{
    /// <summary>The collection's name.</summary>
    public const string Name = "local small run";
}
