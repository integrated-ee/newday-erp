namespace NewDay.Kernel;

/// <summary>
/// Asks a provider slot on the read side, over committed state (<see cref="IStateStore"/>), outside any command: e.g. the
/// read endpoints ask <see cref="CompanyTime.Zone"/> for the company whose "today" a read uses (spec company-time-zone).
/// Providers are pure and read synchronously, so a stream they read that is not loaded yet stops the run; it is loaded
/// and the providers run again (each run reads the same committed state, so the answer is the same once all streams
/// are there). Nothing is written and no read is validated: a read-side answer is shown, never decided on.
/// </summary>
public static class ReadSideProviders
{
    /// <summary>The most streams one answer may read before it is treated as a runaway provider.</summary>
    private const int MaxStreams = 64;

    /// <summary>The slot's answer for <paramref name="request"/> over the committed state of <paramref name="context"/>'s tenant.</summary>
    /// <typeparam name="TRequest">The slot's request type.</typeparam>
    /// <typeparam name="TResult">The slot's result type.</typeparam>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="slot">The slot.</param>
    /// <param name="request">The request.</param>
    /// <param name="context">Tenant, company and actor the providers see.</param>
    /// <param name="state">Committed state.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    public static async Task<TResult> ProvideAsync<TRequest, TResult>(
        this ModuleCatalog catalog,
        ProviderSlot<TRequest, TResult> slot,
        TRequest request,
        CommandContext context,
        IStateStore state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(state);
        var view = new LoadedView();
        while (true)
        {
            try
            {
                return new RecordingReadContext(context, view, catalog).Provide(slot, request);
            }
            catch (StreamNotLoadedException missing) when (view.Count < MaxStreams)
            {
                var row = await state.GetStateAsync(context.Tenant, missing.Stream, cancellationToken).ConfigureAwait(false);
                view.Add(missing.Stream, row is null ? StreamSnapshot.Empty : new StreamSnapshot(row.State, row.Version));
            }
        }
    }

    /// <summary>The streams loaded so far; any other stream stops the run with <see cref="StreamNotLoadedException"/>.</summary>
    private sealed class LoadedView : IStateView
    {
        private readonly Dictionary<StreamId, StreamSnapshot> _loaded = [];

        public int Count => _loaded.Count;

        public void Add(StreamId stream, StreamSnapshot snapshot) => _loaded[stream] = snapshot;

        public StreamSnapshot Load(StreamId stream) =>
            _loaded.TryGetValue(stream, out var snapshot) ? snapshot : throw new StreamNotLoadedException(stream);

        public StreamSnapshot LoadVersion(StreamId record, long version) =>
            throw new NotSupportedException("A read-side provider reads current state only, not earlier record versions.");
    }
}
