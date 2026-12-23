using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>Saves a company bank account the way a bank module would hold it, for the slot below.</summary>
[ContractName("test-bank.put-account")]
public sealed record PutTestBankAccount(Guid CommandId, string Code, string Name, string Iban, string? Bic = null, bool Blocked = false) : Command(CommandId);

/// <summary>
/// A stand-in for the bank module: it owns company bank accounts (a record per IBAN) and answers
/// <see cref="CompanyBankAccounts.Slot"/> from them through the read context, so its reads are recorded. The finance core
/// must work with any module that fills the slot (spec seller-master-data decision 4).
/// </summary>
public sealed class TestBankAccountsModule : IModule
{
    public const string Category = "test-bank.account";

    public string Name => "test-bank";

    public static StreamId Account(CompanyId company, string iban) => StreamId.For(Category, company.Value.ToString("D") + ":" + iban);

    public void Register(IModuleBuilder builder) => builder
        .Record<CompanyBankAccountInfo>(Category)
        .Handle<PutTestBankAccount>((c, reads) => Decision.Save(Account(reads.Context.Company, c.Iban), new CompanyBankAccountInfo(c.Code, c.Name, c.Iban, c.Bic, c.Blocked)))
        .Provide(CompanyBankAccounts.Slot, new Provider());

    private sealed class Provider : IChainedProvider<CompanyBankAccountRequest, CompanyBankAccountInfo?>
    {
        public CompanyBankAccountInfo? Provide(CompanyBankAccountRequest request, CompanyBankAccountInfo? previous, IReadContext reads) =>
            previous ?? reads.Get<CompanyBankAccountInfo>(Account(request.Company, request.Iban));
    }
}

/// <summary>Reads the seller with <see cref="CompanySellers.Read"/> inside a command and records what it got.</summary>
[ContractName("probe.read-seller")]
public sealed record ReadSellerProbe(Guid CommandId) : Command(CommandId);

[ContractName("probe.seller-read")]
public sealed record SellerRead(CompanySeller? Seller) : Event;

public sealed class SellerProbeModule : IModule
{
    public const string Category = "probe-seller.reads";

    public string Name => "probe-seller";

    public void Register(IModuleBuilder builder) => builder
        .Event<SellerRead>()
        .Projection<SellerRead>(Category, (s, e) => e as SellerRead ?? s)
        .Handle<ReadSellerProbe>((c, reads) => Decision.Emit(StreamId.For(Category, c.CommandId), new SellerRead(CompanySellers.Read(reads, reads.Context.Company))));
}

/// <summary>
/// Spec docs/specs/slice-4/seller-master-data.md §1 and §2 (SM1–SM14), finance only: the company details are versioned
/// master data set by <c>company.set-details</c> with typed, shape-only validation; printed bank accounts are references
/// to the company bank accounts of whichever module fills <c>finance.company-bank-account</c>; and the one seller read
/// everybody uses. The country is the fictional one of <see cref="TestData"/>: the core knows none.
/// </summary>
public sealed class CompanyDetailsTests
{
    /// <summary>Valid IBANs (ISO 13616 mod-97), none of the test country.</summary>
    private const string IbanA = "GB82WEST12345698765432";

    private const string IbanB = "DE89370400440532013000";

    private const string IbanC = "NL91ABNA0417164300";

    private static readonly StreamId Details = FinanceStreams.CompanyDetails(Company);

    private static PutTestBankAccount PutA(bool blocked = false) => new(Id(), "WEST", "Westbank", IbanA, "WESTGB22", blocked);

    private static PutTestBankAccount PutC(bool blocked = false) => new(Id(), "ABN", "ABN Amro", IbanC, "ABNANL2A", blocked);

    private static PostalAddress Address1() => new("Main street 5", PostalCode: "10117", City: "Capital");

