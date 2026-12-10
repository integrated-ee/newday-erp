using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec bank §2 (B10–B21): a statement is checked against its bank account and its own balances, imported once per
/// statement id and file, and its lines become bank entries with proposals. Importing posts nothing.
/// </summary>
public sealed class StatementImportTests
{
    private static BankEntryImported Imported(int line, BankStatementLine l, BankEntryProposal? proposal, Guid? duplicateOf = null, string statementId = S1Id) =>
        new(EntryId(statementId, line), Lhv, statementId, line, l.BookingDate, l.ValueDate, l.Amount, Eur, l.BankReference, l.EndToEndId,
            l.CounterpartyName, l.CounterpartyIban, l.Reference, l.RemittanceText, duplicateOf, proposal);

    private static BankEntryProposal ReceiveFromC(string rule, string documentNo, decimal amount) =>
        new(BankProposalKind.RecordReceived, rule, C, null, [new PaymentApplication(documentNo, amount)]);

    [Fact]
    public void B10_importing_S1_records_the_statement_and_one_open_entry_per_line_with_its_proposal_and_posts_nothing()
    {
        // [SCENARIO] B10, B11: the statement event first, then one entry event per line in order; proposals by the rules
        // of §3 (L1 by its structured reference, L2 by the reference token in its text, L3 by its end-to-end id, L4 none).
        var kernel = WithInvoicesAndPm1();
        var journal = kernel.Journal.Count;

        var result = Ok(kernel, P, S1());

        Assert.Equal(
            Json(new Event[]
            {
                new BankStatementImported(Lhv, S1Id, LhvIban, Eur, Nov1, Nov30, 1000.00m, 555.50m, 558.00m, 1002.50m, 4, BankStatementHash.Of(S1())),
                Imported(1, L1, ReceiveFromC(BankProposalRules.Reference, "SI-1", 434.00m)),
                Imported(2, L2, ReceiveFromC(BankProposalRules.RemittanceReference, "SI-2", 124.00m)),
                Imported(3, L3, new BankEntryProposal(BankProposalKind.LinkPayment, BankProposalRules.EndToEndId, null, "PM-1", [])),
                Imported(4, L4, null),
            }),
            Json(result.Events.Select(e => e.Event).ToArray()));
        Assert.Equal(
            new[] { BankStreams.Statement(Company, Lhv, S1Id), BankStreams.Entry(Company, E1), BankStreams.Entry(Company, E2), BankStreams.Entry(Company, E3), BankStreams.Entry(Company, E4) },
            result.Events.Select(e => e.Stream).ToArray());
        Assert.Empty(result.JournalEntries);
        Assert.Empty(result.Numbers);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.All(new[] { E1, E2, E3, E4 }, id => Assert.Equal(BankEntryStatus.Open, Entry(kernel, id).Status));
        Assert.Equal(Json(new BankStatementState(One<BankStatementImported>(result), false)), Json(kernel.State<BankStatementState>(BankStreams.Statement(Company, Lhv, S1Id))));
        Assert.Matches(HashFormat, One<BankStatementImported>(result).ContentHash);
    }

    private static readonly Regex HashFormat = new("^sha256:[0-9a-f]{64}$", RegexOptions.CultureInvariant);

    [Fact]
    public void B10_entry_ids_are_derived_from_company_account_statement_and_line_so_they_differ_per_line_and_tenant()
    {
        Assert.Equal(EntryId(S1Id, 1), BankEntries.Id(Tenant, Company, Lhv, S1Id, 1));
        Assert.Equal(4, new[] { E1, E2, E3, E4 }.Distinct().Count());
        Assert.NotEqual(E1, BankEntries.Id(new TenantId(Guid.NewGuid()), Company, Lhv, S1Id, 1));
        Assert.NotEqual(E1, EntryId(S2Id, 1));
        Assert.True(DerivedIds.IsReserved(E1));
    }

