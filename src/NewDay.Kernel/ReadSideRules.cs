using System.Globalization;

namespace NewDay.Kernel;

/// <summary>
/// Read-side rule sessions over committed state (docs/specs/rule-bindings.md §3, decision 12). A session loads the
/// bindings of the slots it opens once, answers asks through the same steps as the command side (<see cref="RuleEngine"/>)
/// over the streams loaded so far, and loads what a pass found missing: everything the prefetches name after a discovery
/// pass, or the one stream a real pass stopped on. The streams it loads other than bindings are capped at
/// <c>64 + 2 × n</c>. Nothing is written and no read is validated: a read-side answer is shown, never decided on.
/// </summary>
public static class ReadSideRules
{
    /// <summary>The session factory the host gives a <see cref="ReadScope"/>: over <paramref name="state"/> and the catalog, for <paramref name="context"/>'s tenant and company.</summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="state">Committed state.</param>
    /// <param name="context">Tenant, company and reader the providers see; an empty company means tenant-wide (no bindings).</param>
    public static IReadSideRules For(ModuleCatalog catalog, IStateStore state, CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(context);
        return new Factory(catalog, state, context);
    }

    private sealed class Factory(ModuleCatalog catalog, IStateStore state, CommandContext context) : IReadSideRules
    {
        public async Task<IRuleSession> OpenAsync(IReadOnlyList<string> slots, int scaleItems, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(slots);
            ArgumentOutOfRangeException.ThrowIfNegative(scaleItems);
            var session = new Session(catalog, state, context, 64 + (2 * scaleItems));
            await session.OpenAsync(slots, cancellationToken).ConfigureAwait(false);
            return session;
        }
    }

    private sealed class Session(ModuleCatalog catalog, IStateStore state, CommandContext context, int max) : IRuleSession, IRuleSessionHooks, IStateView
    {
        private readonly Dictionary<StreamId, StreamSnapshot> _loaded = [];
        private readonly List<string> _opened = [];
        private readonly List<StreamId> _pending = [];
        private readonly Dictionary<StreamId, (string Slot, string Provider)> _askedBy = [];
        private readonly HashSet<StreamId> _passReads = [];
        private readonly HashSet<StreamId> _bindingReads = [];
        private RecordingReadContext? _reads;
        private bool _discovery;

        private bool TenantWide => context.Company.Value == Guid.Empty;

        public bool Discovery => _discovery;

        public bool NeedsDiscovery => _opened.Any(slot =>
            catalog.RuleOf(slot) is { } rule
            && rule.Ordinary.Concat(rule.Statutory).Select(s => s.Provider)
                .Concat(Bound(slot) is { } name && rule.Named.TryGetValue(name, out var named) ? [named.Provider] : [])
                .Any(HasPrefetch));

        public IReadOnlyList<string> Reads =>
        [
            .. _opened.Select(Binding).Concat(_bindingReads).Concat(_passReads).Distinct()
                .Select(s => (Stream: s, Version: _loaded.TryGetValue(s, out var snapshot) ? snapshot.Version : 0L))
                .Where(r => r.Version > 0 || r.Stream.Category != RuleBindings.Category)
                .Select(r => r.Stream.ToString() + "@" + r.Version.ToString(CultureInfo.InvariantCulture))
                .Order(StringComparer.Ordinal),
        ];

