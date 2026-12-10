using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec docs/specs/bank-web.md §1 (BW1–BW19): an open bank entry is cleared by posting it to G/L accounts with
/// <c>bank-entry.post-to-account</c>: one journal entry numbered BP-n on the booking date, the bank's G/L account against
/// the contra lines, VAT by the purchase rules, splits that sum to the entry. Every scenario runs through
/// <see cref="BankTestData.Exec"/>, so the simulation equals the execution and writes nothing.
/// </summary>
public sealed class PostToAccountTests
{
    [Fact]
    public void BW1_estonian_pack_version_11_adds_the_bank_posting_series_BP()
    {
        // [SCENARIO] BW1
        var kernel = WithParties();

        Assert.True(EstonianSetup.Version >= 11, $"pack version {EstonianSetup.Version}: BP came with version 11");
        var series = kernel.Find(BankNumberSeries.Posting);
        Assert.NotNull(series);
        Assert.Equal("BP", BankNumberSeries.Posting);
    }

    [Fact]
    public void BW2_a_bank_fee_posts_to_the_financial_costs_account_under_BP_1_on_the_booking_date()
    {
        // [SCENARIO] BW2
        var kernel = WithS1();

        var result = Ok(kernel, P, Post(E4, To(FinancialCosts)));

        Assert.Equal("BP-1", Assert.Single(result.Numbers).Value);
        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal((Nov30, "BP-1", "BP-1"), (entry.PostingDate, entry.DocumentNo, entry.Description));
        Assert.Equal(new[] { (BankGl, -2.50m, (string?)"BP-1"), (FinancialCosts, 2.50m, "BP-1 Finantskulud") }, Lines(result));
        Assert.All(entry.Lines, l => Assert.Null(l.Party));

        // Decimals compare by value (record equality), so 0 and 0.00 are the same tax.
        var posted = One<BankEntryPostedToAccount>(result);
        Assert.Equal(
            (E4, "BP-1", Nov30, Lhv, BankGl, -2.50m, Eur, 1m, (PartyRef?)null),
            (posted.EntryId, posted.PostingNo, posted.PostingDate, posted.BankAccount, posted.GlAccount, posted.Amount, posted.Currency, posted.ExchangeRate, posted.Party));
        Assert.Equal(new PostedBankEntryLine(FinancialCosts, -2.50m, -2.50m, 0m, null, 0m, null, null), Assert.Single(posted.Lines));
        Assert.Empty(posted.TaxLines);
        Assert.Contains(result.Events, e => e.Stream == BankStreams.Entry(Company, E4) && e.Event is BankEntryPostedToAccount);

        var state = Entry(kernel, E4);
        Assert.Equal((BankEntryStatus.Posted, (string?)"BP-1", (string?)null), (state.Status, state.PostingNo, state.PaymentNo));
    }

