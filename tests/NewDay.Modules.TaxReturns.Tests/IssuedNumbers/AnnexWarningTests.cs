using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.IssuedNumbers.IssuedNumbersTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.IssuedNumbers;

/// <summary>
/// docs/specs/issued-numbers-and-annex-warnings.md §3 (IN30–IN45, #410): a party that is not known to be a natural person
/// and reaches an annex's threshold without the identifier the annex lists parties by is named by a
/// <c>vat.annex-identifier-missing</c> warning in the preview, and filing is refused
/// (<c>vat.annex-identifier-unconfirmed</c>) until the command confirms the warning's <c>confirmKey</c>.
/// </summary>
public sealed class AnnexWarningTests
{
    private const string InfA = KmdReturn.SalesAnnex;

    private const string InfB = KmdReturn.PurchasesAnnex;

    /// <summary>The Estonian company with the November documents, F and F's November (SI-7, SI-8), and <paramref name="more"/>.</summary>
    private static InMemoryKernel FNovemberKernel(params Command[] more) => KmdNovember([NewF(), .. FNovember(), .. more]);

    /// <summary>
    /// F's warning args (command-warnings.md section 7, #324): the party by kind, id and its record's number as read from
    /// <paramref name="kernel"/>, never by name; <paramref name="party"/> is the party of the partner's latest document.
    /// </summary>
    private static string FWarningArgs(InMemoryKernel kernel, decimal amount = 7378.00m, string documents = "SI-7, SI-8", string? key = null, Guid? party = null) => ExpectedArgs(
    [
        ("annex", InfA),
        .. PartyArgs(kernel, "customer", party ?? CustomerF),
        ("amount", Text(amount)),
        ("threshold", "1000.00"),
        ("documents", documents),
        ("confirmKey", key ?? FKey()),
    ]);

    private static void AssertIsFWarning(InMemoryKernel kernel, TypedError warning, decimal amount = 7378.00m, string documents = "SI-7, SI-8", string? key = null, Guid? party = null)
    {
        Assert.Equal((TaxReturnErrors.AnnexIdentifierMissing, "annexes", "annex-identifier"), (warning.Code, warning.Field, warning.Rule));
        Assert.Equal(FWarningArgs(kernel, amount, documents, key, party), ArgsJson(warning));
        Assert.False(warning.Args!.ContainsKey("party"), "The warning names no party by name (command-warnings.md section 7).");
        Assert.Null(ShippedWarnings.Violation(warning, ShippedWarnings.All));
    }

    /// <summary>
    /// A refusal of filing: one <c>vat.annex-identifier-unconfirmed</c> per unconfirmed key, as <paramref name="expected"/>
    /// (the party of the first warning with that key, by kind, id and number: a customer on INF-A, a vendor on INF-B),
    /// nothing written.
    /// </summary>
    private static void AssertUnconfirmed(InMemoryKernel kernel, Command command, string suggested, params (string Annex, Guid Party, string Key)[] expected)
    {
        var log = kernel.Log.Count;
        var states = StatesJson(kernel);

        var simulated = Simulate(kernel, command);
        var executed = Try(kernel, command);

        foreach (var result in new[] { simulated, executed })
        {
            Assert.False(result.Committed, "filing must be refused");
            Assert.Empty(result.Events);
            Assert.Equal(expected.Length, result.Errors.Count);
            for (var i = 0; i < expected.Length; i++)
            {
                var error = result.Errors[i];
                Assert.Equal((TaxReturnErrors.AnnexIdentifierUnconfirmed, "confirmedWarnings", "annex-identifier-confirmed"), (error.Code, error.Field, error.Rule));
                Assert.Equal(
                    ExpectedArgs([("annex", expected[i].Annex), .. PartyArgs(kernel, expected[i].Annex == InfB ? "vendor" : "customer", expected[i].Party), ("confirmKey", expected[i].Key)]),
                    ArgsJson(error));
                Assert.Equal(suggested, error.Suggestion?.Command);
            }
        }

        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(states, StatesJson(kernel));
    }