        public async Task OpenAsync(IReadOnlyList<string> slots, CancellationToken cancellationToken)
        {
            foreach (var slot in slots.Distinct(StringComparer.Ordinal).Where(s => catalog.RuleOf(s) is not null))
            {
                _opened.Add(slot);
                if (!TenantWide)
                {
                    await LoadAsync(Binding(slot), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public bool IsBuiltIn(string slot)
        {
            if (catalog.RuleOf(slot) is { } rule)
            {
                return rule.Ordinary.Count == 0 && rule.Statutory.Count == 0 && Bound(slot) is null;
            }

            return catalog.DescribeSlot(slot) is not { } described
                || (described.Mode == SlotMode.Chained && catalog.SlotProviders(slot, SlotMode.Chained).Count == 0);
        }

        public string? BoundProvider(string slot) => _opened.Contains(slot) ? Bound(slot) : null;

        public void BeginPass(bool discovery)
        {
            _discovery = discovery;
            if (!discovery)
            {
                _passReads.Clear();
                _bindingReads.Clear();
            }

            _reads = new RecordingReadContext(context, this, catalog) { RuleHooks = this };
        }

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request)
            where TRequest : IRuleRequest
        {
            ArgumentNullException.ThrowIfNull(slot);
            if (_reads is null)
            {
                BeginPass(discovery: false);
            }

            try
            {
                return _reads!.Provide(slot, request);
            }
            catch (StreamNotLoadedException) when (_discovery && slot.Mode == SlotMode.Chained)
            {
                // A discovery pass never stops: the answer before any provider (its output is discarded).
                return slot.Initial(request);
            }
        }

        public async Task LoadPendingAsync(CancellationToken cancellationToken)
        {
            var load = _pending.Where(s => !_loaded.ContainsKey(s)).Distinct().ToArray();
            _pending.Clear();
            var loaded = _loaded.Keys.Count(s => s.Category != RuleBindings.Category);
            var counted = load.Where(s => s.Category != RuleBindings.Category).ToArray();
            if (loaded + counted.Length > max)
            {
                var (slot, provider) = counted.Select(s => _askedBy.TryGetValue(s, out var by) ? by : default).FirstOrDefault(b => b.Slot is not null);
                var limit = max.ToString(CultureInfo.InvariantCulture);
                throw new RuleRefusedException(new TypedError(
                    KernelErrorCodes.RuleReadsExceeded,
                    $"Answering the rule {slot} would read more than {limit} streams ({provider} reads too much). Choose another provider or the built-in rule.",
                    rule: "provider-reads-bounded",
                    suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(SetRuleBinding))!, $"Bind {slot} to another provider or to {RuleBindings.BuiltIn}."),
                    args: RuleEngine.Args(slot ?? string.Empty, ("provider", provider ?? string.Empty), ("max", limit))));
            }

            foreach (var stream in load)
            {
                await LoadAsync(stream, cancellationToken).ConfigureAwait(false);
            }
        }

        // ---- IRuleSessionHooks -------------------------------------------------------------------------------------

        string? IRuleSessionHooks.Binding(string slot)
        {
            var stream = Binding(slot);
            if (!_loaded.TryGetValue(stream, out var snapshot))
            {
                Pend(stream);
                throw new StreamNotLoadedException(stream);
            }

            if (!_discovery)
            {
                _bindingReads.Add(stream);
            }

            return (snapshot.State as RuleBindingState)?.Provider;
        }

        public bool Prefetch(IReadOnlyList<StreamId> streams, string slot, string provider)
        {
            var all = true;
            foreach (var stream in streams ?? [])
            {
                if (!_loaded.ContainsKey(stream))
                {
                    all = false;
                    _askedBy.TryAdd(stream, (slot, provider));
                    Pend(stream);
                }
            }

            return all;
        }

        public void Missing(StreamId stream, string slot, string provider) => _askedBy.TryAdd(stream, (slot, provider));

        // ---- IStateView ----------------------------------------------------------------------------------------------

        public StreamSnapshot Load(StreamId stream)
        {
            if (_loaded.TryGetValue(stream, out var snapshot))
            {
                if (!_discovery)
                {
                    _passReads.Add(stream);
                }

                return snapshot;
            }

            Pend(stream);
            throw new StreamNotLoadedException(stream);
        }

        public StreamSnapshot LoadVersion(StreamId record, long version) =>
            throw new NotSupportedException("A read-side rule session reads current state only, not earlier record versions.");

        // ---- helpers -------------------------------------------------------------------------------------------------

        private StreamId Binding(string slot) => RuleBindings.RecordOf(context.Company, slot);

        /// <summary>The provider the loaded binding names, or null for none and for <c>built-in</c>.</summary>
        private string? Bound(string slot) =>
            !TenantWide && _loaded.TryGetValue(Binding(slot), out var snapshot) && snapshot.State is RuleBindingState { Provider: var name }
                && !string.Equals(name, RuleBindings.BuiltIn, StringComparison.Ordinal)
                ? name
                : null;

        private static bool HasPrefetch(object provider) =>
            provider.GetType().GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRulePrefetch<>));

        private void Pend(StreamId stream)
        {
            if (!_pending.Contains(stream))
            {
                _pending.Add(stream);
            }
        }

        private async Task LoadAsync(StreamId stream, CancellationToken cancellationToken)
        {
            var row = await state.GetStateAsync(context.Tenant, stream, cancellationToken).ConfigureAwait(false);
            _loaded[stream] = row is null ? StreamSnapshot.Empty : new StreamSnapshot(row.State, row.Version);
        }
    }
}