    [Fact]
    public void BW2_simulating_previews_BP_1_and_draws_nothing_so_the_real_posting_gets_BP_1()
    {
        // [SCENARIO] BW2 / design rule 3: the simulation shows the number it would draw and leaves the series alone.
        var kernel = WithS1();
        var command = Post(E4, To(FinancialCosts));

        var simulated = kernel.Simulate(P, CommandPlan.Of(command));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal("BP-1", Assert.Single(simulated.Numbers).Value);
        Assert.Equal(0L, kernel.LastSequence(Company, BankNumberSeries.Posting));
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E4).Status);
        Assert.Equal("BP-1", Assert.Single(Ok(kernel, P, command).Numbers).Value);
    }

    [Fact]
    public void BW3_a_card_purchase_with_vat_included_splits_into_net_expense_and_deductible_vat()
    {
        // [SCENARIO] BW3: 12.40 at 24 % = 10.00 + 2.40, the tax date is the booking date.
        var kernel = WithS9();

        var result = Ok(kernel, P, Post(EM1, To(OperatingExpenses, description: "Lõuna kliendiga", tax: Standard)));

        Assert.Equal(
            new[] { (BankGl, -12.40m, (string?)"BP-1"), (OperatingExpenses, 10.00m, "Lõuna kliendiga"), (VatDeductible, 2.40m, "BP-1 Standardmäär 24%") },
            Lines(result));
        var vat = Assert.Single(result.JournalEntries.Single().Lines, l => l.Account == VatDeductible);
        Assert.True(vat.TaxDate is null || vat.TaxDate == Nov15, "The tax date is the booking date (null on a line means the posting date).");
        Assert.Equal(Nov15, result.JournalEntries.Single().PostingDate);

        var posted = One<BankEntryPostedToAccount>(result);
        Assert.Equal(new PostedBankEntryLine(OperatingExpenses, -12.40m, -10.00m, -2.40m, Standard, 24m, "Lõuna kliendiga", null), Assert.Single(posted.Lines));
        Assert.Equal(
            new PostedBankEntryTaxLine(Standard, TaxTreatment.Normal, 24m, Nov15, 10.00m, 2.40m, 10.00m, 2.40m, VatDeductible, null),
            Assert.Single(posted.TaxLines));
    }

    [Fact]
    public void BW4_vat_is_rounded_per_line_then_summed_so_a_split_can_differ_from_one_line()
    {
        // [SCENARIO] BW4: 3.33 → 0.64, 3.33 → 0.64, 5.74 → 1.11: one 1310 line of 2.39 (one line of 12.40 would give 2.40).
        var kernel = WithS9();

        var result = Ok(kernel, P, Post(EM1, To(OperatingExpenses, -3.33m, tax: Standard), To(OperatingExpenses, -3.33m, tax: Standard), To(OperatingExpenses, -5.74m, tax: Standard)));

        Assert.Equal(
            new[] { (BankGl, -12.40m), (OperatingExpenses, 2.69m), (OperatingExpenses, 2.69m), (OperatingExpenses, 4.63m), (VatDeductible, 2.39m) },
            Lines(result).Select(l => (l.Account, l.Amount)).ToArray());
        var tax = Assert.Single(One<BankEntryPostedToAccount>(result).TaxLines);
        Assert.Equal((10.01m, 2.39m), (tax.Base, tax.Tax));
    }

    [Fact]
    public void BW4_ten_euros_at_24_percent_is_1_94_vat_and_one_cent_has_no_vat_line()
    {
        // [SCENARIO] BW4: 10.00 × 24 / 124 = 1.9355 → 1.94 (half away from zero); 0.01 → 0.0019 → 0.00, no zero line.
        var kernel = WithParties();
        Given(kernel, P, Statement("LHV-ROUND", 100.00m, Debit(10.00m, bankRef: "R1"), Debit(0.01m, bankRef: "R2")));

        var ten = Ok(kernel, P, Post(EntryId("LHV-ROUND", 1), To(OperatingExpenses, tax: Standard)));
        var cent = Ok(kernel, P, Post(EntryId("LHV-ROUND", 2), To(OperatingExpenses, tax: Standard)));

        Assert.Equal(new[] { (BankGl, -10.00m), (OperatingExpenses, 8.06m), (VatDeductible, 1.94m) }, Lines(ten).Select(l => (l.Account, l.Amount)).ToArray());
        Assert.Equal(new[] { (BankGl, -0.01m), (OperatingExpenses, 0.01m) }, Lines(cent).Select(l => (l.Account, l.Amount)).ToArray());
        var centTax = Assert.Single(One<BankEntryPostedToAccount>(cent).TaxLines);
        Assert.Equal((0.01m, 0.00m), (centTax.Base, centTax.Tax));
    }

    [Fact]
    public void BW5_a_reverse_charged_card_purchase_self_assesses_the_vat_on_top()
    {
        // [SCENARIO] BW5: as purchases P27: 1310 debit and 2411 credit 6.00; the bank moves only 25.00.
        var kernel = WithS9();

        var result = Ok(kernel, P, Post(EM5, To(OperatingExpenses, tax: ReverseCharge)));

        const string vatText = "BP-1 Pöördmaksustatav ost (teenused välismaalt) 24%";
        Assert.Equal(
            new[] { (BankGl, -25.00m, (string?)"BP-1"), (OperatingExpenses, 25.00m, "BP-1 Mitmesugused tegevuskulud"), (VatDeductible, 6.00m, vatText), (VatSelfAssessed, -6.00m, vatText) },
            Lines(result));
        Assert.Equal(
            new PostedBankEntryTaxLine(ReverseCharge, TaxTreatment.ReverseCharge, 24m, Nov20, 25.00m, 6.00m, 25.00m, 6.00m, VatDeductible, VatSelfAssessed),
            Assert.Single(One<BankEntryPostedToAccount>(result).TaxLines));
    }

    [Fact]
    public void BW6_a_salary_payout_is_split_over_two_accounts_with_their_own_texts()
    {
        // [SCENARIO] BW6
        var kernel = WithS9();

        var result = Ok(kernel, P, Post(EM2, To(EmployeePayables, -1350.00m, "Palk november"), To(OperatingExpenses, -150.00m, "Kulude hüvitis")));

        Assert.Equal(
            new[] { (BankGl, -1500.00m, (string?)"BP-1"), (EmployeePayables, 1350.00m, "Palk november"), (OperatingExpenses, 150.00m, "Kulude hüvitis") },
            Lines(result));
        Assert.Equal(BankEntryStatus.Posted, Entry(kernel, EM2).Status);
    }

    [Fact]
    public void BW7_lines_that_do_not_sum_to_the_entry_are_refused_naming_both_sums()
    {
        // [SCENARIO] BW7
        var kernel = WithS9();

        var error = Refused(kernel, P, Post(EM2, To(EmployeePayables, -1350.00m), To(OperatingExpenses, -100.00m)), BankErrors.EntrySplitUnbalanced, "lines");

        Assert.Equal(("-1500.00", "-1450.00"), (error.Args!["expected"], error.Args!["actual"]));
        Refused(kernel, P, Post(EM2, To(EmployeePayables, -1400.00m)), BankErrors.EntrySplitUnbalanced, "lines");
        Assert.Equal(0L, kernel.LastSequence(Company, BankNumberSeries.Posting));
        Assert.Equal(BankEntryStatus.Open, Entry(kernel, EM2).Status);
    }

    [Fact]
    public void BW7_several_lines_each_need_an_amount_and_amounts_must_be_valid()
    {
        // [SCENARIO] BW7
        var kernel = WithS9();

        Refused(kernel, P, Post(EM2, To(EmployeePayables, -1350.00m), To(OperatingExpenses)), BankErrors.EntryLineAmountRequired, "lines[1].amount");
        Refused(kernel, P, Post(EM2, To(EmployeePayables, -1500.00m), To(OperatingExpenses, 0.00m)), BankErrors.EntryLineAmountInvalid, "lines[1].amount");
        Refused(kernel, P, Post(EM2, To(EmployeePayables, -1499.999m), To(OperatingExpenses, -0.001m)), BankErrors.EntryLineAmountInvalid, "lines[0].amount");
        Refused(kernel, P, Post(EM2), BankErrors.EntryNoLines, "lines");
    }

    [Fact]
    public void BW8_a_refund_inside_a_card_statement_line_is_a_line_of_the_other_sign_and_lines_stay_apart()
    {
        // [SCENARIO] BW8: −80.00 = a purchase of 100.00 and a refund of 20.00.
        var kernel = WithParties();
        Given(kernel, P, Statement("LHV-CARD", 500.00m, Debit(80.00m, bankRef: "K1")));

        var result = Ok(kernel, P, Post(EntryId("LHV-CARD", 1), To(OperatingExpenses, -100.00m), To(OperatingExpenses, 20.00m)));

        Assert.Equal(new[] { (BankGl, -80.00m), (OperatingExpenses, 100.00m), (OperatingExpenses, -20.00m) }, Lines(result).Select(l => (l.Account, l.Amount)).ToArray());
    }

    [Fact]
    public void BW9_a_tax_prepayment_posts_to_1350_and_interest_to_financial_income()
    {
        // [SCENARIO] BW9
        var kernel = WithS9();

        var tax = Ok(kernel, P, Post(EM3, To(TaxPrepayment)));
        var interest = Ok(kernel, P, Post(EM4, To(FinancialIncome)));

        Assert.Equal(new[] { (BankGl, -700.00m), (TaxPrepayment, 700.00m) }, Lines(tax).Select(l => (l.Account, l.Amount)).ToArray());
        Assert.Equal(new[] { (BankGl, 0.35m), (FinancialIncome, -0.35m) }, Lines(interest).Select(l => (l.Account, l.Amount)).ToArray());
        Assert.Equal(("BP-1", "BP-2"), (Entry(kernel, EM3).PostingNo, Entry(kernel, EM4).PostingNo));
    }

    [Theory]
    [InlineData(EstonianAccounts.Receivables, "payment.record-received")]
    [InlineData(EstonianAccounts.Payables, "payment.record-made")]
    [InlineData(EstonianAccounts.VatPayable, null)]
    [InlineData(EstonianAccounts.VatDeductible, null)]
    [InlineData(EstonianAccounts.ReverseChargeVatPayable, null)]
    public void BW10_control_and_vat_accounts_are_refused(string account, string? suggestion)
    {
        // [SCENARIO] BW10: money for receivables or payables goes through the payment commands; VAT through taxCategory.
        // L1 is money in (receivables suggest a payment received); L4 money out.
        var kernel = WithS1();
        var entry = account == EstonianAccounts.Receivables ? E1 : E4;

        var error = Refused(kernel, P, Post(entry, To(account)), BankErrors.EntryControlAccount, "lines[0].account");

        Assert.Equal(account, error.Args!["account"]);
        Assert.Equal(suggestion, error.Suggestion?.Command);
    }

    [Fact]
    public void BW10_the_setup_decides_what_is_a_control_account_not_the_direct_posting_flag()
    {
        // [SCENARIO] BW10 (as month-end G8): 1300 allows direct posting; once a customer posting group names it, it is refused.
        var kernel = WithS1();
        Ok(kernel, P, Post(E4, To("1300")));
        Given(kernel, P, Reverse(E4, Nov30), new CreateCustomerPostingGroup(Id(), "EXPORT2", "Export 2", "1300"));

        Refused(kernel, P, Post(E4, To("1300")), BankErrors.EntryControlAccount, "lines[0].account");
    }

    [Fact]
    public void BW11_finance_account_rules_apply_to_each_line()
    {
        // [SCENARIO] BW11
        var kernel = WithS1();
        Given(kernel, P, new CreateAccount(Id(), "4999", "Suletud kulu", AccountCategory.Expense), new UpdateAccount(Id(), "4999", Blocked: true));
        Given(kernel, P, new CreateAccount(Id(), "4998", "Koondkonto", AccountCategory.Expense, DirectPosting: false));

        Refused(kernel, P, Post(E4, To("1999")), FinanceErrors.AccountNotFound, "lines[0].account");
        Refused(kernel, P, Post(E4, To("4999")), FinanceErrors.AccountBlocked, "lines[0].account");
        Refused(kernel, P, Post(E4, To("4998")), FinanceErrors.AccountNoDirectPosting, "lines[0].account");
    }

    [Fact]
    public void BW12_an_unknown_tax_category_or_dimension_value_is_refused_on_its_line()
    {
        // [SCENARIO] BW12
        var kernel = WithS9();
        Given(kernel, P, new CreateDimension(Id(), "DEPT", "Department"), new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"));

        Refused(kernel, P, Post(EM1, To(OperatingExpenses, tax: "NOPE")), FinanceErrors.TaxCategoryNotFound, "lines[0].taxCategory");
        Refused(kernel, P, Post(EM1, To(OperatingExpenses, null, null, null, new DimensionValueRef("DEPT", "NOPE"))), FinanceErrors.DimensionValueNotFound, "lines[0].dimensions[0]");
    }

    [Fact]
    public void BW12_dimensions_go_on_the_contra_line_only()
    {
        // [SCENARIO] BW12 (as month-end G4)
        var kernel = WithS9();
        Given(kernel, P, new CreateDimension(Id(), "DEPT", "Department"), new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"), new SetGlobalDimensions(Id(), "DEPT", null, null, null));

        var result = Ok(kernel, P, Post(EM1, To(OperatingExpenses, null, null, Standard, new DimensionValueRef("DEPT", "SALES"))));

        var lines = result.JournalEntries.Single().Lines;
        var contra = Assert.Single(lines, l => l.Account == OperatingExpenses);
        Assert.Equal("SALES", contra.Dimensions.Global1);
        Assert.NotEqual(0L, contra.Dimensions.DimensionSetId);
        Assert.All(lines.Where(l => l.Account != OperatingExpenses), l => Assert.Equal(Dimensions.None, l.Dimensions));
    }

    [Fact]
    public async Task BW13_a_party_is_kept_on_the_event_and_never_on_a_journal_line()
    {
        // [SCENARIO] BW13: a party on a line would count in the party's balance (party balances sum every line naming it).
        var kernel = WithS9();
        var balanceBefore = (await kernel.SummarizePartyBalancesAsync(Tenant, Company, [V], Ct)).GetValueOrDefault(V);

        var result = Ok(kernel, P, new PostBankEntryToAccount(Id(), EM1, [To(OperatingExpenses, tax: Standard)], VendorId: VendorV));

        Assert.Equal(V, One<BankEntryPostedToAccount>(result).Party);
        Assert.All(result.JournalEntries.SelectMany(e => e.Lines), l => Assert.Null(l.Party));
        Assert.Equal(balanceBefore, (await kernel.SummarizePartyBalancesAsync(Tenant, Company, [V], Ct)).GetValueOrDefault(V));

        var withCustomer = Ok(kernel, P, new PostBankEntryToAccount(Id(), EM4, [To(FinancialIncome)], CustomerId: CustomerC));
        Assert.Equal(C, One<BankEntryPostedToAccount>(withCustomer).Party);
    }

    [Fact]
    public void BW13_both_parties_or_an_unknown_vendor_are_refused()
    {
        // [SCENARIO] BW13
        var kernel = WithS9();

        Refused(kernel, P, new PostBankEntryToAccount(Id(), EM1, [To(OperatingExpenses)], CustomerC, VendorV), BankErrors.EntryOneParty, "customerId");
        Refused(kernel, P, new PostBankEntryToAccount(Id(), EM1, [To(OperatingExpenses)], VendorId: Guid.NewGuid()), PurchaseErrors.VendorNotFound, "vendorId");
    }

    [Fact]
    public void BW14_only_an_open_entry_can_be_posted()
    {
        // [SCENARIO] BW14: matched, posted, duplicate and void entries are refused; an unknown id too.
        var kernel = WithS1();
        Given(kernel, P, BankTestData.Receive(434.00m, Nov10, reference: "13", bankEntryId: E1, applications: Apply("SI-1")));
        Given(kernel, P, Post(E4, To(FinancialCosts)));
        Given(kernel, P, Statement(S2Id, 555.50m, Debit(2.50m, bankRef: "A4", date: Nov30)));

        Refused(kernel, P, Post(E1, To(FinancialIncome)), BankErrors.EntryNotOpen, "entryId");
        Refused(kernel, P, Post(E4, To(FinancialCosts)), BankErrors.EntryNotOpen, "entryId");
        Refused(kernel, P, Post(EntryId(S2Id, 1), To(FinancialCosts)), BankErrors.EntryNotOpen, "entryId");
        Refused(kernel, P, Post(Guid.NewGuid(), To(FinancialCosts)), BankErrors.EntryNotFound, "entryId");
        Assert.Equal(1L, kernel.LastSequence(Company, BankNumberSeries.Posting));
    }

    [Fact]
    public void BW14_a_void_entry_cannot_be_posted()
    {
        var kernel = WithInvoicesAndPm1();
        Given(kernel, P, S1(), new VoidBankStatement(Id(), Lhv, S1Id, "wrong file"));

        Refused(kernel, P, Post(E4, To(FinancialCosts)), BankErrors.EntryNotOpen, "entryId");
    }

    [Fact]
    public void BW15_a_posted_entry_is_cleared_so_no_payment_can_be_recorded_for_it_or_linked_to_it()
    {
        // [SCENARIO] BW15
        var kernel = WithS1();
        Given(kernel, P, Post(E4, To(FinancialCosts)));
        Given(kernel, P, Pay(2.50m, Nov30)); // PM-2

        Refused(kernel, P, Pay(2.50m, Nov30, bankEntryId: E4), BankErrors.EntryNotOpen, "bankEntryId");
        Refused(kernel, P, new MatchBankEntryToPayment(Id(), E4, "PM-2"), BankErrors.EntryNotOpen, "entryId");
        Assert.Equal("BP-1", Entry(kernel, E4).PostingNo);
    }

    [Fact]
    public void BW16_posting_into_a_closed_period_is_refused_and_draws_nothing()
    {
        // [SCENARIO] BW16
        var kernel = WithS1();
        Given(kernel, P, new ClosePeriod(Id(), Nov1));

        Refused(kernel, P, Post(E4, To(FinancialCosts)), PeriodErrorCodes.Closed);

        Assert.Equal(BankEntryStatus.Open, Entry(kernel, E4).Status);
        Assert.Equal(0L, kernel.LastSequence(Company, BankNumberSeries.Posting));
    }

    [Fact]
    public void BW17_an_entry_of_a_blocked_bank_account_cannot_be_posted()
    {
        // [SCENARIO] BW17
        var kernel = WithS1();
        Given(kernel, P, new UpdateBankAccount(Id(), Lhv, Blocked: true));

        Refused(kernel, P, Post(E4, To(FinancialCosts)), BankErrors.AccountBlocked, "entryId");
    }

    [Fact]
    public void BW18_retrying_the_posting_with_its_id_is_a_duplicate()
    {
        // [SCENARIO] BW18
        var kernel = WithS1();
        var command = Post(E4, To(FinancialCosts));
        var first = Ok(kernel, P, command);
        var (log, journal) = (kernel.Log.Count, kernel.Journal.Count);

        var retry = kernel.Execute(P, CommandPlan.Of(command));

        Assert.True(retry.Duplicate && retry.Committed, Json(retry.Errors));
        Assert.Equal(Json(first.Events), Json(retry.Events));
        Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));
        Assert.Equal(1L, kernel.LastSequence(Company, BankNumberSeries.Posting));
    }

    [Fact]
    public void BW19_a_foreign_currency_entry_posts_at_the_booking_dates_rate_and_the_largest_line_takes_the_rounding_cent()
    {
        // [SCENARIO] BW19: −100.01 USD at 0.92 = −92.01; lines 30.66 + 30.67 + 30.67 = 92.00, so the first largest line
        // (the second, 33.34) takes the cent: 30.68.
        var kernel = WithParties();
        Given(
            kernel,
            P,
            new CreateCurrency(Id(), Usd, "US dollar", 2),
            new SetExchangeRate(Id(), Usd, Nov1, 0.92m),
            new CreateAccount(Id(), SecondBank, "Pank USD", AccountCategory.Asset),
            NewLhv(code: "USD1", iban: SebIban, glAccount: SecondBank, currency: Usd, bic: null, name: "USD konto"),
            new ImportBankStatement(Id(), "USD1", SebIban, "USD-11", Nov1, Nov30, Usd, 1000.00m, 899.99m, [Debit(100.01m, bankRef: "U1")]));
        var entry = EntryId("USD-11", 1, "USD1");

        var result = Ok(kernel, P, Post(entry, To(OperatingExpenses, -33.33m), To(OperatingExpenses, -33.34m), To(OperatingExpenses, -33.34m)));

        var lines = result.JournalEntries.Single().Lines;
        Assert.Equal(new[] { (SecondBank, -92.01m), (OperatingExpenses, 30.66m), (OperatingExpenses, 30.68m), (OperatingExpenses, 30.67m) }, lines.Select(l => (l.Account, l.Amount.Amount)).ToArray());
        Assert.Equal(new decimal?[] { -100.01m, 33.33m, 33.34m, 33.34m }, lines.Select(l => l.SourceAmount?.Amount).ToArray());
        Assert.All(lines, l => Assert.Equal(Usd, l.SourceAmount?.Currency.Code));
        Assert.Equal(0.92m, One<BankEntryPostedToAccount>(result).ExchangeRate);
    }

    [Fact]
    public void BW19_one_foreign_currency_line_takes_the_bank_lines_amount()
    {
        var kernel = WithParties();
        Given(
            kernel,
            P,
            new CreateCurrency(Id(), Usd, "US dollar", 2),
            new SetExchangeRate(Id(), Usd, Nov1, 0.92m),
            new CreateAccount(Id(), SecondBank, "Pank USD", AccountCategory.Asset),
            NewLhv(code: "USD1", iban: SebIban, glAccount: SecondBank, currency: Usd, bic: null, name: "USD konto"),
            new ImportBankStatement(Id(), "USD1", SebIban, "USD-11", Nov1, Nov30, Usd, 1000.00m, 899.99m, [Debit(100.01m, bankRef: "U1")]));

        var result = Ok(kernel, P, Post(EntryId("USD-11", 1, "USD1"), To(OperatingExpenses)));

        Assert.Equal(new[] { (SecondBank, -92.01m), (OperatingExpenses, 92.01m) }, Lines(result).Select(l => (l.Account, l.Amount)).ToArray());
    }

    [Fact]
    public void An_agent_may_post_an_entry_under_its_scopes()
    {
        // Spec bank-web model "Who": not person-only, unlike payment files.
        var kernel = WithS1();

        Assert.Equal("BP-1", Assert.Single(Ok(kernel, AgentForP, Post(E4, To(FinancialCosts))).Numbers).Value);
    }

    [Fact]
    public void No_ledger_text_names_a_counterparty()
    {
        // [SCENARIO] BW57: the texts are the number, the person's description and account and tax category names.
        var kernel = WithS9();
        Given(kernel, P, Post(EM1, To(OperatingExpenses, tax: Standard)), Post(EM2, To(EmployeePayables, -1350.00m, "Palk november"), To(OperatingExpenses, -150.00m)), Post(EM5, To(OperatingExpenses, tax: ReverseCharge)));

        var texts = kernel.Journal.SelectMany(e => e.Entry.Lines.Select(l => l.Description).Append(e.Entry.Description)).OfType<string>().ToArray();
        Assert.NotEmpty(texts);
        foreach (var personal in new[] { "Maasikas", "Bolt", "Antares", EmployeeIban })
        {
            Assert.DoesNotContain(texts, t => t.Contains(personal, StringComparison.OrdinalIgnoreCase));
        }
    }
}