    /// <summary>D1 of the spec, in the test country.</summary>
    private static SetCompanyDetails D1(params string[] bankAccounts) =>
        new(Id(), "Demo Ltd", "12345678", "XX123456789", Address1(), "billing@demo.example", "+00 600 0000", "demo.example", bankAccounts);

    /// <summary>D2 of the spec ("the company moves").</summary>
    private static SetCompanyDetails D2(params string[] bankAccounts) =>
        new(Id(), "Demo Ltd", "12345678", "XX777777777", new PostalAddress("Harbour road 22", PostalCode: "10141", City: "Capital"), "moved@demo.example", "+00 611 1111", "moved.example", bankAccounts);

    private static CompanyDetails StateOf(SetCompanyDetails c, long version) =>
        new(c.LegalName, c.RegistrationNumber, c.VatNumber, c.Address, c.Email, c.Phone, c.Website, c.BankAccounts ?? [], version);

    private static InMemoryKernel Kernel(params Command[] given)
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries(), new TestBankAccountsModule(), new SellerProbeModule());
        Given(kernel, [NewCompany(), .. given]);
        return kernel;
    }

    private static void Given(InMemoryKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = Run(kernel, command);
            Assert.True(result.Committed && result.Succeeded, $"Setup {ContractNameAttribute.Of(command.GetType())} must commit: {Json(result.Errors)}");
        }
    }

    private static ExecutionResult Run(InMemoryKernel kernel, Command command, CommandContext? context = null) =>
        kernel.Execute(context ?? TestContexts.SignedIn(kernel.UtcNow), CommandPlan.Of(command));

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static StoredRecordVersion[] Versions(InMemoryKernel kernel) =>
        [.. kernel.RecordVersions.Where(v => v.Record == Details).OrderBy(v => v.Version)];

    /// <summary>The seller the probe read in a fresh command.</summary>
    private static (CompanySeller? Seller, Guid CommandId) ReadSeller(InMemoryKernel kernel)
    {
        var probe = new ReadSellerProbe(Id());
        var result = Run(kernel, probe);
        Assert.True(result.Succeeded, Json(result.Errors));
        return (Assert.IsType<SellerRead>(Assert.Single(result.Events).Event).Seller, probe.CommandId);
    }

    private static (string Code, string? Field)[] Errors(ExecutionResult result) =>
        [.. result.Errors.Select(e => (e.Code, e.Field)).OrderBy(e => e.Field, StringComparer.Ordinal).ThenBy(e => e.Code, StringComparer.Ordinal)];

    // --- §1 Company details -----------------------------------------------------------------------------------------

    [Fact]
    public void SM1_set_details_saves_version_1_with_compact_numbers_trimmed_texts_and_no_events()
    {
        // [SCENARIO] SM1: VAT number and IBAN without spaces in upper case, texts trimmed, a blank optional text null.
        var result = WithCompany(new TestBankAccountsModule()).As(TestContexts.SignedInNow).GivenExecuted(PutA(), PutC()).When(
            new SetCompanyDetails(Id(), " Demo Ltd ", "12345678", "xx 1234 56789", Address1(), " billing@demo.example ", "+00 600 0000", "  ", ["gb82 west 1234 5698 7654 32"]));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Empty(result.Executed.Events);
        var expected = new CompanyDetails("Demo Ltd", "12345678", "XX123456789", Address1(), "billing@demo.example", "+00 600 0000", null, [IbanA], 1);
        result.ThenState(Details, expected);
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal((Details, 1L), (saved.Record, saved.Version));
        Assert.Equal(Json(expected), Json(saved.State));
    }

    [Fact]
    public void SM2_every_shape_error_is_reported_at_once_on_its_field()
    {
        // [SCENARIO] SM2
        var result = WithCompany(new TestBankAccountsModule()).As(TestContexts.SignedInNow).When(
            new SetCompanyDetails(Id(), "  ", "<10>", "123", new PostalAddress(" "), "billing.demo.example"));

        Assert.False(result.Executed.Committed);
        Assert.Equal(
            new (string, string?)[]
            {
                (FinanceErrors.CompanyAddressStreetRequired, "address.street"),
                (FinanceErrors.CompanyEmailInvalid, "email"),
                (FinanceErrors.CompanyLegalNameRequired, "legalName"),
                (FinanceErrors.CompanyRegistrationNumberInvalid, "registrationNumber"),
                (FinanceErrors.CompanyVatNumberInvalid, "vatNumber"),
            },
            Errors(result.Executed));
        Assert.Null(result.Kernel.State<CompanyDetails>(Details));
    }

    [Theory]
    [InlineData("registrationNumber", "C-4471901", true)]
    [InlineData("registrationNumber", "12 345/678.9", true)]
    [InlineData("registrationNumber", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", true)] // 35
    [InlineData("registrationNumber", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", false)] // 36
    [InlineData("registrationNumber", "12;34", false)]
    [InlineData("vatNumber", "IE6388047V", true)]
    [InlineData("vatNumber", "EL094259216", true)]
    [InlineData("vatNumber", "XX1234567890123", true)] // two letters and 13
    [InlineData("vatNumber", "XX12345678901234", false)] // two letters and 14
    [InlineData("vatNumber", "E1", false)]
    [InlineData("vatNumber", "XX1", false)]
    [InlineData("vatNumber", "X-123456", false)]
    [InlineData("email", "a@b.example", true)]
    [InlineData("email", "a@@b.example", false)]
    [InlineData("email", "a b@demo.example", false)]
    [InlineData("email", "@demo.example", false)]
    [InlineData("email", "billing@localhost", false)]
    public void SM2a_the_shape_rules_accept_and_refuse_exactly_these(string field, string value, bool accepted)
    {
        // [SCENARIO] SM2a (decision 3: shape only; no country rule in the core).
        var command = field switch
        {
            "registrationNumber" => D1() with { RegistrationNumber = value },
            "vatNumber" => D1() with { VatNumber = value },
            _ => D1() with { Email = value },
        };

        var result = Run(Kernel(), command);

        if (accepted)
        {
            Assert.True(result.Committed, Json(result.Errors));
        }
        else
        {
            var error = Assert.Single(result.Errors);
            var code = field switch
            {
                "registrationNumber" => FinanceErrors.CompanyRegistrationNumberInvalid,
                "vatNumber" => FinanceErrors.CompanyVatNumberInvalid,
                _ => FinanceErrors.CompanyEmailInvalid,
            };
            Assert.Equal((code, field), (error.Code, error.Field));
        }
    }

    [Fact]
    public void SM3_bank_accounts_must_be_company_bank_accounts_in_effect_and_listed_once()
    {
        // [SCENARIO] SM3: a missing IBAN suggests creating the bank account, a blocked one unblocking it; the same IBAN
        // twice (also spelled differently) is a duplicate on the second.
        var kernel = Kernel(PutA(blocked: true), PutC());

        var refused = Run(kernel, D1(IbanB, IbanA));
        var duplicate = Run(kernel, D1(IbanC, "nl91 abna 0417 1643 00"));

        Assert.Equal(new (string, string?)[] { (FinanceErrors.CompanyBankAccountNotFound, "bankAccounts[0]"), (FinanceErrors.CompanyBankAccountBlocked, "bankAccounts[1]") }, Errors(refused));
        Assert.Equal("bank-account.create", refused.Errors.Single(e => e.Code == FinanceErrors.CompanyBankAccountNotFound).Suggestion?.Command);
        Assert.Equal("bank-account.update", refused.Errors.Single(e => e.Code == FinanceErrors.CompanyBankAccountBlocked).Suggestion?.Command);
        Assert.Equal(new (string, string?)[] { (FinanceErrors.CompanyBankAccountDuplicate, "bankAccounts[1]") }, Errors(duplicate));
        Assert.Null(kernel.State<CompanyDetails>(Details));
    }

    [Fact]
    public void SM4_without_a_module_owning_bank_accounts_no_iban_can_be_named_but_the_rest_can_be_set()
    {
        // [SCENARIO] SM4
        var withAccount = FinanceScenario().As(TestContexts.SignedInNow).GivenExecuted(NewCompany()).When(D1(IbanA));
        var without = FinanceScenario().As(TestContexts.SignedInNow).GivenExecuted(NewCompany()).When(D1());

        withAccount.ThenRefused(FinanceErrors.CompanyBankAccountNotFound, "bankAccounts[0]");
        Assert.True(without.Executed.Committed, Json(without.Executed.Errors));
        Assert.Equal(Json(StateOf(D1(), 1)), Json(without.Kernel.State<CompanyDetails>(Details)));
    }

    [Fact]
    public void SM5_details_need_an_existing_company_in_the_context()
    {
        // [SCENARIO] SM5
        FinanceScenario().As(TestContexts.SignedInNow).When(D1()).ThenRefused(FinanceErrors.CompanyNotFound);
        FinanceScenario().GivenExecuted(NewCompany()).As(TenantLevel with { SignedInAt = DateTimeOffset.UtcNow }).When(D1()).ThenRefused(FinanceErrors.CompanyContextRequired);
    }

    [Fact]
    public void SM6_every_change_is_a_version_set_back_saves_old_values_as_a_new_version_and_a_stale_edit_is_refused()
    {
        // [SCENARIO] SM6
        var d1 = D1(IbanA);
        var kernel = Kernel(PutA(), PutC(), d1);

        var moved = D2(IbanC);
        Assert.True(Run(kernel, moved).Committed);
        var restored = Run(kernel, new RestoreCompanyDetailsVersion(Id(), 1));
        var stale = Run(kernel, D2(IbanC) with { ExpectedVersion = 1 });
        var same = Run(kernel, D1(IbanA) with { ExpectedVersion = 3 });

        Assert.True(restored.Committed, Json(restored.Errors));
        Assert.Equal(
            new[] { Json(StateOf(d1, 1)), Json(StateOf(moved, 2)), Json(StateOf(d1, 3)) },
            Versions(kernel).Select(v => Json(v.State)).ToArray());
        Assert.Equal(new[] { 1L, 2L, 3L }, Versions(kernel).Select(v => v.Version).ToArray());
        Assert.Equal(Json(StateOf(d1, 3)), Json(kernel.State<CompanyDetails>(Details)));
        Assert.Equal(new (string, string?)[] { (FinanceErrors.CompanyDetailsVersionConflict, "expectedVersion") }, Errors(stale));
        Assert.True(same.Succeeded && same.Committed, Json(same.Errors));
        Assert.Empty(same.Records);
        Assert.Equal(3, Versions(kernel).Length);
    }

    [Fact]
    public void SM6a_restore_refuses_unknown_versions_missing_details_and_the_generic_restore()
    {
        // [SCENARIO] SM6a
        var kernel = Kernel(PutA(), D1(IbanA));

        var unknown = Run(kernel, new RestoreCompanyDetailsVersion(Id(), 9));
        var none = Run(Kernel(), new RestoreCompanyDetailsVersion(Id(), 1));
        var generic = Run(kernel, new RestoreRecordVersion(Id(), Details.ToString(), 1));

        Assert.Equal(new (string, string?)[] { (RecordErrorCodes.VersionNotFound, "version") }, Errors(unknown));
        Assert.Equal(RecordErrorCodes.NotFound, Assert.Single(none.Errors).Code);
        var error = Assert.Single(generic.Errors);
        Assert.Equal((FinanceErrors.CompanyDetailsRestoreNotSupported, "record"), (error.Code, error.Field));
        Assert.Equal("company.restore-details-version", error.Suggestion?.Command);
        Assert.Single(Versions(kernel));
    }

    [Fact]
    public void SM7_simulating_set_details_shows_the_version_commit_saves_and_writes_nothing()
    {
        // [SCENARIO] SM7
        var kernel = Kernel(PutA());
        var command = D1(IbanA);

        var simulated = kernel.Simulate(TestContexts.SignedIn(kernel.UtcNow), CommandPlan.Of(command));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.False(simulated.Committed);
        Assert.Null(kernel.State<CompanyDetails>(Details));
        Assert.Empty(Versions(kernel));
        var executed = Run(kernel, command);
        Assert.Equal(
            Json(executed.Records.Select(r => new { record = r.Record.ToString(), r.Version, r.State })),
            Json(simulated.Records.Select(r => new { record = r.Record.ToString(), r.Version, r.State })));
        Assert.Single(simulated.Records);
    }

    // --- §2 The seller read -----------------------------------------------------------------------------------------

    [Fact]
    public void SM10_without_details_the_seller_is_the_companys_name_and_registration_number_only()
    {
        // [SCENARIO] SM10
        var kernel = Kernel();

        var (seller, _) = ReadSeller(kernel);

        var company = kernel.State<CompanyState>(FinanceStreams.Company(Company))!;
        Assert.Equal(
            Json(new CompanySeller("Demo Ltd", "12345678", null, null, null, null, null, null, [], company.Version, null)),
            Json(seller));
    }

    [Fact]
    public void SM11_with_details_the_seller_is_the_details_with_resolved_bank_accounts_and_the_legal_name()
    {
        // [SCENARIO] SM11: the legal name wins over the company's name, which stays as created.
        var kernel = Kernel(PutA(), D1(IbanA) with { LegalName = "Demo Limited" });

        var (seller, _) = ReadSeller(kernel);

        var company = kernel.State<CompanyState>(FinanceStreams.Company(Company))!;
        Assert.Equal("Demo Ltd", company.Name);
        Assert.Equal(
            Json(new CompanySeller(
                "Demo Limited",
                "12345678",
                "XX123456789",
                Address1(),
                "Main street 5, 10117 Capital",
                "billing@demo.example",
                "+00 600 0000",
                "demo.example",
                [new CompanySellerBankAccount(IbanA, "Westbank", "WESTGB22")],
                company.Version,
                1)),
            Json(seller));
    }

    [Theory]
    [InlineData("Narva mnt 5", "Floor 3", "10117", "Tallinn", "Harju", "Narva mnt 5, Floor 3, 10117 Tallinn, Harju")]
    [InlineData("Narva mnt 5", null, null, "Tallinn", null, "Narva mnt 5, Tallinn")]
    [InlineData("Narva mnt 5", null, "10117", null, null, "Narva mnt 5, 10117")]
    [InlineData("Narva mnt 5", " ", " ", "Tallinn", "", "Narva mnt 5, Tallinn")]
    [InlineData("Narva mnt 5, 10117 Tallinn", null, null, null, null, "Narva mnt 5, 10117 Tallinn")]
    public void SM12_the_address_line_joins_the_non_blank_parts(string street, string? street2, string? postalCode, string? city, string? region, string expected)
    {
        // [SCENARIO] SM12
        Assert.Equal(expected, CompanySellers.AddressLine(new PostalAddress(street, street2, postalCode, city, region)));
    }

    [Fact]
    public void SM13_bank_accounts_keep_the_details_order_and_a_blocked_one_is_left_out()
    {
        // [SCENARIO] SM13
        var kernel = Kernel(PutA(), PutC(), D1(IbanC, IbanA));

        var (before, _) = ReadSeller(kernel);
        Given(kernel, PutC(blocked: true));
        var (after, _) = ReadSeller(kernel);

        Assert.Equal(new[] { IbanC, IbanA }, before!.BankAccounts.Select(a => a.Iban).ToArray());
        Assert.Equal(new[] { new CompanySellerBankAccount(IbanA, "Westbank", "WESTGB22") }, after!.BankAccounts.ToArray());
        Assert.Equal(1, after.DetailsVersion);
    }

    [Fact]
    public void SM14_the_read_is_recorded_the_details_at_its_version_and_each_bank_account_looked_up()
    {
        // [SCENARIO] SM14: a change of the details or of a printed account between phase 1 and phase 2 reruns the command.
        var kernel = Kernel(PutA(), PutC(), D1(IbanA), D2(IbanC, IbanA));

        var (seller, commandId) = ReadSeller(kernel);

        Assert.Equal(2, seller!.DetailsVersion);
        var reads = Assert.Single(kernel.Audit, a => a.CommandId == commandId).Reads;
        Assert.Contains(reads, r => r.Stream == Details && r.Kind == AuditReadKind.Version && r.Version == 2);
        Assert.Contains(reads, r => r.Stream == TestBankAccountsModule.Account(Company, IbanC));
        Assert.Contains(reads, r => r.Stream == TestBankAccountsModule.Account(Company, IbanA));
        Assert.Contains(reads, r => r.Stream == FinanceStreams.Company(Company));
    }

    // --- Invariants -------------------------------------------------------------------------------------------------

    private static readonly string[] Ibans = [IbanA, IbanC];

    private static readonly Gen<SetCompanyDetails> DetailsGen = Gen.Select(
        Gen.String[Gen.Char.AlphaNumeric, 1, 20],
        Gen.String[Gen.Char.AlphaNumeric, 2, 13],
        Gen.Bool,
        Gen.Int[0, 3],
        (name, vat, withAddress, accounts) => new SetCompanyDetails(
            Id(),
            "Co " + name,
            "R" + vat,
            "XX" + vat,
            withAddress ? new PostalAddress("Street " + name, PostalCode: vat, City: "City") : null,
            name + "@demo.example",
            null,
            null,
            accounts switch { 0 => [], 1 => [IbanA], 2 => [IbanC], _ => [IbanC, IbanA] }));

    [Fact]
    public void Property_simulate_equals_commit_and_each_change_adds_exactly_one_version_holding_the_values() =>
        DetailsGen.Array[1, 6].Sample(changes =>
        {
            var kernel = Kernel(PutA(), PutC());
            long expectedVersion = 0;
            CompanyDetails? current = null;
            foreach (var change in changes)
            {
                var simulated = kernel.Simulate(TestContexts.SignedIn(kernel.UtcNow), CommandPlan.Of(change));
                var executed = Run(kernel, change);
                Assert.True(executed.Committed, Json(executed.Errors));
                Assert.Equal(
                    Json(executed.Records.Select(r => new { record = r.Record.ToString(), r.Version, r.State })),
                    Json(simulated.Records.Select(r => new { record = r.Record.ToString(), r.Version, r.State })));
                var changed = current is null || Json(current with { Version = 0 }) != Json(StateOf(change, 0) with { VatNumber = change.VatNumber!.ToUpperInvariant() });
                if (changed)
                {
                    expectedVersion++;
                }

                current = kernel.State<CompanyDetails>(Details);
                Assert.Equal(expectedVersion, current!.Version);
                Assert.Equal(expectedVersion, Versions(kernel).Length);
                Assert.Equal(Json(StateOf(change, expectedVersion) with { VatNumber = change.VatNumber!.ToUpperInvariant() }), Json(current));

                // The seller read always names the details version it read and its values.
                var (seller, _) = ReadSeller(kernel);
                Assert.Equal(expectedVersion, seller!.DetailsVersion);
                Assert.Equal((current.LegalName, current.VatNumber), (seller.Name, seller.VatNumber));
                Assert.Equal(current.BankAccounts.ToArray(), seller.BankAccounts.Select(a => a.Iban).ToArray());
            }

            ReplayAssert.RebuildsIdenticalState(kernel);
            Assert.Equal(Json(kernel.State<CompanyDetails>(Details)), Json(kernel.Replay().State<CompanyDetails>(Details)));
        });
}
