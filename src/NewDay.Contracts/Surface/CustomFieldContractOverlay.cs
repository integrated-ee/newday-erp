using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The caller's company's contracts (spec <c>docs/specs/slice-4/custom-fields.md</c> CF52-CF53): the static contracts
/// with the company's custom field sets merged in (<see cref="ContractSet.WithCustomFields"/>). The field sets are read
/// on every request, so a schema change shows at once, with no restart; the merged contracts are kept in a small
/// least-recently-used cache keyed by the field sets' versions, so an unchanged company does not regenerate them.
/// Only a company the caller may read contributes fields (decision 14, CF66): otherwise the static contracts.
/// </summary>
/// <param name="services">Where the kernel's state store and the access policies come from.</param>
public sealed class CustomFieldContractOverlay(IServiceProvider services) : ITenantContractOverlay
{
    /// <summary>The most merged contract sets kept.</summary>
    public const int MaxCached = 256;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, ContractSet Contracts)>> _cache = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, ContractSet Contracts)> _recency = new();

    /// <inheritdoc />
    public async ValueTask<ContractSet> ApplyAsync(Caller caller, ContractSet contracts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(contracts);
        var company = caller.Context.Company;
        var state = services.GetService<IStateStore>() ?? services.GetService<IKernel>() as IStateStore;
        var catalog = services.GetService<ModuleCatalog>();
        if (company.Value == Guid.Empty || state is null || catalog is null || !MayRead(caller))
        {
            return contracts;
        }

        var sets = new List<CustomFieldSet>();
        var key = new System.Text.StringBuilder(contracts.Version).Append('|').Append(caller.Context.Tenant).Append('|').Append(company);
        foreach (var entity in catalog.CustomFieldEntities.Order(StringComparer.Ordinal))
        {
            var row = await state.GetStateAsync(caller.Context.Tenant, CustomFields.Record(company, entity), cancellationToken).ConfigureAwait(false);
            if (row?.State is CustomFieldSet set)
            {
                sets.Add(set);
                key.Append('|').Append(entity).Append('@').Append(row.Version.ToString(CultureInfo.InvariantCulture));
            }
        }

        if (sets.Count == 0)
        {
            return contracts;
        }

        var cacheKey = key.ToString();
        lock (_gate)
        {
            if (_cache.TryGetValue(cacheKey, out var hit))
            {
                _recency.Remove(hit);
                _recency.AddFirst(hit);
                return hit.Value.Contracts;
            }
        }

        var merged = contracts.WithCustomFields(sets);
        lock (_gate)
        {
            if (_cache.TryGetValue(cacheKey, out var raced))
            {
                return raced.Value.Contracts;
            }

            _cache[cacheKey] = _recency.AddFirst((cacheKey, merged));
            while (_cache.Count > MaxCached && _recency.Last is { } oldest)
            {
                _recency.RemoveLast();
                _cache.Remove(oldest.Value.Key);
            }
        }

        return merged;
    }

    /// <summary>True when the caller may read its context's company: the read policy passes and the company access contains it.</summary>
    private bool MayRead(Caller caller) =>
        services.GetService<IReadAccessPolicy>() is { } policy
        && policy.CheckRead(caller) is null
        && services.GetService<ICompanyAccess>() is { } access
        && access.Readable(caller).Contains(caller.Context.Company.Value);
}
