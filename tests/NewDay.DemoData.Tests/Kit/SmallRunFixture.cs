namespace NewDay.DemoData.Tests;

/// <summary>
/// The small run (docs/specs/demo-data.md 9), generated once on a fresh in-memory database and shared, read-only, by the
/// tests of <see cref="SmallRunGroup"/>. Followed by <c>verify</c> on the same target.
/// </summary>
public sealed class SmallRunFixture : IAsyncLifetime
{
    private RecordedRun? _run;
    private DemoVerifyReport? _verify;

    internal RecordedRun Run => _run ?? throw new InvalidOperationException("The small run did not finish.");

    internal DemoVerifyReport Verify => _verify ?? throw new InvalidOperationException("The small run did not finish.");

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        _run = await Demo.RunAsync(Demo.SmallRun(), cancellationToken: CancellationToken.None);
        if (_run.Report.Status == DemoRunStatus.Complete)
        {
            _verify = await DemoGenerator.VerifyAsync(
                _run.Options,
                _run.Target,
                new DemoRunSettings { SystemClock = Demo.SystemClock(Demo.SystemDate) },
                CancellationToken.None);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The tests that read the shared small run.</summary>
[CollectionDefinition(Name)]
public sealed class SmallRunGroup : ICollectionFixture<SmallRunFixture>
{
    /// <summary>The collection's name.</summary>
    public const string Name = "small run";
}
