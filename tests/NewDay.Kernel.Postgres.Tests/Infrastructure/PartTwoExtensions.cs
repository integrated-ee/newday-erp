using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Kernel part 2 over <see cref="IKernelUnderTest"/>: record versions, record history, read models and
/// their catch-up and rebuild, the same way on both kernels.
/// </summary>
public static class PartTwoExtensions
{
    /// <summary>The kernel's read model store: the in-memory kernel itself, or the PostgreSQL kernel's projector.</summary>
    /// <param name="kernel">The kernel.</param>
    public static IReadModelStore ReadModels(this IKernelUnderTest kernel) =>
        kernel is InMemoryUnderTest m ? m.Inner : ((PostgresUnderTest)kernel).Inner.ReadModels;

    /// <summary>Brings every read model up to date: PostgreSQL catches up; the in-memory kernel already folded at commit.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <returns>Events applied (always 0 in memory).</returns>
    public static async Task<int> CatchUpReadModelsAsync(this IKernelUnderTest kernel) =>
        kernel is PostgresUnderTest pg ? await pg.Inner.ReadModels.CatchUpAsync(Ct) : 0;

    /// <summary>Throws a read model's rows away and folds them again from the log.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="model">The read model.</param>
    public static async Task RebuildReadModelAsync(this IKernelUnderTest kernel, string model)
    {
        if (kernel is InMemoryUnderTest m)
        {
            m.Inner.RebuildReadModel(model);
        }
        else
        {
            await ((PostgresUnderTest)kernel).Inner.ReadModels.RebuildAsync(model, Ct);
        }
    }

    /// <summary>Every row of a read model, read page by page (20 rows a page) in key order.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="store">The store.</param>
    /// <param name="model">The read model.</param>
    public static async Task<IReadOnlyList<ReadModelRow<TRow>>> AllRowsAsync<TRow>(this IReadModelStore store, string model)
        where TRow : class
    {
        var rows = new List<ReadModelRow<TRow>>();
        string? after = null;
        while (true)
        {
            var page = await store.ListAsync<TRow>(model, after, 20, Ct);
            rows.AddRange(page);
            if (page.Count < 20)
            {
                return rows;
            }

            after = page[^1].Key;
        }
    }

    /// <summary>Every committed version of a record, oldest first.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="record">The record.</param>
    public static Task<IReadOnlyList<StoredRecordVersion>> RecordVersionsAsync(this IKernelUnderTest kernel, StreamId record) =>
        kernel.History.ReadRecordVersionsAsync(Ctx.Tenant, record, Ct);

    /// <summary>A record's history from the kernel's <see cref="ExplainService"/>.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="record">The record.</param>
    /// <param name="includeFreeText">True to include the commands' reasons.</param>
    public static Task<RecordHistory> RecordHistoryAsync(this IKernelUnderTest kernel, StreamId record, bool includeFreeText = false) =>
        new ExplainService(kernel.Catalog, kernel.History).GetHistoryAsync(Ctx, new HistoryRequest(record, includeFreeText), Ct);
}

/// <summary>Canonical text forms for kernel part 2 comparisons.</summary>
public static class PartTwoCanon
{
    /// <summary>What every step decided, as <see cref="Canon.Steps"/> plus the record versions saved.</summary>
    /// <param name="result">The result.</param>
    public static string Steps(ExecutionResult result) => Canon.Json(result.Steps.Select(s => new
    {
        s.Command,
        s.Events,
        s.JournalEntries,
        s.Numbers,
        s.Errors,
        s.Records,
    }).ToArray());

    /// <summary>Record versions: record, version, state, command id and commit time.</summary>
    /// <param name="versions">The versions.</param>
    public static string Versions(IEnumerable<StoredRecordVersion> versions) => Canon.Json(versions
        .Select(v => new { Record = v.Record.ToString(), v.Version, v.State, v.CommandId, v.CommittedAt })
        .ToArray());

    /// <summary>Read model rows as (key, row) pairs, in the order given.</summary>
    /// <typeparam name="TRow">The row type.</typeparam>
    /// <param name="rows">The rows.</param>
    public static string Rows<TRow>(IEnumerable<ReadModelRow<TRow>> rows)
        where TRow : class => Canon.Json(rows.Select(r => new { r.Key, Row = (object)r.Row }).ToArray());

    /// <summary>Rows of <see cref="KernelRebuild.ReadModel"/> as (key, row) pairs, in the order given.</summary>
    /// <param name="rows">The rows.</param>
    public static string Rows(IEnumerable<KeyValuePair<string, object>> rows) =>
        Canon.Json(rows.Select(r => new { r.Key, Row = r.Value }).ToArray());

    /// <summary>
    /// Everything committed: <see cref="Canon.StateAsync"/> (log, journal, streams, invoice series),
    /// every version of the given records, and the balances read model's rows. Equal before and after
    /// means nothing was written.
    /// </summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="records">The records whose change logs to include.</param>
    public static async Task<string> StateAsync(IKernelUnderTest kernel, IEnumerable<StreamId> records)
    {
        var versions = new List<StoredRecordVersion>();
        foreach (var record in records)
        {
            versions.AddRange(await kernel.RecordVersionsAsync(record));
        }

        var rows = await kernel.ReadModels().AllRowsAsync<ToyBalanceRow>(ToyBalancesModule.Model);
        return Canon.Json(new { State = await Canon.StateAsync(kernel), Versions = Versions(versions), Rows = Rows(rows) });
    }

    /// <summary><see cref="StateAsync(IKernelUnderTest, IEnumerable{StreamId})"/> over the customers the generators use.</summary>
    /// <param name="kernel">The kernel.</param>
    public static Task<string> StateAsync(IKernelUnderTest kernel) =>
        StateAsync(kernel, PartTwoGenerators.Customers.Select(ToyCustomerModule.Customer));
}
