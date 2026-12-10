using System.Reflection;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.ChartOfAccountsGiven;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec chart-of-accounts A1–A10, A17–A18 on finance's read surface (ADR 0008), on the in-memory kernel: the chart
/// of accounts list with balances, the account record with its history and journal lines, the screen that shows them,
/// and the <c>account</c> and <c>posting-account</c> lookups. Rows are read by their wire (camelCase) names, as the
/// web app reads them.
/// </summary>
public sealed class ChartOfAccountsTests
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    // --- A1–A5: the list ---------------------------------------------------------------------------------

    [Fact]
    public async Task A1_the_list_has_every_account_of_the_company_by_number_with_its_fields_and_nothing_of_another_company()
    {
        var kernel = NewKernel();

        var (rows, next) = await PageAsync(kernel, FinanceReadNames.AccountList);

        Assert.Null(next);
        Assert.Equal(Chart, rows.Select(r => Text(r, "no")).ToArray());
        Assert.Equal(Chart, rows.Select(r => Text(r, "id")).ToArray());
        var receivables = Row(rows, "1200");
        Assert.Equal(("Receivables", "asset", false, false), (Text(receivables, "name"), Text(receivables, "category"), Flag(receivables, "blocked"), Flag(receivables, "directPosting")));
        Assert.Equal(
            ["asset", "asset", "asset", "liability", "liability", "equity", "income", "expense"],
            rows.Select(r => Text(r, "category")).ToArray());
        Assert.All(rows, r => Assert.Equal(0m, Amount(r, "balance")));
        Assert.DoesNotContain(rows, r => Text(r, "no") == "0500");
    }

    [Fact]
    public async Task A2_each_balance_is_the_sum_of_the_accounts_journal_lines_debit_positive()
    {
        // [SCENARIO] A2 with spec V1's amounts: receivables 434.00 debit, revenue 350.00 and VAT 84.00 credit; then a
        // receipt of 100.00 moves 100.00 from receivables to cash.
        var kernel = NewKernel();
        Post(kernel, Nov1, "SI-1", ("1200", 434.00m), ("3000", -350.00m), ("2410", -84.00m));
        Post(kernel, Nov1, "PR-1", ("1000", 100.00m), ("1200", -100.00m));

        var (rows, _) = await PageAsync(kernel, FinanceReadNames.AccountList);

        Assert.Equal(
            [100.00m, 334.00m, 0m, 0m, -84.00m, 0m, -350.00m, 0m],
            rows.Select(r => Amount(r, "balance")).ToArray());
    }

    [Fact]
    public async Task A3_the_balances_of_a_page_come_from_one_batched_ledger_read_and_no_explain_per_row()
    {
        var kernel = NewKernel();
        Post(kernel, Nov1, "SI-1", ("1200", 434.00m), ("3000", -350.00m), ("2410", -84.00m));
        var counting = new CountingExplain(kernel.Explainer());

        var (rows, _) = await PageAsync(kernel, FinanceReadNames.AccountList, limit: 3, explain: counting);

        Assert.Equal(["1000", "1200", "1210"], rows.Select(r => Text(r, "no")).ToArray());
        var batch = Assert.Single(counting.AccountBatches);
        Assert.Equal(["1000", "1200", "1210"], batch.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(0, counting.Explains);
        Assert.Equal(434.00m, Amount(Row(rows, "1200"), "balance"));
    }

    [Fact]
    public async Task A4_pages_follow_each_other_in_number_order_without_gaps_or_duplicates()
    {
        var kernel = NewKernel();
        Given(kernel, [.. Enumerable.Range(0, 12).Select(i => (Command)NewAccount("50" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture), AccountCategory.Expense))]);
        var expected = Chart.Concat(Enumerable.Range(0, 12).Select(i => "50" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture))).Order(StringComparer.Ordinal).ToArray();

        var (first, next) = await PageAsync(kernel, FinanceReadNames.AccountList, limit: 7);
        Assert.NotNull(next);
        var all = await AllRowsAsync(kernel, FinanceReadNames.AccountList, limit: 7);

        Assert.Equal(expected.Take(7), first.Select(r => Text(r, "no")));
        Assert.Equal(expected, all.Select(r => Text(r, "no")).ToArray());
    }

    [Fact]
    public async Task A5_a_blocked_account_and_the_control_accounts_show_as_such()
    {
        var kernel = NewKernel();
        Given(kernel, new UpdateAccount(Id(), "1210", Blocked: true));

        var (rows, _) = await PageAsync(kernel, FinanceReadNames.AccountList);

        Assert.Equal(["1210"], rows.Where(r => Flag(r, "blocked")).Select(r => Text(r, "no")).ToArray());
        Assert.Equal(["1200", "2100"], rows.Where(r => !Flag(r, "directPosting")).Select(r => Text(r, "no")).ToArray());
    }

    // --- A6–A9: the record -------------------------------------------------------------------------------

    [Fact]
    public void A6_the_account_record_is_registered_on_the_account_stream_with_history_and_its_journal_lines()
    {
        var kernel = NewKernel();
        var record = Record(kernel, FinanceReadNames.Account);

        Assert.Equal(FinanceStreams.AccountCategory, record.Category);
        Assert.Equal(("name", "no"), (record.TitleField, record.NumberField));
        Assert.True(record.History, "The account record has a History tab (A7).");
        Assert.False(record.Journal, "An account is not a document: its lines are the related list, not a journal section.");
        var lines = Assert.Single(record.Related, r => r.Query == FinanceReadNames.AccountJournalLines);
        Assert.Equal("account", lines.Filter);
        Assert.Equal(("Journal lines", "Kanderead"), (lines.Labels["en"], lines.Labels["et"]));
    }

    [Fact]
    public async Task A6_the_account_record_shows_its_fields_and_the_same_balance_as_the_list_and_explain()
    {
        var kernel = NewKernel();
        Post(kernel, Nov1, "SI-1", ("1200", 434.00m), ("3000", -350.00m), ("2410", -84.00m));
        Given(kernel, new UpdateAccount(Id(), "1200", Name: "Trade receivables"));

        var (snapshot, values) = await AccountRecordAsync(kernel, "1200");
        var (rows, _) = await PageAsync(kernel, FinanceReadNames.AccountList);

        Assert.Equal(FinanceStreams.Account(Company, "1200"), snapshot.Stream);
        Assert.Equal(2L, snapshot.Version);
        Assert.Equal(("1200", "Trade receivables", "asset"), (Text(values, "no"), Text(values, "name"), Text(values, "category")));
        Assert.Equal((false, false), (Flag(values, "directPosting"), Flag(values, "blocked")));
        Assert.Equal(434.00m, Amount(values, "balance"));
        Assert.Equal(Amount(Row(rows, "1200"), "balance"), Amount(values, "balance"));
        Assert.Equal(await ExplainedBalanceAsync(kernel, "1200"), Amount(values, "balance"));
    }

    [Fact]
    public async Task A6_an_unknown_account_or_another_companys_account_is_not_found()
    {
        var kernel = NewKernel();
        var record = Record(kernel, FinanceReadNames.Account);

        Assert.Null(await record.Read(Scope(kernel), "9999", Ct));
        Assert.Null(await record.Read(Scope(kernel), "0500", Ct));
    }

    [Fact]
    public async Task A7_history_shows_the_creation_the_rename_and_the_block_as_field_changes()
    {
        var kernel = NewKernel();
        Given(kernel, new UpdateAccount(Id(), "1210", Name: "Doubtful debts"));
        Given(kernel, new UpdateAccount(Id(), "1210", Blocked: true));
        var (snapshot, values) = await AccountRecordAsync(kernel, "1210");

        var history = await kernel.Explainer().GetHistoryAsync(TestContexts.Default, new HistoryRequest(snapshot.Stream), Ct);

        Assert.True(Flag(values, "blocked"));
        Assert.Equal(["account.create", "account.update", "account.update"], history.Changes.Select(c => c.CommandName).ToArray());
        Assert.Contains(new FieldChange("name", "Doubtful receivables", "Doubtful debts"), history.Changes[1].Fields);
        var blocked = Assert.Single(history.Changes[2].Fields, f => f.Field == "blocked");
        Assert.Equal(("false", "true"), (blocked.Before?.ToLowerInvariant(), blocked.After?.ToLowerInvariant()));
    }

    [Fact]
    public async Task A8_an_accounts_journal_lines_come_newest_posting_first_with_their_fields()
    {
        // [SCENARIO] D3 is back-dated (1 Feb) but posted after D2 (5 Mar): newest posting first is posting order
        // (open question 2). D4 has two lines on 1000; they keep their order within the entry.
        var kernel = NewKernel();
        Post(kernel, new DateOnly(2026, 1, 10), "D1", ("1000", 100.00m), ("2800", -100.00m));
        Post(kernel, new DateOnly(2026, 3, 5), "D2", ("1000", 50.00m), ("3000", -50.00m));
        Post(kernel, new DateOnly(2026, 2, 1), "D3", ("4000", 30.00m), ("1000", -30.00m));
        Post(kernel, new DateOnly(2026, 4, 1), "D4", ("1000", 10.00m), ("1000", 5.00m), ("3000", -15.00m));

        var lines = await LinesOfAsync(kernel, "1000");
        var (_, values) = await AccountRecordAsync(kernel, "1000");

        Assert.Equal(["D4", "D4", "D3", "D2", "D1"], lines.Select(l => Text(l, "documentNo")).ToArray());
        Assert.Equal([10.00m, 5.00m, 0m, 50.00m, 100.00m], lines.Select(l => Amount(l, "debit")).ToArray());
        Assert.Equal([0m, 0m, 30.00m, 0m, 0m], lines.Select(l => Amount(l, "credit")).ToArray());
        Assert.Equal("2026-02-01", Text(lines[2], "postingDate"));
        Assert.Equal("D3 1000", Text(lines[2], "description"));
        Assert.Equal(135.00m, lines.Sum(Net));
        Assert.Equal(lines.Sum(Net), Amount(values, "balance"));
        Assert.Equal(["D4", "D2"], (await LinesOfAsync(kernel, "3000")).Select(l => Text(l, "documentNo")).ToArray());
    }

    [Fact]
    public async Task A8_an_accounts_journal_lines_page_without_gaps_or_duplicates()
    {
        var kernel = NewKernel();
        for (var i = 1; i <= 7; i++)
        {
            Post(kernel, new DateOnly(2026, i, 1), "D" + i, ("1000", i), ("3000", -i));
        }

        var (first, next) = await PageAsync(kernel, FinanceReadNames.AccountJournalLines, new Dictionary<string, string> { ["account"] = "1000" }, limit: 3);
        var paged = await LinesOfAsync(kernel, "1000", limit: 3);

        Assert.NotNull(next);
        Assert.Equal(["D7", "D6", "D5"], first.Select(l => Text(l, "documentNo")).ToArray());
        Assert.Equal(["D7", "D6", "D5", "D4", "D3", "D2", "D1"], paged.Select(l => Text(l, "documentNo")).ToArray());
        Assert.Equal(28m, paged.Sum(Net));
        Assert.Contains("account", Query(kernel, FinanceReadNames.AccountJournalLines).Filters);
    }

    [Fact]
    public void A9_the_record_offers_edit_prefilled_from_the_record_with_its_version()
    {
        var kernel = NewKernel();

        var edit = Assert.Single(Record(kernel, FinanceReadNames.Account).Actions, a => a.Command == "account.update");

        Assert.Equal("$self", edit.Prefill["no"]);
        Assert.Equal("$version", edit.Prefill["expectedVersion"]);
        Assert.Equal(("name", "category", "directPosting", "blocked"), (edit.Prefill["name"], edit.Prefill["category"], edit.Prefill["directPosting"], edit.Prefill["blocked"]));
        Assert.NotNull(edit.Labels);
        Assert.Equal(("Edit", "Muuda"), (edit.Labels["en"], edit.Labels["et"]));
    }

    [Fact]
    public void A9_an_edit_of_a_version_someone_else_changed_is_refused()
    {
        var result = WithCompany()
            .GivenExecuted(new CreateAccount(Id(), "1210", "Doubtful receivables", AccountCategory.Asset))
            .GivenExecuted(new UpdateAccount(Id(), "1210", Name: "Doubtful debts"))
            .When(new UpdateAccount(Id(), "1210", Blocked: true, ExpectedVersion: 1));

        Assert.Equal("expectedVersion", Error(result, FinanceErrors.AccountVersionConflict).Field);
    }

    // --- A10: the screen ---------------------------------------------------------------------------------

    [Fact]
    public void A10_finance_ships_the_chart_of_accounts_grid_over_the_account_list()
    {
        var kernel = NewKernel();
        var views = kernel.Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

        var view = views[FinanceReadNames.AccountList];
        var list = Query(kernel, FinanceReadNames.AccountList);

        Assert.Equal(("grid", FinanceReadNames.AccountList), (view.GetProperty("kind").GetString(), view.GetProperty("query").GetString()));
        Assert.Equal(("Chart of accounts", "Kontoplaan"), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        Assert.Equal(
            ["no", "name", "category", "blocked", "directPosting", "balance"],
            view.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("field").GetString()).ToArray());
        Assert.Equal((FinanceReadNames.Account, ReadScopeKind.Company), (list.Entity, list.Scope));
    }

    [Fact]
    public void A10_changing_an_account_picks_it_from_the_account_lookup()
    {
        var no = typeof(UpdateAccount).GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters().Single(p => p.Name == "No");

        Assert.Equal(FinanceReadNames.Account, no.GetCustomAttribute<ReferenceAttribute>()?.Entity);
    }

    // --- A17–A18: lookups --------------------------------------------------------------------------------

    [Fact]
    public async Task A17_the_account_lookup_offers_every_account_by_number_with_its_name_blocked_and_control_accounts_included()
    {
        var kernel = NewKernel();
        Given(kernel, new UpdateAccount(Id(), "1210", Blocked: true));
        var lookup = Lookup(kernel, FinanceReadNames.Account);

        var all = await lookup.Search(Scope(kernel), "", 100, Ct);
        var receiv = await lookup.Search(Scope(kernel), "RECEIV", 100, Ct);
        var byNumber = await lookup.Search(Scope(kernel), "24", 100, Ct);

        Assert.Equal(Chart, all.Select(o => o.Id).ToArray());
        Assert.Equal(new LookupOption("1200", "1200", "Receivables"), all.Single(o => o.Id == "1200"));
        Assert.Equal(["1200", "1210"], receiv.Select(o => o.Id).ToArray());
        Assert.Equal(["2410"], byNumber.Select(o => o.Id).ToArray());
        Assert.DoesNotContain(all, o => o.Id == "0500");
    }

    [Fact]
    public async Task A18_the_posting_account_lookup_offers_only_accounts_a_line_may_post_to()
    {
        var kernel = NewKernel();
        Given(kernel, new UpdateAccount(Id(), "1210", Blocked: true));
        var lookup = Lookup(kernel, FinanceReadNames.PostingAccount);

        var whileBlocked = await lookup.Search(Scope(kernel), "", 100, Ct);
        Given(kernel, new UpdateAccount(Id(), "1210", Blocked: false));
        var unblocked = await lookup.Search(Scope(kernel), "", 100, Ct);

        Assert.Equal(["1000", "2410", "2800", "3000", "4000"], whileBlocked.Select(o => o.Id).ToArray());
        Assert.Equal(new LookupOption("3000", "3000", "Revenue"), whileBlocked.Single(o => o.Id == "3000"));
        Assert.Equal(["1000", "1210", "2410", "2800", "3000", "4000"], unblocked.Select(o => o.Id).ToArray());
    }

    [Fact]
    public void A19_finance_registers_both_account_lookups()
    {
        var catalog = ModuleCatalog.Build([new FinanceModule()]);

        foreach (var entity in new[] { FinanceReadNames.Account, FinanceReadNames.PostingAccount })
        {
            var lookup = Assert.Single(catalog.Lookups, l => l.Entity == entity);
            Assert.Equal(typeof(FinanceModule).Assembly, lookup.Search.Method.DeclaringType?.Assembly);
        }
    }
}