    // --- IN30–IN32 F's November ----------------------------------------------------------------------------------------

    [Fact]
    public async Task IN30_the_preview_names_F_its_net_and_its_documents_and_leaves_everything_else_as_it_was()
    {
        // [SCENARIO] IN30.
        var kernel = FNovemberKernel();

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;

        AssertIsFWarning(kernel, Assert.Single(preview.Warnings));
        Assert.Empty(preview.Errors);
        Assert.Equal(TaxReturnNextStep.File, preview.Next);
        Assert.NotNull(preview.File);
        Assert.DoesNotContain(Annex(preview.Return, InfA).Rows, r => r.PartyName == Foxtrot);
        Assert.DoesNotContain(Foxtrot, preview.File!.Content, StringComparison.Ordinal);
        Assert.Equal(3700.00m + 7378.00m, Box(preview.Return, "1"));
        Assert.Contains(BoxValue(preview.Return, "1").Sources, s => s.DocumentNo == "SI-7");
    }

    [Fact]
    public void IN31_filing_without_the_confirmation_is_refused_simulated_and_executed_and_writes_nothing()
    {
        // [SCENARIO] IN31.
        var kernel = FNovemberKernel();

        AssertUnconfirmed(kernel, File(Kmd, November), "vat.file-return", (InfA, CustomerF, FKey()));

        var period = Period(kernel, Kmd, November);
        Assert.True(period is null || period.Status == TaxPeriodStatus.Open, Json(period));
    }

