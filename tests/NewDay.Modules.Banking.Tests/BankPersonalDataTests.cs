using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec docs/specs/bank-web.md §5 (BW55, BW56, BW58), #51: counterparty names and IBANs of bank entries stay unattributed
/// personal data (listed, not sealed); no list index partition, sort key or prefix holds them, and searching them works
/// by a filtering scan that reads states, not keys.
/// </summary>
public sealed class BankPersonalDataTests
{
    /// <summary>A state store that records every partition, prefix and sort key a read asks for or gets back.</summary>
    private sealed class KeyRecordingStore(IStateStore inner) : IStateStore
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
    }

    private static readonly string[] PersonalTexts = [EmployeeName, "Bolt Food", "Antares Cloud Inc", "Maksu- ja Tolliamet", CustomerName, VendorName, EmployeeIban, PayerIban, IbanA];

    /// <summary>The four-character pieces of a text that hold a letter (spec personal-data decision 12 (e)), upper-cased.</summary>
    private static IEnumerable<string> Pieces(string text)
    {
        var upper = text.ToUpperInvariant();
        for (var i = 0; i + 4 <= upper.Length; i++)
        {
            var piece = upper.Substring(i, 4);
            if (piece.Any(char.IsLetter))
            {
                yield return piece;
            }
        }
    }

    [Fact]
    public async Task BW55_no_list_index_key_a_bank_list_reads_holds_a_counterparty_name_or_iban()
    {
        // [SCENARIO] BW55: every list, every filter, sort and search of the bank, followed through every page.
        var kernel = WithInvoicesAndPm1();
        Given(kernel, P, S1(), S9(), Post(EM2, To(EmployeePayables, -1350.00m, "Palk november"), To(OperatingExpenses, -150.00m)));
        var store = new KeyRecordingStore(kernel);
        QueryRequest[] requests =
        [
            BankReads.Request(limit: 2),
            BankReads.Request(sort: QuerySort.Parse("amount"), limit: 2),
            BankReads.Request(sort: QuerySort.Parse("-amount"), limit: 2),
            BankReads.Request(new Dictionary<string, string> { ["status"] = "posted" }),
            BankReads.Request(new Dictionary<string, string> { ["status"] = "proposed" }),
            BankReads.Request(new Dictionary<string, string> { ["bankAccount"] = Lhv }),
            BankReads.Request(new Dictionary<string, string> { ["statement"] = BankReadNames.StatementRecordId(Lhv, S9Id) }),
            BankReads.Request(search: "maasikas"),
            BankReads.Request(search: "EE4710"),
            BankReads.Request(search: "bolt"),
        ];

        foreach (var request in requests)
        {
            await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, request, store);
        }

        await BankReads.AllAsync<BankProposalListRow>(kernel, BankReadNames.ProposalList, BankReads.Request(), store);
        await BankReads.AllAsync<BankProposalListRow>(kernel, BankReadNames.ProposalList, BankReads.Request(search: "acme"), store);
        await BankReads.AllAsync<BankStatementListRow>(kernel, BankReadNames.StatementList, BankReads.Request(), store);
        await BankReads.AllAsync<BankAccountListRow>(kernel, BankReadNames.AccountList, BankReads.Request(), store);

        Assert.True(store.IndexReads > 0, "The bank lists read list indexes (or the check proves nothing).");
        Assert.Contains(store.Keys, k => k.Length > 0);
        foreach (var text in PersonalTexts)
        {
            foreach (var piece in Pieces(text))
            {
                var hit = store.Keys.FirstOrDefault(k => k.Contains(piece, StringComparison.OrdinalIgnoreCase));
                Assert.True(hit is null, $"The index key '{hit}' holds '{piece}' of '{text}'.");
            }
        }
    }

    [Fact]
    public async Task BW56_searching_a_counterparty_finds_the_entry_without_a_key()
    {
        // [SCENARIO] BW56
        var kernel = WithS9();

        var rows = await BankReads.AllAsync<BankEntryListRow>(kernel, BankReadNames.EntryList, BankReads.Request(search: "maasikas"));

        Assert.Equal([EM2.ToString("D")], rows.Select(r => r.Id));
        Assert.Equal(EmployeeName, rows[0].CounterpartyName);
    }

    [Fact]
    public void BW58_counterparty_ibans_are_unattributed_personal_data_like_the_names()
    {
        // [SCENARIO] BW58
        foreach (var (type, member) in new[] { (typeof(BankStatementLine), nameof(BankStatementLine.CounterpartyIban)), (typeof(BankEntryImported), nameof(BankEntryImported.CounterpartyIban)) })
        {
            var parameter = type.GetConstructors().Single().GetParameters().Single(p => p.Name == member);
            var property = type.GetProperty(member)!;
            Assert.True(
                parameter.GetCustomAttribute<UnattributedPersonalDataAttribute>() is not null || property.GetCustomAttribute<UnattributedPersonalDataAttribute>() is not null,
                $"{type.Name}.{member} must be [UnattributedPersonalData], like the counterparty's name.");
        }
    }
}
