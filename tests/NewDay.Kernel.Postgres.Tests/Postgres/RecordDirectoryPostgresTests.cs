using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// ADR 0022 record directories on PostgreSQL (spec docs/specs/slice-4/period-close.md PC36, PC38): concurrent creates in
/// one group all end up in the row, and <c>RebuildProjectionsAsync</c> rebuilds the rows identically from the records.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class RecordDirectoryPostgresTests(PostgresServer server)
{
    private static CreateToyCustomer Create(string no) => new(Guid.NewGuid(), no, "Customer " + no, null, 14);

    private Task<IKernelUnderTest> StartAsync() =>
        new PostgresKernelFactory(server).StartAsync(new ToyCustomerModule(), new ToyCustomerDirectoryModule());

    [Fact]
    public async Task PC36_concurrent_creates_in_one_group_all_end_in_the_row_with_one_version_per_key()
    {
        // [SCENARIO] PC36: the row is a synchronous row every create of the group writes, so concurrent creates conflict
        // and rerun; none may be lost and the version counts the keys.
        await using var kernel = await StartAsync();
        var numbers = Enumerable.Range(1, 20).Select(i => "W" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture)).ToArray();

        var results = await Task.WhenAll(numbers.Select(no => Task.Run(() => kernel.ExecuteAsync(Create(no)))));

        Assert.All(results, r => Assert.True(r.Committed, $"A create was lost: {Canon.Json(r.Errors)}"));
        var row = await kernel.LoadAsync(ToyCustomerDirectoryModule.Row("W"));
        Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys([.. numbers.Order(StringComparer.Ordinal)]), 20)), Canon.Json(row));
    }

    [Fact]
    public async Task PC38_rebuilding_the_projections_gives_identical_directory_rows()
    {
        // [SCENARIO] PC38 / decision 16: the deployment rebuild writes the directory rows from the records.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(Create("A2"), Create("B1"), Create("A10"), Create("A1"), Create("C7"));
        await kernel.GivenAsync(new UpdateToyCustomer(Guid.NewGuid(), "A2", "Renamed", null, 30));
        var before = await kernel.StreamsAsync();

        _ = await ((PostgresUnderTest)kernel).Inner.RebuildProjectionsAsync(Ct);

        var after = await kernel.StreamsAsync();
        Assert.Equal(Canon.Streams(before), Canon.Streams(after));
        Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys(["A1", "A10", "A2"]), 3)), Canon.Json(after[ToyCustomerDirectoryModule.Row("A")]));
        Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys(["C7"]), 1)), Canon.Json(after[ToyCustomerDirectoryModule.Row("C")]));
    }
}
