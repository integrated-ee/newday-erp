namespace NewDay.Kernel;

/// <summary>
/// The rows of one asynchronous read model, as its apply function sees them while it folds one
/// committed event. Rows are keyed by text and hold one JSON-serializable row type. Reads see the
/// writes made earlier in the same fold.
/// </summary>
/// <typeparam name="TRow">The row type: an immutable record that System.Text.Json can write and read.</typeparam>
public interface IReadModelRows<TRow>
    where TRow : class
{
    /// <summary>The row with this key, or null.</summary>
    /// <param name="key">The key.</param>
    TRow? Get(string key);

    /// <summary>Inserts or replaces the row with this key.</summary>
    /// <param name="key">The key; non-empty.</param>
    /// <param name="row">The row.</param>
    void Put(string key, TRow row);

    /// <summary>Removes the row with this key, if there is one.</summary>
    /// <param name="key">The key.</param>
    void Delete(string key);
}

/// <summary>One row of a read model.</summary>
/// <typeparam name="TRow">The row type.</typeparam>
/// <param name="Key">The row's key.</param>
/// <param name="Row">The row.</param>
public sealed record ReadModelRow<TRow>(string Key, TRow Row)
    where TRow : class;

/// <summary>Where a read model stands.</summary>
/// <param name="Name">The read model's name.</param>
/// <param name="Version">The version of its definition the rows were built with; 0 before its first run.</param>
/// <param name="Position">The log position of the last event it applied; 0 when none.</param>
/// <param name="Error">
/// Why the model stopped, or null: its fold threw on the event after <paramref name="Position"/>. The
/// model stays there (other models go on) until its definition is fixed and it is rebuilt.
/// </param>
public sealed record ReadModelStatus(string Name, int Version, long Position, string? Error = null);

/// <summary>
/// Queries over asynchronous read models (registered with <see cref="IModuleBuilder.ReadModel{TRow}"/>):
/// the tables views, lists and reports read. They lag the commit and can always be rebuilt from the
/// event log, which gives identical rows.
/// </summary>
public interface IReadModelStore
{
    /// <summary>The row with this key, or null.</summary>
    /// <typeparam name="TRow">The read model's row type.</typeparam>
    /// <param name="model">The read model's name.</param>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="InvalidOperationException">No read model has this name, or it has another row type.</exception>
    Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
        where TRow : class;

    /// <summary>A page of rows in ordinal key order.</summary>
    /// <typeparam name="TRow">The read model's row type.</typeparam>
    /// <param name="model">The read model's name.</param>
    /// <param name="after">Only rows with a greater key (ordinal); null for the first page.</param>
    /// <param name="limit">The most rows to return; at least 1.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="InvalidOperationException">No read model has this name, or it has another row type.</exception>
    Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
        where TRow : class;

    /// <summary>The read model's version and position.</summary>
    /// <param name="model">The read model's name.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="InvalidOperationException">No read model has this name.</exception>
    Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default);
}
