using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>A party in an index row.</summary>
/// <param name="Id">The party.</param>
/// <param name="Number">The party's own number (e.g. <c>C-0001</c>), or null for a party stored before numbers.</param>
public sealed record PartyNumberIndexEntry(Guid Id, string? Number);

/// <summary>The parties of one kind that have one number key now (a row of a party number index).</summary>
/// <param name="Parties">The parties, in the order of their own numbers (<see cref="PartyNumberIndex.InNumberOrder"/>).</param>
public sealed record PartyNumberIndexRow(IReadOnlyList<PartyNumberIndexEntry> Parties);

/// <summary>What the index reads of a party record: its id, own number, registration number and VAT number.</summary>
/// <param name="Id">The party.</param>
/// <param name="Number">The party's own number, or null.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="NaturalPerson">
/// The party's <c>naturalPerson</c>: when true its numbers are not indexed (spec slice-4/personal-data decision 12 (w),
/// parties decision 4): an unsalted SHA-256 of a personal code can be reversed and erasure does not reach the row.
/// </param>
public sealed record PartyNumbers(Guid Id, string? Number, string? RegistrationNumber, string? VatNumber, bool? NaturalPerson = null)
{
    /// <summary>The numbers the index holds: none for a natural person (<see cref="NaturalPerson"/> true).</summary>
    public PartyNumbers Indexed() => NaturalPerson == true ? this with { RegistrationNumber = null, VatNumber = null } : this;
}

/// <summary>
/// The index of party registration and VAT numbers by comparison key (spec docs/specs/slice-4/parties.md decision 4; ADR
/// 0023 item 6): which customers (or vendors) have a number now. A record projection of the party records
/// (<see cref="IModuleBuilder.RecordProjection{TRecord, TState}"/>): the kernel folds every saved version, in the plan and
/// in the commit, so a create or update reads the rows of its numbers inside its read set, and two saves of one number at
/// the same time conflict and the later one is decided again, seeing the first. Each party kind has its own category;
/// rows are keyed <c>{company}:{registration|vat}:{sha256}</c>, the SHA-256 (lowercase hex) of the comparison key, so no
/// registration or VAT number appears in a stream key, a lock or an audit read (review of #248). A natural person's
/// numbers are not indexed (<see cref="PartyNumbers.Indexed"/>, spec slice-4/personal-data decision 12 (w)): changing
/// <c>naturalPerson</c> re-keys the party like a change of its numbers.
/// </summary>
public static class PartyNumberIndex
{
    /// <summary>
    /// The most other parties one number names in warnings: the first ones in number order. A number that thousands of
    /// parties share would otherwise make every save read and name all of them (ADR 0023 item 6).
    /// </summary>
    public const int MaxHolders = 10;

    private const string Registration = "registration";

    private const string Vat = "vat";

