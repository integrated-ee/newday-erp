using NewDay.Kernel;
using NewDay.Modules.Finance;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec bank §1 (B1–B6): company bank accounts are versioned master data linked to a G/L account that allows direct
/// posting. IBAN and BIC are checked by the international standards only and stored without spaces in upper case.
/// </summary>
public sealed class BankAccountTests
{
    private static readonly StreamId LhvRecord = BankStreams.Account(Company, Lhv);

    private static BankAccountState Lhv1 => new(Lhv, LhvName, LhvIban, LhvBic, Eur, BankGl, false, 1);

    [Fact]
    public void B1_creating_a_bank_account_saves_version_1_with_the_iban_and_bic_normalised_and_the_base_currency()
    {
        // [SCENARIO] B1
        var kernel = NewKernel(null);

        var result = Ok(kernel, P, new CreateBankAccount(Id(), Lhv, LhvName, "ee36 7700 7710 0000 0001", BankGl, null, "lhvbee22"));

        Assert.Equal(Json(Lhv1), Json(kernel.State<BankAccountState>(LhvRecord)));
        // Spec open question 14: the IBAN index row (bank.account-iban) is saved beside the account record; nothing
        // else may be.
        Assert.Equal(Json(new SavedRecord(LhvRecord, 1, Lhv1)), Json(Assert.Single(result.Records, r => r.Record == LhvRecord)));
        Assert.All(result.Records.Where(r => r.Record != LhvRecord), r => Assert.Equal(BankStreams.AccountIban(Company, LhvIban), r.Record));
        Assert.Empty(result.Events);
        Assert.Empty(result.JournalEntries);
    }

    [Fact]
    public void B1_a_bank_account_in_another_currency_keeps_it()
    {
        var kernel = NewKernel(null, new CreateCurrency(Id(), Usd, "US dollar", 2));

        Ok(kernel, P, NewLhv(currency: Usd));

        Assert.Equal(Usd, kernel.State<BankAccountState>(LhvRecord)!.Currency);
    }