    [Theory]
    [InlineData("1431.49")]
    [InlineData("1431.51")]
    [InlineData("-1431.50")]
    public void B12_a_statement_whose_lines_do_not_lead_from_the_opening_to_the_closing_balance_is_refused(string closing)
    {
        // [SCENARIO] B12: 1000.00 + 434.00 − 2.50 = 1431.50.
        var kernel = WithInvoices();
        var statement = new ImportBankStatement(Id(), Lhv, LhvIban, S1Id, Nov1, Nov30, Eur, 1000.00m, decimal.Parse(closing, System.Globalization.CultureInfo.InvariantCulture), [Credit(434.00m), Debit(2.50m)]);

        var error = Refused(kernel, P, statement, BankErrors.StatementUnbalanced, "closingBalance");

        Assert.Contains("1431.50", error.Message, StringComparison.Ordinal);
        Assert.Null(kernel.State<BankStatementState>(BankStreams.Statement(Company, Lhv, S1Id)));
    }

    [Fact]
    public void B12_a_statement_that_balances_with_a_negative_closing_balance_is_accepted() =>
        Ok(WithInvoices(), P, Statement("NEG", 10.00m, Debit(25.00m)));

    [Fact]
    public void B13_the_same_statement_id_again_is_refused_and_a_retry_of_the_first_import_is_a_duplicate()
    {
        // [SCENARIO] B13: a new command with S1's id is refused; the first command retried returns its stored result.
        var kernel = WithInvoicesAndPm1();
        var first = S1();
        var original = Ok(kernel, P, first);
        var log = kernel.Log.Count;

        Refused(kernel, P, S1(), BankErrors.StatementDuplicate, "statementId");

        var retry = kernel.Execute(P, CommandPlan.Of(first));
        Assert.True(retry.Duplicate && retry.Committed, Json(retry.Errors));
        Assert.Equal(Json(original.Events), Json(retry.Events));
        Assert.Equal(log, kernel.Log.Count);
    }

    [Fact]
    public void B14_the_same_statement_under_another_statement_id_is_refused()
    {
        // [SCENARIO] B14: the import computes the content hash from the typed statement (open question 20), so S1's
        // content under another id is recognised; the error names the statement id (the command has no hash field).
        var kernel = WithInvoicesAndPm1();
        Given(kernel, P, S1());

        var error = Refused(kernel, P, S1() with { StatementId = S2Id }, BankErrors.StatementDuplicateFile, "statementId");

        Assert.Contains(S1Id, error.Message, StringComparison.Ordinal);
        Assert.Null(kernel.State<BankStatementState>(BankStreams.Statement(Company, Lhv, S2Id)));
    }

    [Fact]
    public void B14_the_same_statement_with_the_iban_spelled_differently_and_amounts_at_another_scale_is_still_refused() =>
        // Re-typing the IBAN or writing 434.0 for 434.00 does not make a statement new.
        Refused(
            WithS1(),
            P,
            S1() with
            {
                StatementId = S2Id,
                Iban = "ee36 7700 7710 0000 0001",
                OpeningBalance = 1000.0m,
                Lines = [L1 with { Amount = 434.0m }, L2, L3 with { Amount = -1000m }, L4],
            },
            BankErrors.StatementDuplicateFile,
            "statementId");

    [Fact]
    public void B14_a_statement_that_differs_in_one_line_field_is_its_own_statement() =>
        Ok(WithS1(), P, S1() with { StatementId = S2Id, Lines = [L1, L2, L3, L4 with { RemittanceText = "Teenustasu november" }] });

    [Fact]
    public void B14_after_voiding_the_statement_its_content_imports_again_under_another_id()
    {
        var kernel = WithS1();
        Given(kernel, P, new VoidBankStatement(Id(), Lhv, S1Id, "wrong id"));

        Ok(kernel, P, S1() with { StatementId = S2Id });
    }