    /// <summary>Registers the index of <paramref name="recordCategory"/> as <paramref name="category"/>.</summary>
    /// <typeparam name="TParty">The party record's state type.</typeparam>
    /// <param name="builder">The module builder.</param>
    /// <param name="category">The index's category, e.g. <c>sales.customer-number-index</c>.</param>
    /// <param name="recordCategory">The party record category.</param>
    /// <param name="numbers">What the index reads of a party.</param>
    public static IModuleBuilder Register<TParty>(IModuleBuilder builder, string category, string recordCategory, Func<TParty, PartyNumbers> numbers)
        where TParty : class
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(numbers);
        return builder.RecordProjection<TParty, PartyNumberIndexRow>(
            category,
            recordCategory,
            (record, before, after) => RowKeys(record, before is null ? null : numbers(before).Indexed(), numbers(after).Indexed()),
            (key, row, record, _, after) => ApplyRow(key, row, record, numbers(after).Indexed()));
    }

    /// <summary>The row of one number key.</summary>
    /// <param name="category">The index's category.</param>
    /// <param name="company">The company.</param>
    /// <param name="number">Which number.</param>
    /// <param name="key">The comparison key (<see cref="PartyDetails.Key"/>).</param>
    public static StreamId Row(string category, CompanyId company, PartyNumber number, string key) =>
        StreamId.For(category, RowKey(company.Value.ToString("D"), number, key));

    /// <summary>
    /// The parties other than <paramref name="self"/> whose current <paramref name="number"/> has <paramref name="key"/>,
    /// read through the index row (a recorded read) and each party's current state, which must still have the key
    /// (<paramref name="current"/> gives a party's own number and that number, or null); the first
    /// <see cref="MaxHolders"/> in number order.
    /// </summary>
    /// <param name="category">The index's category.</param>
    /// <param name="number">Which number.</param>
    /// <param name="key">The comparison key, or null for none.</param>
    /// <param name="self">The party being saved.</param>
    /// <param name="current">The current own number and number of the party with an id, or null when it does not exist.</param>
    /// <param name="reads">The read context.</param>
    public static IReadOnlyList<PartyHolder> Holders(
        string category, PartyNumber number, string? key, Guid self, Func<Guid, (string? Number, string? Value)?> current, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(reads);
        if (key is null)
        {
            return [];
        }

        var row = reads.Get<PartyNumberIndexRow>(Row(category, reads.Context.Company, number, key));
        var holders = new List<PartyHolder>();
        foreach (var id in row?.Parties.Select(p => p.Id).Distinct() ?? [])
        {
            if (holders.Count == MaxHolders)
            {
                break;
            }

            if (id != self && current(id) is { } party && PartyDetails.Key(party.Value) == key)
            {
                holders.Add(new PartyHolder(id, party.Number));
            }
        }

        return holders;
    }

    /// <summary>
    /// The parties whose registration or VAT number a reader typed whole (docs/specs/global-search.md decision 5): two key
    /// reads, whatever the number of parties. A natural person is never among them: their numbers are not indexed.
    /// </summary>
    /// <param name="category">The index's category.</param>
    /// <param name="scope">The read's scope.</param>
    /// <param name="text">The typed text, compared by <see cref="PartyDetails.Key"/>.</param>
    /// <param name="stream">The stream of a party of the company.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The parties' streams in number order, those of the registration number first, each once.</returns>
    public static async Task<IReadOnlyList<StreamId>> FindAsync(
        string category, ReadScope scope, string text, Func<CompanyId, Guid, StreamId> stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(stream);
        if (PartyDetails.Key(text) is not { } key)
        {
            return [];
        }

        var found = new List<StreamId>();
        foreach (var number in new[] { PartyNumber.RegistrationNumber, PartyNumber.VatNumber })
        {
            var row = await scope.State.GetStateAsync(scope.Tenant, Row(category, scope.Company, number, key), cancellationToken).ConfigureAwait(false);
            found.AddRange((row?.State as PartyNumberIndexRow)?.Parties.Select(p => stream(scope.Company, p.Id)) ?? []);
        }

        return [.. found.Distinct()];
    }

    /// <summary>Entries in the order of the parties' own numbers (C-9999 before C-10000), those without one last, then by id.</summary>
    /// <param name="entries">The entries.</param>
    public static IEnumerable<PartyNumberIndexEntry> InNumberOrder(IEnumerable<PartyNumberIndexEntry> entries) => entries
        .OrderBy(e => e.Number is null)
        .ThenBy(e => e.Number?.Length ?? 0)
        .ThenBy(e => e.Number, StringComparer.Ordinal)
        .ThenBy(e => e.Id);

    /// <summary>
    /// The rows a save changes: of each number whose key changed, the rows of the key before and after; of a key that
    /// stayed, its row only when the party's own number changed (the entry carries it).
    /// </summary>
    private static List<string> RowKeys(StreamId record, PartyNumbers? before, PartyNumbers after)
    {
        var company = record.Key[..record.Key.IndexOf(':', StringComparison.Ordinal)];
        var keys = new List<string>();
        void Compare(PartyNumber which, string? was, string? now)
        {
            var (old, current) = (PartyDetails.Key(was), PartyDetails.Key(now));
            if (old != current)
            {
                keys.AddRange(new[] { old, current }.OfType<string>().Select(k => RowKey(company, which, k)));
            }
            else if (current is not null && before?.Number != after.Number)
            {
                keys.Add(RowKey(company, which, current));
            }
        }

        Compare(PartyNumber.RegistrationNumber, before?.RegistrationNumber, after.RegistrationNumber);
        Compare(PartyNumber.VatNumber, before?.VatNumber, after.VatNumber);
        return keys;
    }

    /// <summary>The fold of one row: the party is in it, with its own number, exactly when the row is one of its keys now.</summary>
    private static PartyNumberIndexRow ApplyRow(string key, PartyNumberIndexRow? row, StreamId record, PartyNumbers after)
    {
        var company = record.Key[..record.Key.IndexOf(':', StringComparison.Ordinal)];
        var holds = (PartyDetails.Key(after.RegistrationNumber) is { } registration && key == RowKey(company, PartyNumber.RegistrationNumber, registration))
            || (PartyDetails.Key(after.VatNumber) is { } vat && key == RowKey(company, PartyNumber.VatNumber, vat));
        var others = (row?.Parties ?? []).Where(p => p.Id != after.Id);
        return new PartyNumberIndexRow(holds ? [.. InNumberOrder([.. others, new PartyNumberIndexEntry(after.Id, after.Number)])] : [.. others]);
    }

    private static string RowKey(string company, PartyNumber number, string key) =>
        company + ":" + (number == PartyNumber.RegistrationNumber ? Registration : Vat) + ":" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
