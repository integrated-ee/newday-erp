using NewDay.Kernel;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>A state store that records every list-index partition, prefix and sort key a read asks for or gets back (as BW55's).</summary>
internal sealed class IndexKeyStore(IStateStore inner) : IStateStore
{
    public List<string> Keys { get; } = [];

    public int IndexReads { get; private set; }

    public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) => inner.GetStateAsync(tenant, stream, cancellationToken);

    public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
        inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);

    public async Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default)
    {
        IndexReads++;
        Keys.Add(read.Partition);
        if (read.Prefix is { } prefix)
        {
            Keys.Add(prefix);
        }

        var rows = await inner.ListIndexAsync(tenant, read, cancellationToken).ConfigureAwait(false);
        Keys.AddRange(rows.Select(r => r.SortKey));
        return rows;
    }

    public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) => inner.LastNumberAsync(tenant, company, series, cancellationToken);

    /// <summary>Reads every bank list with its filters through this store, so <see cref="Keys"/> holds what their indexes hold.</summary>
    public async Task ReadEveryBankListAsync(NewDay.Kernel.Testing.InMemoryKernel kernel)
    {
        foreach (var rule in BankRulesKit.RuleCodes.Append(null))
        {
            var filters = rule is null ? null : new Dictionary<string, string> { ["rule"] = rule };
            await BankReads.AllAsync<BankProposalListRow>(kernel, BankReadNames.ProposalList, BankReads.Request(filters), this);
        }

        await BankReads.AllAsync<BankProposalListRow>(kernel, BankReadNames.ProposalList, BankReads.Request(search: "RUN"), this);
        foreach (var status in new[] { "unmatched", "proposed", "matched", "posted" })
        {
            await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(new Dictionary<string, string> { ["status"] = status }), this);
        }

        await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(), this);
    }
}
