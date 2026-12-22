using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using static NewDay.Modules.Banking.Tests.BankPartsTestData;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// The line cap of the #787 erratum of docs/specs/slice-3/bank.md (decision 28) on the in-memory kernel: the import of
/// more than 500 lines is refused <c>bank-statement.too-many-lines</c> as its last check (B110), a statement of 500 lines
/// and its proposals fit the plan footprint bounds (B110, B114), parts imported one after another behave as one
/// statement would (B113, B115), and the statement balance's tie-break between parts (B122, B123).
/// </summary>
public sealed class BankLineCapTests
{
    private const string TooManyLinesMessage = "A bank statement imported in one command has at most 500 lines.";

    /// <summary>A kernel with the company, the pack and LHV (and <paramref name="more"/>) whose plans may touch at most <paramref name="limit"/> names.</summary>
    private static InMemoryKernel WithLimit(int limit, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules())) { MaxPlanFootprint = limit };
        Given(kernel, P, [NewCompany(), ApplyPack(), NewLhv(), .. more]);
        return kernel;
    }

    private static InMemoryKernel WithLhv() => NewKernel(null, NewLhv());

    /// <summary>Imports the parts in order, each its own plan (as the upload does); each must commit.</summary>
    private static ExecutionResult[] ImportParts(InMemoryKernel kernel, IEnumerable<BankStatementData> parts) =>
        [.. parts.Select(part => Ok(kernel, P, Import(part)))];

    // ---- B110: the cap ---------------------------------------------------------------------------------------------------

    [Fact]
    public void B110_BIG_is_refused_too_many_lines_and_not_plan_too_large_with_the_splitting_rule_in_the_suggestion()
    {
        // [SCENARIO] B110 (the kernel's default limit of 5,000: BIG in one plan would be 10,009 names).
        var kernel = WithLhv();

        // Refused simulates first, checks the simulation changed nothing and gave what the execution gives, and checks the
        // execution wrote nothing.
        var error = Refused(kernel, P, Import(Big()), BankErrors.StatementTooManyLines, "lines");

        Assert.Equal(TooManyLinesMessage, error.Message);
        Assert.Equal(("lines", "document-max-lines"), (error.Field, error.Rule));
        var arg = Assert.Single(error.Args ?? new Dictionary<string, string>());
        Assert.Equal(("max", "500"), (arg.Key, arg.Value));
        Assert.NotNull(error.Suggestion);
        Assert.Equal("bank-statement.import", error.Suggestion!.Command);
        Assert.StartsWith("Import it in parts of at most 500 lines", error.Suggestion.Reason, StringComparison.Ordinal);
        Assert.Contains("~", error.Suggestion.Reason, StringComparison.Ordinal);
        Assert.Contains("POST /bank/statements", error.Suggestion.Reason, StringComparison.Ordinal);

        var simulated = kernel.Simulate(P, CommandPlan.Of(Import(Big())));
        Assert.Equal(error, Assert.Single(simulated.Errors));
        Assert.DoesNotContain(simulated.Errors, e => e.Code == KernelErrorCodes.PlanTooLarge);
        Assert.Null(StatementOf(kernel, BigId));
        Assert.Empty(EntriesImported(kernel));
    }

    [Fact]
    public void B110_the_cap_is_the_only_error_of_a_statement_that_passes_every_other_check()
    {
        var result = WithLhv().Simulate(P, CommandPlan.Of(Import(Big())));

        var only = Assert.Single(result.Errors);
        Assert.Equal(BankErrors.StatementTooManyLines, only.Code);
    }

    [Fact]
    public void B110_BIG_with_the_closing_1250_01_gets_only_unbalanced()
    {
        var result = WithLhv().Simulate(P, CommandPlan.Of(Import(Big(closing: 1250.01m))));

        Assert.False(result.Succeeded);
        var only = Assert.Single(result.Errors);
        Assert.Equal((BankErrors.StatementUnbalanced, "closingBalance"), (only.Code, only.Field));
    }

    [Fact]
    public void B110_BIG_with_every_line_dated_1_Dec_gets_only_its_5000_line_errors_and_no_cap()
    {
        var kernel = WithLhv();

        var result = kernel.Simulate(P, CommandPlan.Of(Import(Big(change: (_, l) => l with { BookingDate = Dec1 }))));

        Assert.Equal(5000, result.Errors.Count);
        Assert.All(result.Errors, e => Assert.Equal(BankErrors.StatementLineOutsidePeriod, e.Code));
        Assert.Equal(Enumerable.Range(0, 5000).Select(i => $"lines[{i}].bookingDate"), result.Errors.Select(e => e.Field));
        Assert.DoesNotContain(result.Errors, e => e.Code is BankErrors.StatementTooManyLines or KernelErrorCodes.PlanTooLarge);
    }

    public static TheoryData<string> EarlierRefusals => ["blocked", "duplicate-id", "iban", "currency", "unknown-account", "dates", "blank-id"];

    [Theory]
    [MemberData(nameof(EarlierRefusals))]
    public void B110_a_statement_of_501_lines_with_another_error_gets_that_error_and_not_the_cap(string refusal)
    {
        // The cap is the last check of the block that runs only when no earlier check failed (bank.md "When it is reported").
        var kernel = WithLhv();
        var statement = Big("LHV-501", 501);
        if (refusal == "blocked")
        {
            Given(kernel, P, new UpdateBankAccount(Id(), Lhv, Blocked: true));
        }

        if (refusal == "duplicate-id")
        {
            Given(kernel, P, Import(Big("LHV-501", 2, prefix: "OTHER-")));
        }

        var command = refusal switch
        {
            "iban" => Import(statement) with { Iban = SebIban },
            "currency" => Import(statement) with { Currency = Usd },
            "unknown-account" => Import(statement, "NOPE"),
            "dates" => Import(statement) with { FromDate = Nov30, ToDate = Nov1 },
            "blank-id" => Import(statement with { StatementId = " " }),
            _ => Import(statement),
        };
        var expected = refusal switch
        {
            "blocked" => BankErrors.AccountBlocked,
            "duplicate-id" => BankErrors.StatementDuplicate,
            "iban" => BankErrors.StatementIbanMismatch,
            "currency" => BankErrors.StatementCurrencyMismatch,
            "unknown-account" => BankErrors.AccountNotFound,
            "dates" => BankErrors.StatementDatesInvalid,
            _ => BankErrors.StatementIdRequired,
        };

        var result = kernel.Simulate(P, CommandPlan.Of(command));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == expected);
        Assert.DoesNotContain(result.Errors, e => e.Code == BankErrors.StatementTooManyLines);
    }

    [Fact]
    public void B110_with_a_footprint_limit_of_1020_a_statement_of_500_lines_commits_as_B10_and_one_of_501_lines_is_refused()
    {
        // The measured target of a 500-line plan whose lines read nothing for their proposals is 1,010 names.
        var kernel = WithLimit(1020);

        var refused = Refused(kernel, P, Import(Big("LHV-501", 501)), BankErrors.StatementTooManyLines, "lines");
        var result = Ok(kernel, P, Import(Big("LHV-500", 500, prefix: "F")));

        Assert.Equal(TooManyLinesMessage, refused.Message);
        var imported = One<BankStatementImported>(result);
        Assert.Equal(("LHV-500", 500, 0m, 250.00m - 125.00m), (imported.StatementId, imported.LineCount, imported.OpeningBalance, imported.ClosingBalance));
        Assert.Equal(500, All<BankEntryImported>(result).Length);
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, EntryId("LHV-500", 500)).Status);
    }

    // ---- B113 in memory ------------------------------------------------------------------------------------------------

    [Fact]
    public void B113_BIG_split_by_the_helper_imports_as_ten_plans_within_a_footprint_of_1020_in_memory()
    {
        // [SCENARIO] B113, the same in memory.
        var kernel = WithLimit(1020);
        var split = BankStatementParts.Split(Big(), 2);
        Assert.Empty(split.Errors);

        var results = ImportParts(kernel, split.Parts);

        Assert.Equal(10, results.Length);
        for (var j = 1; j <= 10; j++)
        {
            var result = results[j - 1];
            Assert.DoesNotContain(result.Errors, e => e.Code == KernelErrorCodes.PlanTooLarge);
            var imported = One<BankStatementImported>(result);
            Assert.Equal((PartId(BigId, j), 500, 125.00m * (j - 1), 125.00m * j, 250.00m, 125.00m), (imported.StatementId, imported.LineCount, imported.OpeningBalance, imported.ClosingBalance, imported.CreditTotal, imported.DebitTotal));
            Assert.Equal(BankStatementHash.Of(split.Parts[j - 1]), imported.ContentHash);
            Assert.Equal(500, All<BankEntryImported>(result).Length);
        }

        Assert.Equal(5000, EntriesImported(kernel).Select(e => e.EntryId).Distinct().Count());
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, BankEntries.Id(Tenant, Company, Lhv, "LHV-BIG-1~10", 500)).Status);
    }

    // ---- B114: a plan of 500 proposing lines ---------------------------------------------------------------------------

    [Fact]
    public void B114_a_statement_of_500_credits_with_structured_references_commits_within_a_footprint_of_2100_and_proposes_every_invoice()
    {
        // [SCENARIO] B114: about 4 names a line (entry, reference row, payment reference row, open item); the target is ~2,010.
        var kernel = WithLimit(2100, NewCustomer());
        var invoices = new List<(string No, string Reference)>();
        for (var i = 0; i < 500; i++)
        {
            var posted = kernel.Execute(P, CommandPlan.Of(new PostSalesInvoice(Id(), CustomerC, Nov5, [new SalesLine("Consulting", 1m, 10.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Exempt)])));
            Assert.True(posted.Committed && posted.Succeeded, Json(posted.Errors));
            var no = Assert.Single(posted.Numbers).Value;
            var item = Item(kernel, no);
            Assert.Equal(10.00m, item.Remaining);
            invoices.Add((no, item.Item.PaymentReference ?? throw new InvalidOperationException($"{no} has no payment reference.")));
        }

        var lines = invoices.Select((inv, i) => Credit(10.00m, reference: inv.Reference, bankRef: $"B{i + 1}")).ToArray();

        var result = Ok(kernel, P, Statement("LHV-REF-500", 0m, lines));

        var entries = All<BankEntryImported>(result);
        Assert.Equal(500, entries.Length);
        for (var i = 0; i < 500; i++)
        {
            var proposal = entries[i].Proposal;
            Assert.NotNull(proposal);
            Assert.Equal((BankProposalKind.RecordReceived, BankProposalRules.Reference), (proposal!.Kind, proposal.Rule));
            var application = Assert.Single(proposal.Applications);
            Assert.Equal((invoices[i].No, (decimal?)10.00m), (application.DocumentNo, application.Amount));
        }
    }

    // ---- B115: a bank reference repeated across parts ------------------------------------------------------------------

    [Fact]
    public void B115_line_4010_with_the_bank_reference_R10_is_a_duplicate_of_part_1s_line_10()
    {
        // [SCENARIO] B115 at the kernel: the parts the rule gives, imported one after another as the upload imports them.
        var kernel = WithLhv();
        var big = Big(change: (i, l) => i == 4010 ? l with { BankReference = "R10" } : l);

        ImportParts(kernel, ExpectedParts(big));

        var line = Entry(kernel, EntryId("LHV-BIG-1~9", 10));
        Assert.Equal(("R10", BankEntryStatus.Duplicate), (line.Entry.BankReference, line.Status));
        Assert.Equal(EntryId("LHV-BIG-1~1", 10), line.Entry.DuplicateOf);
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, EntryId("LHV-BIG-1~1", 10)).Status);
        Assert.Single(EntryStates(kernel), e => e.Status == BankEntryStatus.Duplicate);
    }

    // ---- B122, B123: void a part; the statement balance's tie-break ---------------------------------------------------

    [Fact]
    public async Task B122_voiding_part_3_and_importing_it_again_keeps_LHVs_statement_balance_at_part_10s_1250()
    {
        // [SCENARIO] B122 at the kernel.
        var kernel = WithLhv();
        var parts = ExpectedParts(Big());
        ImportParts(kernel, parts);
        await AssertStatementBalanceAsync(kernel, Nov30, 1250.00m, "LHV-BIG-1~10");

        var voided = Ok(kernel, P, new VoidBankStatement(Id(), Lhv, "LHV-BIG-1~3", "wrong file"));

        Assert.Equal(new BankStatementVoided(Lhv, "LHV-BIG-1~3", "wrong file"), One<BankStatementVoided>(voided));
        Assert.Equal(
            Enumerable.Range(1, 500).Select(i => EntryId("LHV-BIG-1~3", i)).Order(),
            All<BankEntryVoided>(voided).Select(e => e.EntryId).Order());
        Assert.All(Enumerable.Range(1, 10).Where(j => j != 3), j => Assert.False(StatementOf(kernel, PartId(BigId, j))!.Voided));
        Assert.True(StatementOf(kernel, "LHV-BIG-1~3")!.Voided);

        // The upload again: every other part is a duplicate by id, part 3 imports again.
        foreach (var part in parts.Where(p => p.StatementId != "LHV-BIG-1~3"))
        {
            Refused(kernel, P, Import(part), BankErrors.StatementDuplicate, "statementId");
        }

        Ok(kernel, P, Import(parts[2]));

        Assert.False(StatementOf(kernel, "LHV-BIG-1~3")!.Voided);
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, EntryId("LHV-BIG-1~3", 1)).Status);

        // Part 3 is now the statement imported last, yet of the parts of LHV-BIG-1 ending 30 Nov, part 10 is the highest.
        await AssertStatementBalanceAsync(kernel, Nov30, 1250.00m, "LHV-BIG-1~10");
    }

    [Fact]
    public async Task B122_with_part_10_voided_instead_the_statement_balance_is_part_9s_1125()
    {
        var kernel = WithLhv();
        ImportParts(kernel, ExpectedParts(Big()));

        Ok(kernel, P, new VoidBankStatement(Id(), Lhv, "LHV-BIG-1~10", "wrong file"));

        await AssertStatementBalanceAsync(kernel, Nov30, 1125.00m, "LHV-BIG-1~9");
    }

    [Fact]
    public async Task B123_the_record_of_part_3_has_its_500_lines_and_balances_and_the_list_sorts_parts_by_id_as_text()
    {
        // [SCENARIO] B123 at the kernel's record read (the route is in BankUploadPartsTests).
        var kernel = WithLhv();
        ImportParts(kernel, ExpectedParts(Big()));

        var snapshot = await BankReads.ReadAsync(kernel, BankReadNames.Statement, "LHV:LHV-BIG-1~3");

        Assert.NotNull(snapshot);
        Assert.Equal(BankStreams.Statement(Company, Lhv, "LHV-BIG-1~3"), snapshot!.Stream);
        Assert.Equal($"bank.statement/{Company.Value:D}:LHV:LHV-BIG-1~3", snapshot.Stream.ToString());
        var view = Assert.IsType<BankStatementView>(snapshot.Values);
        Assert.Equal(("LHV-BIG-1~3", 500, 250.00m, 375.00m), (view.StatementId, view.LineCount, view.OpeningBalance, view.ClosingBalance));

        // Parts of one end date sort by id as text (~10 next to ~1, not after ~9): cosmetic. The spec lists ~1, ~10, ~2 …; the
        // list's default order (-toDate) breaks ties in one direction, so either direction of text order is accepted.
        var rows = await BankReads.AllAsync<BankStatementListRow>(kernel, BankReadNames.StatementList, ("bankAccount", Lhv));
        string[] asText = ["LHV-BIG-1~1", "LHV-BIG-1~10", "LHV-BIG-1~2", "LHV-BIG-1~3", "LHV-BIG-1~4", "LHV-BIG-1~5", "LHV-BIG-1~6", "LHV-BIG-1~7", "LHV-BIG-1~8", "LHV-BIG-1~9"];
        var shown = rows.Select(r => r.StatementId).ToArray();
        Assert.True(shown.SequenceEqual(asText) || shown.SequenceEqual(asText.Reverse()), "By id as text: " + string.Join(", ", shown));
    }

    // ---- the tie-break: what is a part ---------------------------------------------------------------------------------

    /// <summary>Imports a one-line statement <paramref name="id"/> of LHV closing at <paramref name="closing"/> on <paramref name="to"/> (30 Nov unless given).</summary>
    private static void ImportEnding(InMemoryKernel kernel, string id, decimal closing, DateOnly? to = null) =>
        Given(kernel, P, Statement(id, closing - 1.00m, Credit(1.00m, bankRef: "T-" + id)) with { ToDate = to ?? Nov30 });

    [Fact]
    public async Task Tie_break_of_the_parts_of_one_base_the_highest_part_number_wins_not_the_last_imported_nor_the_highest_text()
    {
        // ~3 is imported last and sorts after ~10 as text; part 10 is the highest number.
        var kernel = WithLhv();
        ImportEnding(kernel, "Q~2", 20.00m);
        ImportEnding(kernel, "Q~10", 100.00m);
        ImportEnding(kernel, "Q~3", 30.00m);

        await AssertStatementBalanceAsync(kernel, Nov30, 100.00m, "Q~10");
    }

    [Fact]
    public async Task Tie_break_a_part_is_split_at_the_last_tilde()
    {
        // X~1~5 is part 5 of base X~1; X~1~7 is part 7 of the same base.
        var kernel = WithLhv();
        ImportEnding(kernel, "X~1~7", 70.00m);
        ImportEnding(kernel, "X~1~5", 50.00m);

        await AssertStatementBalanceAsync(kernel, Nov30, 70.00m, "X~1~7");
    }

    [Fact]
    public async Task Tie_break_a_void_part_is_skipped_for_the_next_highest_part_of_the_base()
    {
        var kernel = WithLhv();
        ImportEnding(kernel, "H~4", 40.00m);
        ImportEnding(kernel, "H~9", 90.00m);
        ImportEnding(kernel, "H~2", 20.00m);
        Given(kernel, P, new VoidBankStatement(Id(), Lhv, "H~9", "wrong file"));

        await AssertStatementBalanceAsync(kernel, Nov30, 40.00m, "H~4");
    }

    [Fact]
    public async Task Tie_break_only_parts_of_the_same_base_compete()
    {
        var kernel = WithLhv();
        ImportEnding(kernel, "B~9", 90.00m);
        ImportEnding(kernel, "A~2", 20.00m);

        await AssertStatementBalanceAsync(kernel, Nov30, 20.00m, "A~2");
    }

    [Fact]
    public async Task Tie_break_the_latest_end_date_comes_before_any_part_number()
    {
        var kernel = WithLhv();
        ImportEnding(kernel, "E~2", 20.00m);
        ImportEnding(kernel, "E~10", 100.00m, new DateOnly(2026, 11, 29));

        await AssertStatementBalanceAsync(kernel, Nov30, 20.00m, "E~2");
    }

    [Theory]
    [InlineData("A~01")]
    [InlineData("A~0")]
    [InlineData("A~")]
    [InlineData("A~2b")]
    [InlineData("A")]
    public async Task Tie_break_an_id_that_is_not_a_part_keeps_todays_rule_the_one_imported_last(string id)
    {
        // A part's number is [1-9][0-9]* after the last '~' to the end of the id: A~0, A~01, A~ and A~2b are not parts.
        var kernel = WithLhv();
        ImportEnding(kernel, "A~10", 100.00m);
        ImportEnding(kernel, id, 1.00m);

        await AssertStatementBalanceAsync(kernel, Nov30, 1.00m, id);
    }
}