    [Fact]
    public async Task IN32_filing_with_the_key_and_the_previews_hash_commits_the_previews_file_and_records_the_key()
    {
        // [SCENARIO] IN32.
        var kernel = FNovemberKernel();
        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;
        var command = FileConfirming(Kmd, November, preview.File!.Hash, FKey());

        var simulated = Simulate(kernel, command);
        var result = Run(kernel, command);

        var filed = Filed(result);
        Assert.Equal([FKey()], filed.ConfirmedWarnings);
        Assert.Equal(preview.File.Content, filed.File.Content);
        Assert.DoesNotContain(Annex(filed.Return, InfA).Rows, r => r.PartyName == Foxtrot);
        AssertIsFWarning(kernel, Assert.Single(result.Warnings, w => w.Code == TaxReturnErrors.AnnexIdentifierMissing));
        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(result.Events.Select(e => e.Event)));
        Assert.Equal(TaxPeriodStatus.Filed, Period(kernel, Kmd, November)!.Status);
    }

    // --- IN33–IN37 who warns -------------------------------------------------------------------------------------------

    [Fact]
    public async Task IN33_below_the_threshold_there_is_no_warning()
    {
        // [SCENARIO] IN33: 999.99 only.
        var kernel = KmdNovember(NewF(), Sale(CustomerF, Nov(12), Services(1m, 999.99m)));

        Assert.Empty(Missing((await DetailAsync(kernel, Kmd, November)).Preview.Warnings));
        Assert.Null(Filed(Run(kernel, File(Kmd, November))).ConfirmedWarnings);
    }

    [Fact]
    public async Task IN33_exactly_the_threshold_warns()
    {
        // Decision 9: "at least the threshold".
        var kernel = KmdNovember(NewF(), Sale(CustomerF, Nov(12), Services(1m, 1000.00m)));

        AssertIsFWarning(kernel, Assert.Single(Missing((await DetailAsync(kernel, Kmd, November)).Preview.Warnings)), 1000.00m, "SI-7");
    }

    [Fact]
    public async Task IN34_a_natural_person_is_left_out_without_a_warning()
    {
        // [SCENARIO] IN34.
        var kernel = KmdNovember(NewP(), Sale(CustomerP, Nov(12), Services(1m, 4774.00m)));

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;

        Assert.Empty(Missing(preview.Warnings));
        Assert.DoesNotContain(Annex(preview.Return, InfA).Rows, r => r.PartyName == Maasikas);
        Assert.Null(Filed(Run(kernel, File(Kmd, November))).ConfirmedWarnings);
    }

    [Fact]
    public async Task IN35_a_party_marked_not_a_natural_person_warns_as_one_not_set()
    {
        // [SCENARIO] IN35.
        var kernel = KmdNovember([NewF(naturalPerson: false), .. FNovember()]);

        AssertIsFWarning(kernel, Assert.Single((await DetailAsync(kernel, Kmd, November)).Preview.Warnings));
    }

    [Fact]
    public async Task IN36_a_registration_number_that_does_not_match_the_pattern_warns_and_is_refused()
    {
        // [SCENARIO] IN36: seven digits.
        var kernel = KmdNovember([NewF(registrationNumber: "1234567"), .. FNovember()]);

        // #409 review m2: the partner is the registration number, so the key is its partner key.
        // Decision 9: the key names the group's lowest partner, never the number (pinned, independent of the helper).
        Assert.Equal("INF-A:r:customer:00000000-0000-4000-8000-0000000c4001", RegKey(InfA, "customer", CustomerF));
        AssertIsFWarning(kernel, Assert.Single((await DetailAsync(kernel, Kmd, November)).Preview.Warnings), key: "INF-A:r:customer:00000000-0000-4000-8000-0000000c4001");
        AssertUnconfirmed(kernel, File(Kmd, November), "vat.file-return", (InfA, CustomerF, RegKey(InfA, "customer", CustomerF)));
        AssertUnconfirmed(kernel, FileConfirming(Kmd, November, null, FKey()), "vat.file-return", (InfA, CustomerF, RegKey(InfA, "customer", CustomerF)));
        var filed = Filed(Run(kernel, FileConfirming(Kmd, November, null, RegKey(InfA, "customer", CustomerF))));
        Assert.Equal([RegKey(InfA, "customer", CustomerF)], filed.ConfirmedWarnings);

        // Privacy: the registration number appears nowhere in the filed event's confirm keys.
        Assert.DoesNotContain(filed.ConfirmedWarnings!, k => k.Contains("1234567", StringComparison.Ordinal));
    }

    [Fact]
    public async Task IN37_a_vendor_without_numbers_warns_on_INF_B()
    {
        // [SCENARIO] IN37: GT-1 dated 10 Nov, 1 × 1500.00 at STANDARD.
        var kernel = KmdNovember(NewG());
        var pi = PurchaseNo(Run(kernel, Purchase(VendorG, "GT-1", Nov(10), Nov(10), Bought(1m, 1500.00m))));

        var warning = Assert.Single((await DetailAsync(kernel, Kmd, November)).Preview.Warnings);

        Assert.Equal((TaxReturnErrors.AnnexIdentifierMissing, "annexes", "annex-identifier"), (warning.Code, warning.Field, warning.Rule));
        Assert.Equal(
            ExpectedArgs([("annex", InfB), .. PartyArgs(kernel, "vendor", VendorG), ("amount", "1500.00"), ("threshold", "1000.00"), ("documents", pi), ("confirmKey", GKey())]),
            ArgsJson(warning));
    }

    // --- IN38–IN41 confirming ------------------------------------------------------------------------------------------

    [Fact]
    public async Task IN38_every_warning_must_be_confirmed_by_its_own_key_in_annex_order()
    {
        // [SCENARIO] IN38: F (INF-A) and G (INF-B).
        var kernel = FNovemberKernel(NewG());
        Run(kernel, Purchase(VendorG, "GT-1", Nov(10), Nov(10), Bought(1m, 1500.00m)));

        var warnings = (await DetailAsync(kernel, Kmd, November)).Preview.Warnings;
        Assert.Equal([FKey(), GKey()], warnings.Select(w => w.Args!["confirmKey"]));

        AssertUnconfirmed(kernel, FileConfirming(Kmd, November, null, FKey()), "vat.file-return", (InfB, VendorG, GKey()));
        AssertUnconfirmed(kernel, File(Kmd, November), "vat.file-return", (InfA, CustomerF, FKey()), (InfB, VendorG, GKey()));

        // Given in either order, recorded in the warnings' order.
        var filed = Filed(Run(kernel, FileConfirming(Kmd, November, null, GKey(), FKey())));
        Assert.Equal([FKey(), GKey()], filed.ConfirmedWarnings);
    }

    [Fact]
    public void IN38_a_key_for_another_annex_or_party_does_not_confirm()
    {
        var kernel = FNovemberKernel();

        AssertUnconfirmed(kernel, FileConfirming(Kmd, November, null, FKey(InfB), Key(InfA, "customer", CustomerC), Key(InfA, "vendor", CustomerF), FKey().ToUpperInvariant(), $"{InfA}:customer:{CustomerF:D}"), "vat.file-return", (InfA, CustomerF, FKey()));
    }

    [Fact]
    public void IN39_a_key_no_warning_has_is_ignored_and_not_recorded()
    {
        // [SCENARIO] IN39.
        var kernel = KmdNovember();

        var filed = Filed(Run(kernel, FileConfirming(Kmd, November, null, "INF-A:p:customer:00000000-0000-4000-8000-000000000000")));

        Assert.Null(filed.ConfirmedWarnings);
        Assert.Equal(GoldenKmdNovember(), filed.File.Content);
    }

    [Fact]
    public async Task IN40_an_annex_that_ignores_a_missing_identifier_does_not_warn()
    {
        // [SCENARIO] IN40: the test definition TEST and K9's X (registration C-4471901).
        var kernel = CoreKernel(Sale(CustomerX, Nov(5), Services(1m, 2000.00m, EstonianTaxCategories.Standard)));

        var preview = (await new TaxReturnReader(kernel.Catalog, new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer()) { Today = Today }).PeriodAsync(Test, November, Ct)).Preview;

        Assert.Empty(Missing(preview.Warnings));
        var filed = Filed(Run(kernel, File(Test, November)));
        Assert.Null(filed.ConfirmedWarnings);
        Assert.Empty(Annex(filed.Return, "TEST-A").Rows);
    }

    [Fact]
    public void IN41_an_amendment_that_still_leaves_F_out_needs_it_confirmed_again()
    {
        // [SCENARIO] IN41: filed confirming F; then an invoice to F dated 29 Nov, 1 × 100.00, posted 10 Dec.
        var kernel = FNovemberKernel();
        Run(kernel, FileConfirming(Kmd, November, null, FKey()));
        Run(kernel, SaleDated(CustomerF, Dec(10), Nov(29), Services(1m, 100.00m)));

        AssertUnconfirmed(kernel, Amend(Kmd, November), "vat.amend-return", (InfA, CustomerF, FKey()));

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, AmendConfirming(Kmd, November, FKey())));
        Assert.Equal([FKey()], amended.ConfirmedWarnings);
        Assert.DoesNotContain(
            amended.Difference.Annexes.Where(a => a.Code == InfA).SelectMany(a => a.Added.Concat(a.Removed)),
            r => r.PartyName == Foxtrot);
        Assert.Equal(100.00m, Assert.Single(amended.Difference.Boxes, b => b.Code == "1").Change);
    }

    // --- IN46, IN47 the confirm key is the partner key (#409 review m2) ---------------------------------------------------

    [Fact]
    public async Task IN46_two_parties_with_the_same_non_matching_registration_are_one_partner_with_one_key()
    {
        // [SCENARIO] IN46: F and F2 both registered as 1234567, 600.00 each: one partner of 1200.00; confirming its
        // registration key covers both parties.
        var f2 = new Guid("00000000-0000-4000-8000-0000000c4004");
        var kernel = KmdNovember(
            NewF(registrationNumber: "1234567"),
            new CreateCustomer(Id(), f2, "Foxtrot Holding OÜ", EstonianPostingGroups.Domestic, 14, "1234567", null, "Pärnu mnt 2, Tallinn", PartyVatTreatment.Domestic),
            Sale(CustomerF, Nov(12), Services(1m, 600.00m)),
            Sale(f2, Nov(19), Services(1m, 600.00m)));
        var key = RegKey(InfA, "customer", CustomerF, f2);
        Assert.Equal(FKey().Replace(":p:", ":r:", StringComparison.Ordinal), key); // F (c4001) is lower than F2 (c4004)

        var warning = Assert.Single((await DetailAsync(kernel, Kmd, November)).Preview.Warnings);

        AssertIsFWarning(kernel, warning, 1200.00m, "SI-7, SI-8", key, f2);
        AssertUnconfirmed(kernel, FileConfirming(Kmd, November, null, FKey()), "vat.file-return", (InfA, f2, key));
        Assert.Equal([key], Filed(Run(kernel, FileConfirming(Kmd, November, null, key))).ConfirmedWarnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IN46a_the_registration_key_names_the_lowest_partner_id_whatever_the_document_order(bool lowerFirst)
    {
        // Stands in for "a lower-id partner joins later" (decision 9, fail-safe): F's own key would be the group's key
        // without F0, and once F0's document is in the group, F's key no longer confirms the warning.
        // [SCENARIO] IN46a: F (c4001) and F0 (c4000) share registration 1234567; the key is F0's, whether F0's document
        // comes first or last (decision 9). F0 joining after a read changes the key: the old one no longer confirms.
        var f0 = new Guid("00000000-0000-4000-8000-0000000c4000");
        const string expected = "INF-A:r:customer:00000000-0000-4000-8000-0000000c4000";
        var f0Sale = Sale(f0, Nov(lowerFirst ? 12 : 19), Services(1m, 600.00m));
        var fSale = Sale(CustomerF, Nov(lowerFirst ? 19 : 12), Services(1m, 600.00m));
        var kernel = KmdNovember(
            NewF(registrationNumber: "1234567"),
            new CreateCustomer(Id(), f0, "Foxtrot Holding OÜ", EstonianPostingGroups.Domestic, 14, "1234567", null, "Pärnu mnt 2, Tallinn", PartyVatTreatment.Domestic),
            lowerFirst ? f0Sale : fSale,
            lowerFirst ? fSale : f0Sale);

        var warning = Assert.Single((await DetailAsync(kernel, Kmd, November)).Preview.Warnings);

        Assert.Equal(expected, warning.Args!["confirmKey"]);
        Assert.Equal(expected, RegKey(InfA, "customer", CustomerF, f0));
        AssertUnconfirmed(kernel, FileConfirming(Kmd, November, null, RegKey(InfA, "customer", CustomerF)), "vat.file-return", (InfA, lowerFirst ? CustomerF : f0, expected));
        Assert.Equal([expected], Filed(Run(kernel, FileConfirming(Kmd, November, null, expected))).ConfirmedWarnings);
    }

    [Fact]
    public async Task IN47_a_party_whose_snapshot_changes_within_the_period_gets_one_key_per_partner_each_recorded_once()
    {
        // [SCENARIO] IN47: SI-7 to F without a number (4774.00), then F registered as 1234567 and SI-8 (2604.00): two
        // partners, two distinct keys, in first-document order.
        var kernel = KmdNovember(
            NewF(),
            Sale(CustomerF, Nov(12), Services(1m, 4774.00m)),
            new UpdateCustomer(Id(), CustomerF, RegistrationNumber: Optional.Of("1234567")),
            Sale(CustomerF, Nov(19), Services(1m, 2604.00m)));
        var byParty = FKey();
        var byRegistration = RegKey(InfA, "customer", CustomerF);

        var warnings = (await DetailAsync(kernel, Kmd, November)).Preview.Warnings;

        Assert.Equal(2, warnings.Count);
        AssertIsFWarning(kernel, warnings[0], 4774.00m, "SI-7", byParty);
        AssertIsFWarning(kernel, warnings[1], 2604.00m, "SI-8", byRegistration);
        AssertUnconfirmed(kernel, FileConfirming(Kmd, November, null, byParty, byParty), "vat.file-return", (InfA, CustomerF, byRegistration));

        var filed = Filed(Run(kernel, FileConfirming(Kmd, November, null, byRegistration, byParty, byParty, byRegistration)));
        Assert.Equal([byParty, byRegistration], filed.ConfirmedWarnings);
    }

    [Fact]
    public async Task IN47a_two_registration_groups_with_the_same_lowest_party_share_one_key_confirmed_once()
    {
        // [SCENARIO] IN47a: F registered 1234567 (SI-7), then C-1 (SI-8): two registration groups, two warnings, one
        // key INF-A:r:customer:{F} (decision 9); one confirmation covers both and is recorded once.
        var kernel = KmdNovember(
            NewF(registrationNumber: "1234567"),
            Sale(CustomerF, Nov(12), Services(1m, 1200.00m)),
            new UpdateCustomer(Id(), CustomerF, RegistrationNumber: Optional.Of("C-1")),
            Sale(CustomerF, Nov(19), Services(1m, 1200.00m)));
        const string key = "INF-A:r:customer:00000000-0000-4000-8000-0000000c4001";
        Assert.Equal(key, RegKey(InfA, "customer", CustomerF));

        var warnings = (await DetailAsync(kernel, Kmd, November)).Preview.Warnings;

        Assert.Equal(2, warnings.Count);
        AssertIsFWarning(kernel, warnings[0], 1200.00m, "SI-7", key);
        AssertIsFWarning(kernel, warnings[1], 1200.00m, "SI-8", key);
        // Decision 10: one refusal per unconfirmed key, so the shared key is named once.
        AssertUnconfirmed(kernel, File(Kmd, November), "vat.file-return", (InfA, CustomerF, key));
        AssertUnconfirmed(kernel, FileConfirming(Kmd, November, null, FKey()), "vat.file-return", (InfA, CustomerF, key));

        var filed = Filed(Run(kernel, FileConfirming(Kmd, November, null, key)));
        Assert.Equal([key], filed.ConfirmedWarnings);
        Assert.DoesNotContain(filed.ConfirmedWarnings!, k => k.Contains("1234567", StringComparison.Ordinal) || k.Contains("C-1", StringComparison.Ordinal));
    }

    // --- IN42 the fix by correction ------------------------------------------------------------------------------------

    [Fact]
    public async Task IN42_crediting_and_reposting_with_the_registration_number_lists_F_and_clears_the_warning()
    {
        // [SCENARIO] IN42.
        var kernel = FNovemberKernel(
            new UpdateCustomer(Id(), CustomerF, RegistrationNumber: Optional.Of("10000005")),
            SalesCredit("SI-7", Nov(30)),
            SalesCredit("SI-8", Nov(30)),
            Issued(CustomerF, Nov(30), "MA2600040", Services(1m, 4774.00m)),
            Issued(CustomerF, Nov(30), "MA2600041", Services(1m, 2604.00m)));

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;

        Assert.Empty(preview.Warnings);
        var rows = Annex(preview.Return, InfA).Rows.Where(r => r.PartyRegistrationNumber == "10000005").ToArray();
        Assert.Equal([("MA2600040", 4774.00m), ("MA2600041", 2604.00m)], rows.Select(r => (r.ListedNo, r.DocumentNet)).OrderBy(r => r.ListedNo, StringComparer.Ordinal).ToArray());
        Assert.All(rows, r => Assert.Equal(Foxtrot, r.PartyName));
        Assert.Null(Filed(Run(kernel, File(Kmd, November))).ConfirmedWarnings);
    }

    // --- IN43–IN45 the pack, the snapshot, replay ----------------------------------------------------------------------

    [Fact]
    public void IN43_the_pack_declares_confirm_on_INF_A_and_INF_B_and_ignore_on_VD()
    {
        // [SCENARIO] IN43.
        Assert.Equal(
            [(InfA, TaxReturnMissingIdentifier.Confirm), (InfB, TaxReturnMissingIdentifier.Confirm)],
            KmdReturn.Definition.Annexes.Select(a => (a.Code, a.MissingIdentifier)).ToArray());
        Assert.Equal(TaxReturnMissingIdentifier.Ignore, Assert.Single(VdReturn.Definition.Annexes, a => a.Code == VdReturn.BuyersAnnex).MissingIdentifier);
        Assert.Equal(TaxReturnMissingIdentifier.Ignore, TestReturnModule.Definition.Annexes[0].MissingIdentifier);
    }

    [Fact]
    public void IN44_the_snapshot_and_the_tax_return_line_carry_natural_person_as_set_never_derived()
    {
        // [SCENARIO] IN44: C unset (with numbers), P true, a third customer false, and F unset without numbers (no
        // derivation: still null).
        var q = new Guid("00000000-0000-4000-8000-0000000c4003");
        var kernel = KmdNovember(
            NewP(),
            NewF(),
            new CreateCustomer(Id(), q, "Quattro OÜ", EstonianPostingGroups.Domestic, 14, "10000006", null, "Turu 1, Tartu", PartyVatTreatment.Domestic, NaturalPerson: false),
            new CreateVendor(Id(), new Guid("00000000-0000-4000-8000-0000000f4002"), "Peeter Puusepp", EstonianPostingGroups.Domestic, 14, null, null, "Kase 2, Tartu", VatTreatment: PartyVatTreatment.Domestic, NaturalPerson: true));

        foreach (var (customer, expected) in new (Guid, bool?)[] { (CustomerC, null), (CustomerP, true), (q, false), (CustomerF, null) })
        {
            var result = Run(kernel, Sale(customer, Nov(12), Services(1m, 10.00m)));
            var invoice = OneEvent<SalesInvoicePosted>(result);
            Assert.Equal(expected, invoice.Customer!.NaturalPerson);
            Assert.All(result.Events.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)), l => Assert.Equal(expected, l.Party!.NaturalPerson));

            var memo = Run(kernel, SalesCredit(invoice.No, Nov(13)));
            Assert.Equal(expected, OneEvent<SalesCreditMemoPosted>(memo).Customer!.NaturalPerson);
        }

        var purchase = Run(kernel, Purchase(new Guid("00000000-0000-4000-8000-0000000f4002"), "PP-1", Nov(10), Nov(10), Bought(1m, 10.00m)));
        Assert.True(OneEvent<PurchaseInvoicePosted>(purchase).Vendor!.NaturalPerson);
        Assert.All(purchase.Events.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event)), l => Assert.True(l.Party!.NaturalPerson));
    }

    [Fact]
    public void IN45_replay_rebuilds_the_period_and_keeps_the_confirmed_keys_as_filed()
    {
        // [SCENARIO] IN45.
        var kernel = FNovemberKernel();
        Run(kernel, FileConfirming(Kmd, November, null, FKey()));

        ReplayAssert.RebuildsIdenticalState(kernel);

        var replayed = kernel.Replay();
        Assert.Equal(Json(Period(kernel, Kmd, November)), Json(Period(replayed, Kmd, November)));
        var stored = Assert.Single(replayed.Log.Select(e => e.Event).OfType<TaxReturnFiled>());
        Assert.Equal([FKey()], stored.ConfirmedWarnings);
    }
}