    [Fact]
    public void B2_every_malformed_field_is_refused_on_its_own_field_all_together()
    {
        // [SCENARIO] B2: code with a space, blank name, a wrong IBAN check digit, a 9-character BIC, an unknown currency.
        var kernel = NewKernel(null);

        var result = Exec(kernel, P, new CreateBankAccount(Id(), "lhv main", " ", "EE367700771000000002", BankGl, "XYZ", "LHVBEE22X"));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == BankErrors.AccountCodeInvalid && e.Field == "code");
        Assert.Contains(result.Errors, e => e.Code == BankErrors.AccountNameRequired && e.Field == "name");
        Assert.Contains(result.Errors, e => e.Code == BankErrors.AccountIbanInvalid && e.Field == "iban");
        Assert.Contains(result.Errors, e => e.Code == BankErrors.AccountBicInvalid && e.Field == "bic");
        Assert.Contains(result.Errors, e => e.Code == FinanceErrors.CurrencyNotFound && e.Field == "currency");
        Assert.Null(kernel.State<BankAccountState>(BankStreams.Account(Company, "lhv main")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("lhv")]
    [InlineData("LHV EUR")]
    [InlineData("LHV/EUR")]
    public void B2_a_code_that_is_not_upper_case_letters_digits_and_hyphens_is_refused(string code) =>
        Refused(NewKernel(null), P, NewLhv(code: code), BankErrors.AccountCodeInvalid, "code");

    [Theory]
    [InlineData("LHV-EUR")]
    [InlineData("SEB2")]
    public void B2_codes_of_upper_case_letters_digits_and_hyphens_are_accepted(string code) =>
        Ok(NewKernel(null), P, NewLhv(code: code));

    [Theory]
    [InlineData("1999", FinanceErrors.AccountNotFound)]
    [InlineData(Receivables, FinanceErrors.AccountNoDirectPosting)]
    public void B3_the_gl_account_must_exist_and_allow_direct_posting(string glAccount, string code) =>
        Refused(NewKernel(null), P, NewLhv(glAccount: glAccount), code, "glAccount");

    [Fact]
    public void B3_a_blocked_gl_account_is_refused()
    {
        var kernel = NewKernel(null, new UpdateAccount(Id(), BankGl, Blocked: true));

        Refused(kernel, P, NewLhv(), FinanceErrors.AccountBlocked, "glAccount");
    }

    [Fact]
    public void B4_the_same_code_twice_is_refused_suggesting_the_update()
    {
        var kernel = NewKernel(null, NewLhv());

        var error = Refused(kernel, P, NewLhv(name: "Another"), BankErrors.AccountExists, "code");

        Assert.Equal("bank-account.update", error.Suggestion?.Command);
        Assert.Equal(LhvName, kernel.State<BankAccountState>(LhvRecord)!.Name);
    }

    [Fact]
    public void B4_another_bank_account_with_the_same_iban_written_differently_is_refused() =>
        Refused(NewKernel(null, NewLhv()), P, NewLhv(code: "SEB", iban: "ee36 7700 7710 0000 0001"), BankErrors.AccountIbanInUse, "iban");

    [Fact]
    public void B4_a_second_bank_account_with_its_own_iban_is_accepted()
    {
        var kernel = NewKernel(null, NewLhv(), new CreateAccount(Id(), SecondBank, "Pank SEB", AccountCategory.Asset));

        Ok(kernel, P, NewLhv(code: "SEB", iban: SebIban, glAccount: SecondBank, bic: "EEUHEE2X", name: "SEB"));

        Assert.Equal(SebIban, kernel.State<BankAccountState>(BankStreams.Account(Company, "SEB"))!.Iban);
    }

    [Fact]
    public void B5_an_update_keeps_left_out_members_clears_an_explicit_null_bic_and_saves_version_2()
    {
        // [SCENARIO] B5
        var kernel = NewKernel(null, NewLhv(), new CreateAccount(Id(), SecondBank, "Pank 2", AccountCategory.Asset));

        Ok(kernel, P, new UpdateBankAccount(Id(), Lhv, Name: "LHV põhikonto", Bic: Optional.Of((string?)null), GlAccount: SecondBank));

        Assert.Equal(Json(new BankAccountState(Lhv, "LHV põhikonto", LhvIban, null, Eur, SecondBank, false, 2)), Json(kernel.State<BankAccountState>(LhvRecord)));
    }

    [Fact]
    public void B5_an_update_that_leaves_everything_out_or_repeats_the_values_saves_nothing()
    {
        var kernel = NewKernel(null, NewLhv());
        var versions = kernel.RecordVersions.Count;

        var result = Ok(kernel, P, new UpdateBankAccount(Id(), Lhv, Name: LhvName, Bic: Optional.Of((string?)LhvBic)));

        Assert.Empty(result.Records);
        Assert.Equal(versions, kernel.RecordVersions.Count);
        Assert.Equal(1, kernel.State<BankAccountState>(LhvRecord)!.Version);
    }

    [Fact]
    public void B5_a_stale_expected_version_is_refused()
    {
        var kernel = NewKernel(null, NewLhv(), new UpdateBankAccount(Id(), Lhv, Name: "Renamed"));

        Refused(kernel, P, new UpdateBankAccount(Id(), Lhv, Name: "Again", ExpectedVersion: 1), BankErrors.AccountVersionConflict, "expectedVersion");
    }

    [Fact]
    public void B5_updating_an_unknown_bank_account_is_refused_suggesting_create()
    {
        var error = Refused(NewKernel(null), P, new UpdateBankAccount(Id(), "NOPE", Name: "x"), BankErrors.AccountNotFound, "code");

        Assert.Equal("bank-account.create", error.Suggestion?.Command);
    }

    [Fact]
    public void B5_an_update_to_a_gl_account_without_direct_posting_is_refused() =>
        Refused(NewKernel(null, NewLhv()), P, new UpdateBankAccount(Id(), Lhv, GlAccount: Receivables), FinanceErrors.AccountNoDirectPosting, "glAccount");

    [Fact]
    public void B6_a_blocked_bank_account_takes_no_statement()
    {
        // [SCENARIO] B6
        var kernel = WithInvoicesAndPm1();
        Given(kernel, P, new UpdateBankAccount(Id(), Lhv, Blocked: true));

        Refused(kernel, P, S1(), BankErrors.AccountBlocked, "bankAccount");
    }

    [Fact]
    public void B6_a_blocked_bank_account_takes_no_payment_file()
    {
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new Purchasing.VendorBankAccount(IbanA, BicA));
        Given(kernel, P, Pay(1000.00m), new UpdateBankAccount(Id(), Lhv, Blocked: true));

        Refused(kernel, P, new CreatePaymentFile(Id(), Id(), Lhv, Nov20, [new PaymentFileLine("PM-1")]), BankErrors.AccountBlocked, "bankAccount");
    }
}
