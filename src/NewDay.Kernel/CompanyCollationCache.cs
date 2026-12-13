using System.Collections.Concurrent;
using System.Globalization;

namespace NewDay.Kernel;

/// <summary>
/// A kernel's memory of each company's collation (docs/specs/list-usability-2.md section 7): the slot
/// <see cref="TextCollations.Company"/> is asked once per company for the life of the kernel, as soon as the streams its
/// providers read exist. The providers read only data that never changes for a company (its country) and the installed
/// modules are fixed per process, so the answer never goes stale. One per kernel: two kernels may hold the same company
/// id with different countries (tests).
/// </summary>
/// <param name="catalog">The installed modules.</param>
public sealed class CompanyCollationCache(ModuleCatalog catalog)
{
    private readonly ConcurrentDictionary<Guid, TextCollation> _known = new();

    /// <summary>
    /// The collation of each stream's company: remembered, else asked over <paramref name="state"/> (remembered when the
    /// company exists there); invariant for a stream of no company.
    /// </summary>
    /// <param name="state">What the providers read when the company is not yet remembered.</param>
    /// <param name="committed">
    /// The committed state when <paramref name="state"/> also holds a commit's own rows: an answer is remembered only when
    /// every stream it read is committed there, so a rolled-back commit never leaves a wrong answer behind. Null when
    /// <paramref name="state"/> is committed state.
    /// </param>
    public Func<StreamId, TextCollation> For(IStateView state, IStateView? committed = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        return stream =>
        {
            if (!Guid.TryParse(ListKeys.Company(stream), CultureInfo.InvariantCulture, out var company))
            {
                return TextCollation.Invariant;
            }

            if (_known.TryGetValue(company, out var known))
            {
                return known;
            }

            var collation = catalog.CompanyCollation(new CompanyId(company), state, committed ?? state, out var settled);
            if (settled)
            {
                _known.TryAdd(company, collation);
            }

            return collation;
        };
    }
}