    [Fact]
    public void B14_the_content_hash_ignores_the_command_id_statement_id_bank_account_iban_spelling_and_decimal_scale()
    {
        var hash = BankStatementHash.Of(S1());

        Assert.Matches(HashFormat, hash);
        Assert.Equal(hash, BankStatementHash.Of(S1(Guid.NewGuid())));
        Assert.Equal(hash, BankStatementHash.Of(S1() with { StatementId = S2Id, BankAccount = "SEB", Iban = "ee36 7700 7710 0000 0001" }));
        Assert.Equal(hash, BankStatementHash.Of(S1() with { OpeningBalance = 1000m, ClosingBalance = 555.5m, Lines = [L1 with { Amount = 434m }, L2, L3, L4 with { Amount = -2.5m }] }));
    }

    [Fact]
    public void B14_the_upload_and_the_import_hash_a_statement_alike()
    {
        // The upload reports per statement the hash the import computes and de-duplicates by.
        var s1 = S1();
        var read = new BankStatementData(s1.Iban, s1.StatementId, s1.FromDate, s1.ToDate, s1.Currency, s1.OpeningBalance, s1.ClosingBalance, s1.Lines);

        Assert.Equal(BankStatementHash.Of(s1), BankStatementHash.Of(read));
    }

    public static TheoryData<string> ContentChanges { get { var data = new TheoryData<string>(); foreach (var key in ContentChange.Keys) { data.Add(key); } return data; } }

    private static readonly Dictionary<string, Func<ImportBankStatement, ImportBankStatement>> ContentChange = new(StringComparer.Ordinal)
    {
        ["fromDate"] = s => s with { FromDate = Nov1.AddDays(1) },
        ["toDate"] = s => s with { ToDate = Nov30.AddDays(-1) },
        ["currency"] = s => s with { Currency = Usd },
        ["openingBalance"] = s => s with { OpeningBalance = 1000.01m },
        ["closingBalance"] = s => s with { ClosingBalance = 555.51m },
        ["lines (one less)"] = s => s with { Lines = [L1, L2, L3] },
        ["lines[0].bookingDate"] = s => s with { Lines = [L1 with { BookingDate = Nov12 }, L2, L3, L4] },
        ["lines[0].amount"] = s => s with { Lines = [L1 with { Amount = 434.01m }, L2, L3, L4] },
        ["lines[0].valueDate"] = s => s with { Lines = [L1 with { ValueDate = Nov12 }, L2, L3, L4] },
        ["lines[0].bankReference"] = s => s with { Lines = [L1 with { BankReference = "A9" }, L2, L3, L4] },
        ["lines[0].endToEndId"] = s => s with { Lines = [L1 with { EndToEndId = "E2E" }, L2, L3, L4] },
        ["lines[0].counterpartyName"] = s => s with { Lines = [L1 with { CounterpartyName = "Other" }, L2, L3, L4] },
        ["lines[0].counterpartyIban"] = s => s with { Lines = [L1 with { CounterpartyIban = IbanA }, L2, L3, L4] },
        ["lines[0].reference"] = s => s with { Lines = [L1 with { Reference = "26" }, L2, L3, L4] },
        ["lines[0].remittanceText"] = s => s with { Lines = [L1 with { RemittanceText = "x" }, L2, L3, L4] },
    };

    [Theory]
    [MemberData(nameof(ContentChanges))]
    public void B14_any_change_of_the_statements_content_changes_its_hash(string field) =>
        Assert.NotEqual(BankStatementHash.Of(S1()), BankStatementHash.Of(ContentChange[field](S1())));

    [Fact]
    public void B14_the_same_statement_id_for_another_bank_account_is_its_own_statement()
    {
        var kernel = WithInvoicesAndPm1();
        Given(kernel, P, new CreateAccount(Id(), SecondBank, "Pank SEB", AccountCategory.Asset), NewLhv(code: "SEB", iban: SebIban, glAccount: SecondBank, bic: null, name: "SEB"), S1());

        Ok(kernel, P, new ImportBankStatement(Id(), "SEB", SebIban, S1Id, Nov1, Nov30, Eur, 0m, 0m, []));
    }

    [Fact]
    public void B15_a_line_whose_bank_reference_was_already_imported_for_the_account_becomes_a_duplicate_entry_without_proposal()
    {
        // [SCENARIO] B15: S2 repeats bank reference A4 (L4 of S1); it imports, its other line is open.
        var kernel = WithS1();
        var repeated = L4;
        var fresh = Credit(124.00m, reference: "26", bankRef: "A5", date: Nov30);

        var result = Ok(kernel, P, new ImportBankStatement(Id(), Lhv, LhvIban, S2Id, Nov30, Nov30, Eur, 555.50m, 677.00m, [repeated, fresh]));

        var entries = All<BankEntryImported>(result);
        Assert.Equal(2, entries.Length);
        Assert.Equal(E4, entries[0].DuplicateOf);
        Assert.Null(entries[0].Proposal);
        Assert.Null(entries[1].DuplicateOf);
        Assert.Equal(BankEntryStatus.Duplicate, Entry(kernel, EntryId(S2Id, 1)).Status);
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, EntryId(S2Id, 2)).Status);
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E4).Status);
    }

    [Fact]
    public void B15_a_duplicate_entry_can_never_be_matched()
    {
        var kernel = WithS1();
        Given(kernel, P, new ImportBankStatement(Id(), Lhv, LhvIban, S2Id, Nov30, Nov30, Eur, 555.50m, 553.00m, [L4]));

        Refused(kernel, P, Pay(2.50m, Nov30, bankEntryId: EntryId(S2Id, 1)), BankErrors.EntryNotOpen, "bankEntryId");
    }

    [Fact]
    public void B15_lines_without_a_bank_reference_are_never_duplicates()
    {
        var kernel = WithInvoices();
        Given(kernel, P, Statement("S-A", 0m, Credit(10.00m)));

        var result = Ok(kernel, P, Statement("S-B", 10.00m, Credit(10.00m)));

        Assert.Null(One<BankEntryImported>(result).DuplicateOf);
    }

    [Fact]
    public void B16_a_statement_for_another_iban_is_refused() =>
        Refused(WithInvoices(), P, S1() with { Iban = SebIban }, BankErrors.StatementIbanMismatch, "iban");

    [Fact]
    public void B16_the_iban_is_compared_without_spaces_and_case() =>
        Ok(WithInvoicesAndPm1(), P, S1() with { Iban = "ee36 7700 7710 0000 0001" });

    [Fact]
    public void B16_a_statement_in_another_currency_is_refused()
    {
        var kernel = WithInvoices();
        Given(kernel, P, new CreateCurrency(Id(), Usd, "US dollar", 2));

        Refused(kernel, P, S1() with { Currency = Usd }, BankErrors.StatementCurrencyMismatch, "currency");
    }

    [Fact]
    public void B17_an_unknown_bank_account_is_refused() =>
        Refused(WithInvoices(), P, S1() with { BankAccount = "NOPE" }, BankErrors.AccountNotFound, "bankAccount");

    [Fact]
    public void B17_a_blank_statement_id_is_refused() =>
        Refused(WithInvoices(), P, Statement(" ", 0m), BankErrors.StatementIdRequired, "statementId");

    [Fact]
    public void B17_from_after_to_is_refused() =>
        Refused(WithInvoices(), P, Statement("S", 0m) with { FromDate = Nov30, ToDate = Nov1 }, BankErrors.StatementDatesInvalid, "toDate");

    [Fact]
    public void B17_a_line_booked_outside_the_statement_dates_is_refused_on_its_field() =>
        Refused(WithInvoices(), P, Statement("S", 0m, Credit(5.00m), Credit(5.00m, date: Dec1)), BankErrors.StatementLineOutsidePeriod, "lines[1].bookingDate");

    [Theory]
    [InlineData("0")]
    [InlineData("10.001")]
    [InlineData("-0.005")]
    public void B17_a_line_of_zero_or_with_more_decimals_than_the_currency_is_refused(string amount)
    {
        var value = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture);

        Refused(WithInvoices(), P, Statement("S", 100.00m, Credit(1.00m), Credit(value)), BankErrors.StatementAmountInvalid, "lines[1].amount");
    }

    [Fact]
    public void B17_a_caller_cannot_supply_the_content_hash()
    {
        // [SCENARIO] B17 (open question 20): the hash is computed by the import, so a direct bank-statement.import over
        // REST or MCP can neither claim a fresh hash for a statement already imported nor take another statement's hash.
        Assert.DoesNotContain(typeof(ImportBankStatement).GetProperties(), p => p.Name.Contains("Hash", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void B18_a_statement_with_balances_only_is_accepted()
    {
        var kernel = WithInvoices();

        var result = Ok(kernel, P, Statement("EMPTY", 1000.00m));

        var imported = One<BankStatementImported>(result);
        Assert.Equal((0, 0m, 0m, 1000.00m), (imported.LineCount, imported.CreditTotal, imported.DebitTotal, imported.ClosingBalance));
        Assert.Empty(All<BankEntryImported>(result));
    }

    [Fact]
    public void B19_a_statement_of_a_closed_period_is_imported_because_importing_posts_nothing()
    {
        var kernel = WithInvoicesAndPm1();
        Given(kernel, P, new ClosePeriod(Id(), Nov1));

        var result = Ok(kernel, P, S1());

        Assert.Equal(4, All<BankEntryImported>(result).Length);
    }

    [Fact]
    public void B20_voiding_a_statement_without_matches_voids_its_entries_and_lets_it_be_imported_again()
    {
        // [SCENARIO] B20: the compensating command of an import.
        var kernel = WithS1();

        var voided = Ok(kernel, P, new VoidBankStatement(Id(), Lhv, S1Id, "wrong file"));

        Assert.Equal(new BankStatementVoided(Lhv, S1Id, "wrong file"), One<BankStatementVoided>(voided));
        Assert.Equal(new[] { E1, E2, E3, E4 }, All<BankEntryVoided>(voided).Select(e => e.EntryId).ToArray());
        Assert.All(new[] { E1, E2, E3, E4 }, id => Assert.Equal(BankEntryStatus.Void, Entry(kernel, id).Status));
        Assert.True(kernel.State<BankStatementState>(BankStreams.Statement(Company, Lhv, S1Id))!.Voided);

        var again = Ok(kernel, P, S1());
        Assert.Equal(4, All<BankEntryImported>(again).Length);
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E1).Status);
        Assert.False(kernel.State<BankStatementState>(BankStreams.Statement(Company, Lhv, S1Id))!.Voided);
    }

    [Fact]
    public void B20_a_void_entry_cannot_be_matched()
    {
        var kernel = WithS1();
        Given(kernel, P, new VoidBankStatement(Id(), Lhv, S1Id, "wrong file"));

        Refused(kernel, P, Receive(434.00m, reference: "13", bankEntryId: E1, applications: Apply("SI-1")), BankErrors.EntryNotOpen, "bankEntryId");
    }

    [Fact]
    public void B21_a_statement_with_a_matched_entry_cannot_be_voided_suggesting_unmatch()
    {
        // [SCENARIO] B21
        var kernel = WithS1();
        Given(kernel, P, Receive(434.00m, reference: "13", bankEntryId: E1, applications: Apply("SI-1")));

        var error = Refused(kernel, P, new VoidBankStatement(Id(), Lhv, S1Id, "wrong file"), BankErrors.StatementHasMatchedEntries, "statementId");

        Assert.Equal("bank-entry.unmatch", error.Suggestion?.Command);
    }

    [Fact]
    public void B21_void_needs_a_reason_once_and_an_existing_statement()
    {
        var kernel = WithS1();
        Refused(kernel, P, new VoidBankStatement(Id(), Lhv, S1Id, "  "), BankErrors.StatementReasonRequired, "reason");
        Refused(kernel, P, new VoidBankStatement(Id(), Lhv, "NOPE", "x"), BankErrors.StatementNotFound, "statementId");
        Given(kernel, P, new VoidBankStatement(Id(), Lhv, S1Id, "wrong file"));
        Refused(kernel, P, new VoidBankStatement(Id(), Lhv, S1Id, "again"), BankErrors.StatementAlreadyVoid, "statementId");
    }
}
