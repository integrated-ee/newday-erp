using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns.Tests.VatReturnsWeb;
using static NewDay.Modules.TaxReturns.Tests.IssuedNumbers.IssuedNumbersTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.IssuedNumbers;

/// <summary>Test setup only: saves customer <paramref name="CustomerId"/>'s registration number exactly as given, as stored before #419.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="RegistrationNumber">The number as it was entered before normalisation, e.g. <c>" 1234 567"</c>.</param>
[ContractName("testlegacy-registration.set-customer-registration")]
public sealed record SetLegacyCustomerRegistration(Guid CommandId, Guid CustomerId, string RegistrationNumber) : Command(CommandId);

/// <summary>
/// Stands in for a database written before spec registration-normalisation: the only way to get a customer record whose
/// registration number has inner spaces once the Estonian pack normalises input. Never shipped (as the parties tests'
/// legacy module).
/// </summary>
public sealed class LegacyRegistrationModule : IModule
{
    public string Name => "testlegacy-registration";

    public void Register(IModuleBuilder builder) => builder.Handle<SetLegacyCustomerRegistration>((c, reads) =>
    {
        var stream = SalesStreams.Customer(reads.Context.Company, c.CustomerId);
        var state = reads.Get<CustomerState>(stream)!;
        return Decision.Save(stream, state with { RegistrationNumber = c.RegistrationNumber, Version = state.Version + 1 });
    });
}

/// <summary>
/// Stands in for the code before #419 when a period was filed: while <see cref="AsPosted"/> is true it serves KMD with
/// INF-A and INF-B reading registration numbers as posted ("filed before this change"). Never shipped.
/// </summary>
public sealed class PreChangeAnnexModule : IModule
{
    /// <summary>True to serve KMD as before this change.</summary>
    public bool AsPosted { get; set; }

    public string Name => "testlegacy-annex-form";

    public void Register(IModuleBuilder builder) => builder.Provide(TaxReturnSlots.Definitions, new Definitions(this));

    private sealed class Definitions(PreChangeAnnexModule owner) : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
            owner.AsPosted
                ? [.. previous.Select(d => d.Code == KmdReturn.Code ? d with { Annexes = [.. d.Annexes.Select(a => a with { RegistrationForm = TaxReturnRegistrationForm.AsPosted })] } : d)]
                : previous;
    }
}

/// <summary>
/// Spec <c>docs/specs/registration-normalisation.md</c> §2 (#419; issued-numbers open question 15, its IN46b is RG20):
/// INF-A and INF-B read posted registration numbers in the compact form, so one party is one partner, one listing and
/// one confirm key however its number was typed, while posted documents keep their snapshot. Kernel scenarios on the
/// Estonian company (RG20–RG24), calculator scenarios on hand-made tax lines (RG25–RG30), and the invariant "one party,
/// one partner, one key" (b).
/// </summary>
public sealed class RegistrationNormalisationAnnexTests
{
    private const string InfA = KmdReturn.SalesAnnex;

    private const string InfB = KmdReturn.PurchasesAnnex;

    private static readonly Guid CustomerF2 = new("00000000-0000-4000-8000-0000000c4004");

    private const string Holding = "Foxtrot Holding OÜ";

    /// <summary>The Estonian company with the November documents, the legacy module, and <paramref name="more"/>.</summary>
    private static InMemoryKernel Kernel(params Command[] more) =>
        NewKernel(TaxReturnTestData.Modules(new StrayPostingModule(), new LegacyRegistrationModule()), [.. NovemberDocuments(), .. more]);

    /// <summary>As <see cref="Kernel"/>, with <paramref name="preChange"/> installed and serving KMD as posted until switched off.</summary>
    private static InMemoryKernel PreChangeKernel(PreChangeAnnexModule preChange, params Command[] more)
    {
        preChange.AsPosted = true;
        return NewKernel(TaxReturnTestData.Modules(new StrayPostingModule(), new LegacyRegistrationModule(), preChange), [.. NovemberDocuments(), .. more]);
    }

    private static CreateCustomer NewF2(string? registration) =>
        new(Id(), CustomerF2, Holding, EstonianPostingGroups.Domestic, 14, registration, null, "Pärnu mnt 2, Tallinn", PartyVatTreatment.Domestic);

    private static UpdateCustomer UpdateF(string registration) => new(Id(), CustomerF, RegistrationNumber: Optional.Of(registration));

    private static SetLegacyCustomerRegistration LegacyF(string registration) => new(Id(), CustomerF, registration);

    /// <summary>
    /// The warning args (command-warnings.md section 7, #324): the party by kind, id and number, never by name.
    /// <paramref name="partyNumber"/> is the party record's number (read from the kernel), null where the test has no
    /// party record (the calculator-level tests, whose lines carry only a snapshot).
    /// </summary>
    private static string WarningArgs(string annex, Guid party, string? partyNumber, decimal amount, string documents, string key) => ExpectedArgs(
        [("annex", annex), .. PartyArgs("customer", party, partyNumber), ("amount", Text(amount)), ("threshold", "1000.00"), ("documents", documents), ("confirmKey", key)]);

    private static void AssertWarning(TypedError warning, Guid party, string? partyNumber, decimal amount, string documents, string key, string annex = InfA)
    {
        Assert.Equal((TaxReturnErrors.AnnexIdentifierMissing, "annexes", "annex-identifier"), (warning.Code, warning.Field, warning.Rule));
        Assert.Equal(WarningArgs(annex, party, partyNumber, amount, documents, key), ArgsJson(warning));
    }

    /// <summary>Filing without confirmation is refused with exactly one <c>vat.annex-identifier-unconfirmed</c> naming <paramref name="key"/>; nothing written.</summary>
    private static void AssertRefusedFor(InMemoryKernel kernel, Guid party, string key)
    {
        var log = kernel.Log.Count;
        foreach (var result in new[] { Simulate(kernel, File(Kmd, November)), Try(kernel, File(Kmd, November)) })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((TaxReturnErrors.AnnexIdentifierUnconfirmed, "confirmedWarnings"), (error.Code, error.Field));
            Assert.Equal(ExpectedArgs([("annex", InfA), .. PartyArgs(kernel, "customer", party), ("confirmKey", key)]), ArgsJson(error));
        }

        Assert.Equal(log, kernel.Log.Count);
    }

    private static TaxReturnAnnexRow[] RowsOf(TaxReturn taxReturn, string annex, params string[] parties) =>
        [.. Annex(taxReturn, annex).Rows.Where(r => parties.Contains(r.PartyName))];

    // --- RG20 (IN46b) input normalised: one partner ----------------------------------------------------------------------

    [Theory]
    [InlineData(" 1234567")]
    [InlineData("1234 567")]
    [InlineData("1234\u00A0567")]
    public async Task RG20_a_party_whose_number_was_typed_with_spaces_and_then_without_is_one_partner_with_one_key(string first)
    {
        var kernel = Kernel(
            NewF(registrationNumber: first),
            Sale(CustomerF, Nov(12), Services(1m, 4774.00m)),
            UpdateF("1234567"),
            Sale(CustomerF, Nov(19), Services(1m, 2604.00m)));
        var key = RegKey(InfA, "customer", CustomerF);
        Assert.Equal("INF-A:r:customer:00000000-0000-4000-8000-0000000c4001", key);

        var warnings = Missing((await DetailAsync(kernel, Kmd, November)).Preview.Warnings);

        AssertWarning(Assert.Single(warnings), CustomerF, CustomerNo(kernel, CustomerF), 7378.00m, "SI-7, SI-8", key);
        AssertRefusedFor(kernel, CustomerF, key);
        Assert.Equal([key], Filed(Run(kernel, FileConfirming(Kmd, November, null, key, key))).ConfirmedWarnings);
    }

    // --- RG21 a snapshot stored before this change -------------------------------------------------------------------------

    [Fact]
    public async Task RG21_an_old_snapshot_with_inner_spaces_keeps_them_and_still_groups_with_the_compact_number()
    {
        var kernel = Kernel(NewF(), LegacyF(" 1234 567"));
        var si7 = OneEvent<SalesInvoicePosted>(Run(kernel, Sale(CustomerF, Nov(12), Services(1m, 4774.00m))));
        Run(kernel, UpdateF("1234567"));
        Run(kernel, Sale(CustomerF, Nov(19), Services(1m, 2604.00m)));
        var key = RegKey(InfA, "customer", CustomerF);

        // Decision 5: the posted event is immutable and keeps the number as it was.
        Assert.Equal(" 1234 567", si7.Customer!.RegistrationNumber);
        Assert.Equal(" 1234 567", Assert.Single(kernel.Log.Select(e => e.Event).OfType<SalesInvoicePosted>(), e => e.No == "SI-7").Customer!.RegistrationNumber);

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;
        AssertWarning(Assert.Single(Missing(preview.Warnings)), CustomerF, CustomerNo(kernel, CustomerF), 7378.00m, "SI-7, SI-8", key);
        AssertRefusedFor(kernel, CustomerF, key);

        var replayed = kernel.Replay();
        Assert.Equal(Json(preview.Warnings), Json((await DetailAsync(replayed, Kmd, November)).Preview.Warnings));

        Assert.Equal([key], Filed(Run(kernel, FileConfirming(Kmd, November, null, key))).ConfirmedWarnings);
    }

    // --- RG21a a restore brings the old number back, and the annex still groups it ------------------------------------------

    [Fact]
    public async Task RG21a_a_restored_pre_change_number_is_posted_as_stored_and_grouped_with_the_rest()
    {
        var kernel = Kernel(NewF(registrationNumber: "1234567"), LegacyF(" 1234 567"));
        var legacyVersion = kernel.State<CustomerState>(SalesStreams.Customer(Company, CustomerF))!.Version;
        Run(kernel, Sale(CustomerF, Nov(12), Services(1m, 4774.00m)));
        Run(kernel, UpdateF("1234567"));
        Run(kernel, Sale(CustomerF, Nov(19), Services(1m, 2604.00m)));
        Run(kernel, new RestoreCustomerVersion(Id(), CustomerF, legacyVersion));

        var si9 = OneEvent<SalesInvoicePosted>(Run(kernel, Sale(CustomerF, Nov(26), Services(1m, 100.00m))));

        Assert.Equal(" 1234 567", si9.Customer!.RegistrationNumber);
        var warning = Assert.Single(Missing((await DetailAsync(kernel, Kmd, November)).Preview.Warnings));
        AssertWarning(warning, CustomerF, CustomerNo(kernel, CustomerF), 7478.00m, $"SI-7, SI-8, {si9.No}", RegKey(InfA, "customer", CustomerF));
    }

    // --- RG22 a matching number split by spaces reaches the threshold together ---------------------------------------------

    [Fact]
    public async Task RG22_two_halves_of_one_registry_code_reach_the_threshold_together_and_are_listed_under_the_compact_code()
    {
        var kernel = Kernel(
            NewF(),
            LegacyF("1000 0005"),
            Sale(CustomerF, Nov(12), Services(1m, 600.00m)),
            UpdateF("10000005"),
            Sale(CustomerF, Nov(19), Services(1m, 600.00m)));

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;

        Assert.Empty(Missing(preview.Warnings));
        var rows = RowsOf(preview.Return, InfA, Foxtrot);
        Assert.Equal(["SI-7", "SI-8"], rows.Select(r => r.DocumentNo).Order(StringComparer.Ordinal));
        Assert.All(rows, r => Assert.Equal("10000005", r.PartyRegistrationNumber));
        Assert.Equal(1200.00m, rows.Sum(r => r.DocumentNet));

        // The file names the compact code, never the spaced one (RG30).
        Assert.Contains("10000005", preview.File!.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("1000 0005", preview.File.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RG22a_a_period_filed_before_this_change_now_shows_amend_listing_both_documents()
    {
        var preChange = new PreChangeAnnexModule();
        var kernel = PreChangeKernel(
            preChange,
            NewF(),
            LegacyF("1000 0005"),
            Sale(CustomerF, Nov(12), Services(1m, 600.00m)),
            UpdateF("10000005"),
            Sale(CustomerF, Nov(19), Services(1m, 600.00m)));
        var filed = Filed(Run(kernel, File(Kmd, November)));
        Assert.Empty(RowsOf(filed.Return, InfA, Foxtrot)); // as posted: two partners of 600.00, left out

        preChange.AsPosted = false;
        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;

        Assert.Equal(TaxReturnNextStep.Amend, preview.Next);
        var change = Assert.Single(preview.Difference!.Annexes, a => a.Code == InfA);
        Assert.Equal([("SI-7", "10000005"), ("SI-8", "10000005")], change.Added.Where(r => r.PartyName == Foxtrot).Select(r => (r.DocumentNo, r.PartyRegistrationNumber)).OrderBy(r => r.DocumentNo, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(change.Removed, r => r.PartyName == Foxtrot);

        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Kmd, November)));
        Assert.Null(amended.ConfirmedWarnings);
        var amendedChange = Assert.Single(amended.Difference.Annexes, a => a.Code == InfA);
        Assert.Equal(["SI-7", "SI-8"], amendedChange.Added.Where(r => r.PartyName == Foxtrot).Select(r => r.DocumentNo).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(amendedChange.Removed, r => r.PartyName == Foxtrot);
    }

    // --- RG23 two parties, one compact number, the lowest id's key ----------------------------------------------------------

    [Fact]
    public async Task RG23_two_parties_whose_numbers_differ_only_in_spacing_are_one_partner_with_the_lowest_ids_key()
    {
        var kernel = Kernel(
            NewF(),
            LegacyF("1234 567"),
            NewF2("1234567"),
            Sale(CustomerF, Nov(12), Services(1m, 600.00m)),
            Sale(CustomerF2, Nov(19), Services(1m, 600.00m)));
        var key = RegKey(InfA, "customer", CustomerF, CustomerF2);
        Assert.Equal("INF-A:r:customer:00000000-0000-4000-8000-0000000c4001", key);

        var warning = Assert.Single(Missing((await DetailAsync(kernel, Kmd, November)).Preview.Warnings));

        AssertWarning(warning, CustomerF2, CustomerNo(kernel, CustomerF2), 1200.00m, "SI-7, SI-8", key);
        Assert.Equal([key], Filed(Run(kernel, FileConfirming(Kmd, November, null, key))).ConfirmedWarnings);
    }

    [Fact]
    public void RG23a_amending_a_period_filed_before_this_change_needs_only_the_groups_r_key()
    {
        var preChange = new PreChangeAnnexModule();
        var kernel = PreChangeKernel(
            preChange,
            NewF(),
            LegacyF("1234 567"),
            NewF2("1234567"),
            Sale(CustomerF, Nov(12), Services(1m, 600.00m)),
            Sale(CustomerF2, Nov(19), Services(1m, 600.00m)));
        Assert.Null(Filed(Run(kernel, File(Kmd, November))).ConfirmedWarnings); // as posted: two partners of 600.00, no warning
        preChange.AsPosted = false;
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(29), Services(1m, 100.00m)));
        var key = RegKey(InfA, "customer", CustomerF, CustomerF2);

        var log = kernel.Log.Count;
        foreach (var result in new[] { Simulate(kernel, Amend(Kmd, November)), Try(kernel, Amend(Kmd, November)) })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((TaxReturnErrors.AnnexIdentifierUnconfirmed, "confirmedWarnings"), (error.Code, error.Field));
            Assert.Equal(ExpectedArgs([("annex", InfA), .. PartyArgs(kernel, "customer", CustomerF2), ("confirmKey", key)]), ArgsJson(error));
            Assert.Equal("vat.amend-return", error.Suggestion?.Command);
        }

        Assert.Equal(log, kernel.Log.Count);
        var amended = OneEvent<TaxReturnAmended>(Run(kernel, AmendConfirming(Kmd, November, key)));
        Assert.Equal([key], amended.ConfirmedWarnings);
    }

    // --- RG24 hyphens are kept -------------------------------------------------------------------------------------------

    [Fact]
    public async Task RG24_a_hyphen_is_not_removed_so_a_foreign_id_does_not_become_a_registry_code()
    {
        var kernel = Kernel(
            NewF(registrationNumber: "1234567-8"),
            Sale(CustomerF, Nov(12), Services(1m, 1200.00m)),
            UpdateF("12345678"),
            Sale(CustomerF, Nov(19), Services(1m, 1200.00m)));

        var preview = (await DetailAsync(kernel, Kmd, November)).Preview;

        AssertWarning(Assert.Single(Missing(preview.Warnings)), CustomerF, CustomerNo(kernel, CustomerF), 1200.00m, "SI-7", RegKey(InfA, "customer", CustomerF));
        var row = Assert.Single(RowsOf(preview.Return, InfA, Foxtrot));
        Assert.Equal(("SI-8", "12345678"), (row.DocumentNo, row.PartyRegistrationNumber));
    }

    // --- RG25–RG30 the calculator on hand-made lines ----------------------------------------------------------------------

    /// <summary>KMD with INF-A and INF-B in <paramref name="form"/>: the calculator's behaviour apart from what the pack declares.</summary>
    private static TaxReturnDefinition KmdIn(TaxReturnRegistrationForm form) => KmdReturn.Definition with
    {
        Annexes = [.. KmdReturn.Definition.Annexes.Select(a => a with { RegistrationForm = form })],
    };

    private static TaxReturnParty Party(Guid id, string? registration, string kind = "customer", string? name = null) =>
        new(kind, id.ToString("D"), name ?? Foxtrot, registration, null, PartyVatTreatment.Domestic);

    private static TaxReturnLine SalesLine(string no, int day, decimal net, TaxReturnParty party) =>
        new(TaxDocumentKinds.SalesInvoice, no, Nov(day), null, TaxDirection.Sales, Nov(day), EstonianTaxCategories.Standard, TaxTreatment.Normal, 24m, net, Math.Round(net * 0.24m, 2), net, net + Math.Round(net * 0.24m, 2), party);

    private static TaxReturnLine PurchaseLine(string no, string vendorNo, int day, decimal net, TaxReturnParty party) =>
        new(TaxDocumentKinds.PurchaseInvoice, no, Nov(day), vendorNo, TaxDirection.Purchase, Nov(day), EstonianTaxCategories.Standard, TaxTreatment.Normal, 24m, net, Math.Round(net * 0.24m, 2), net, net + Math.Round(net * 0.24m, 2), party);

    private static IReadOnlyList<TypedError> WarningsOf(TaxReturnDefinition definition, params TaxReturnLine[] lines) =>
        TaxReturnCalculator.AnnexWarnings(definition, November, lines, _ => null);

    private static TaxReturn ReturnOf(TaxReturnDefinition definition, params TaxReturnLine[] lines) =>
        TaxReturnCalculator.Calculate(definition, November, lines, _ => null);

    [Fact]
    public void RG25_case_variants_of_one_number_are_one_partner()
    {
        var warnings = WarningsOf(
            KmdIn(TaxReturnRegistrationForm.Compact),
            SalesLine("SI-1", 3, 600.00m, Party(CustomerF, "q-1001")),
            SalesLine("SI-2", 4, 600.00m, Party(CustomerF, "Q-1001")));

        AssertWarning(Assert.Single(warnings), CustomerF, null, 1200.00m, "SI-1, SI-2", RegKey(InfA, "customer", CustomerF));
    }

    [Fact]
    public void RG26_INF_B_lists_a_vendors_spaced_and_compact_numbers_as_one_partner_under_the_compact_number()
    {
        var g = Party(VendorG, "1000\u00A00005", "vendor", GarageTools);
        var gCompact = g with { RegistrationNumber = "10000005" };

        var taxReturn = ReturnOf(KmdReturn.Definition, PurchaseLine("PI-1", "GT-1", 3, 600.00m, g), PurchaseLine("PI-2", "GT-2", 4, 600.00m, gCompact));

        var rows = Annex(taxReturn, InfB).Rows;
        Assert.Equal(["PI-1", "PI-2"], rows.Select(r => r.DocumentNo).Order(StringComparer.Ordinal));
        Assert.All(rows, r => Assert.Equal("10000005", r.PartyRegistrationNumber));
        Assert.Empty(WarningsOf(KmdReturn.Definition, PurchaseLine("PI-1", "GT-1", 3, 600.00m, g), PurchaseLine("PI-2", "GT-2", 4, 600.00m, gCompact)));
    }

    [Fact]
    public void RG27_the_pack_reads_INF_A_and_INF_B_in_the_compact_form_and_everything_else_as_posted()
    {
        Assert.Equal(
            [(InfA, TaxReturnRegistrationForm.Compact), (InfB, TaxReturnRegistrationForm.Compact)],
            KmdReturn.Definition.Annexes.Select(a => (a.Code, a.RegistrationForm)).ToArray());
        Assert.All(VdReturn.Definition.Annexes, a => Assert.Equal(TaxReturnRegistrationForm.AsPosted, a.RegistrationForm));
        Assert.All(TestReturnModule.Definition.Annexes, a => Assert.Equal(TaxReturnRegistrationForm.AsPosted, a.RegistrationForm));
        Assert.All(ConfirmReturnModule.Definition.Annexes, a => Assert.Equal(TaxReturnRegistrationForm.AsPosted, a.RegistrationForm));
    }

    [Fact]
    public void RG28_as_posted_the_core_default_keeps_spacing_variants_apart()
    {
        var warnings = WarningsOf(
            KmdIn(TaxReturnRegistrationForm.AsPosted),
            SalesLine("SI-7", 12, 4774.00m, Party(CustomerF, " 1234567")),
            SalesLine("SI-8", 19, 2604.00m, Party(CustomerF, "1234567")));

        Assert.Equal([(4774.00m, "SI-7"), (2604.00m, "SI-8")], warnings.Select(w => (decimal.Parse(w.Args!["amount"], CultureInfo.InvariantCulture), w.Args["documents"])).ToArray());
        Assert.All(warnings, w => Assert.Equal("INF-A:r:customer:00000000-0000-4000-8000-0000000c4001", w.Args!["confirmKey"])); // IN47a: one shared key
    }

    [Fact]
    public void RG29_a_number_with_nothing_left_after_compacting_is_a_partner_without_a_registration_number()
    {
        var warnings = WarningsOf(KmdIn(TaxReturnRegistrationForm.Compact), SalesLine("SI-7", 12, 1500.00m, Party(CustomerF, "\u200B")));

        AssertWarning(Assert.Single(warnings), CustomerF, null, 1500.00m, "SI-7", FKey());
    }

    [Fact]
    public void RG30_the_row_lists_the_compact_number()
    {
        var taxReturn = ReturnOf(KmdIn(TaxReturnRegistrationForm.Compact), SalesLine("SI-7", 12, 1500.00m, Party(CustomerF, " 1000 0005 ")));

        var row = Assert.Single(Annex(taxReturn, InfA).Rows);
        Assert.Equal(("SI-7", "10000005"), (row.DocumentNo, row.PartyRegistrationNumber));
        Assert.Empty(WarningsOf(KmdIn(TaxReturnRegistrationForm.Compact), SalesLine("SI-7", 12, 1500.00m, Party(CustomerF, " 1000 0005 "))));
    }

    [Fact]
    public void RG30_the_annex_compacts_a_foreign_partys_snapshot_too()
    {
        var foreign = new Guid("00000000-0000-4000-8000-0000000c4005");

        var warnings = WarningsOf(
            KmdIn(TaxReturnRegistrationForm.Compact),
            SalesLine("SI-7", 12, 600.00m, Party(foreign, "hrb 12345 b", name: "Werkzeug GmbH")),
            SalesLine("SI-8", 19, 600.00m, Party(foreign, "HRB 12345 B", name: "Werkzeug GmbH")));

        AssertWarning(Assert.Single(warnings), foreign, null, 1200.00m, "SI-7, SI-8", RegKey(InfA, "customer", foreign));
    }

    // --- invariant (b): one party, one partner, one key ---------------------------------------------------------------------

    /// <summary>Numbers in compact form: one matching <c>^[0-9]{8}$</c>, the others not.</summary>
    private static readonly string[] Pool = ["10000005", "1234567", "Q-1001", "1234567-8"];

    private static readonly char[] Removable = [' ', '\u00A0', '\u2007', '\u202F', '\t', '\u200B', '\uFEFF'];

    private static readonly decimal[] Amounts = [300.00m, 700.00m, 999.99m, 1200.00m];

    private static readonly Guid[] Parties = [.. Enumerable.Range(1, 3).Select(i => new Guid($"00000000-0000-4000-8000-0000000c500{i}"))];

    /// <summary>A variant of <paramref name="number"/>: random case per character, removable characters inserted at random positions.</summary>
    private static Gen<string> VariantOf(string number) =>
        Gen.Select(Gen.Bool.Array[number.Length], Gen.Int[0, Removable.Length - 1].Array[0, 4], Gen.Int[0, number.Length].Array[4], (cases, inserts, positions) =>
        {
            var chars = number.Select((ch, i) => cases[i] ? char.ToLowerInvariant(ch) : ch).ToList();
            for (var i = 0; i < inserts.Length; i++)
            {
                chars.Insert(Math.Min(positions[i], chars.Count), Removable[inserts[i]]);
            }

            return new string([.. chars]);
        });

    private sealed record Doc(int Party, string Registration, decimal Amount);

    private static readonly Gen<(string Number, Doc[] Docs)> Samples =
        Gen.Int[0, Pool.Length - 1].SelectMany(n =>
            Gen.Select(Gen.Int[0, Parties.Length - 1], VariantOf(Pool[n]), Gen.Int[0, Amounts.Length - 1], (p, v, a) => new Doc(p, v, Amounts[a]))
                .Array[1, 5]
                .Select(docs => (Pool[n], docs)));

    [Fact]
    public void Any_spacing_or_casing_variants_of_one_number_give_one_partner_one_listing_and_one_key_whatever_the_order()
    {
        var definition = KmdIn(TaxReturnRegistrationForm.Compact);
        Samples.Sample(sample =>
        {
            var lines = sample.Docs
                .Select((d, i) => SalesLine($"SI-{i + 1}", i + 1, d.Amount, Party(Parties[d.Party], d.Registration, name: $"Party {d.Party}")))
                .ToArray();
            var net = sample.Docs.Sum(d => d.Amount);
            var matches = sample.Number.All(char.IsAsciiDigit) && sample.Number.Length == 8;

            var taxReturn = ReturnOf(definition, lines);
            var warnings = Missing(WarningsOf(definition, lines));
            var rows = Annex(taxReturn, InfA).Rows.Where(r => r.PartyName.StartsWith("Party ", StringComparison.Ordinal)).ToArray();

            if (matches && net >= 1000m)
            {
                Assert.Equal(lines.Select(l => l.DocumentNo).Order(StringComparer.Ordinal), rows.Select(r => r.DocumentNo).Order(StringComparer.Ordinal));
                Assert.All(rows, r => Assert.Equal(sample.Number, r.PartyRegistrationNumber));
            }
            else
            {
                Assert.Empty(rows);
            }

            if (!matches && net >= 1000m)
            {
                var warning = Assert.Single(warnings);
                Assert.Equal(Text(net), warning.Args!["amount"]);
                Assert.Equal(string.Join(", ", lines.Select(l => l.DocumentNo)), warning.Args["documents"]);
                Assert.Equal(RegKey(InfA, "customer", [.. sample.Docs.Select(d => Parties[d.Party]).Distinct()]), warning.Args["confirmKey"]);
            }
            else
            {
                Assert.Empty(warnings);
            }

            // The order of the lines changes nothing.
            var reversed = lines.Reverse().ToArray();
            Assert.Equal(Json(taxReturn), Json(ReturnOf(definition, reversed)));
            Assert.Equal(Json(WarningsOf(definition, lines)), Json(WarningsOf(definition, reversed)));
        });
    }

    [Fact]
    public void A_hyphenated_number_and_its_digits_stay_two_partners_whatever_the_spacing()
    {
        var definition = KmdIn(TaxReturnRegistrationForm.Compact);
        var docs = Gen.Select(Gen.Bool, Gen.Int[0, Amounts.Length - 1], (hyphen, a) => (hyphen, a))
            .SelectMany(d => VariantOf(d.hyphen ? "1234567-8" : "12345678").Select(v => (Hyphen: d.hyphen, Registration: v, Amount: Amounts[d.a])))
            .Array[1, 6];
        docs.Sample(sample =>
        {
            var lines = sample.Select((d, i) => SalesLine($"SI-{i + 1}", i + 1, d.Amount, Party(CustomerF, d.Registration))).ToArray();
            var hyphenDocs = lines.Where((_, i) => sample[i].Hyphen).ToArray();
            var digitDocs = lines.Where((_, i) => !sample[i].Hyphen).ToArray();

            var rows = Annex(ReturnOf(definition, lines), InfA).Rows.Where(r => r.PartyName == Foxtrot).ToArray();
            var warnings = Missing(WarningsOf(definition, lines));

            var listed = digitDocs.Sum(l => l.DocumentNet) >= 1000m ? digitDocs.Select(l => l.DocumentNo).ToArray() : [];
            Assert.Equal(listed.Order(StringComparer.Ordinal), rows.Select(r => r.DocumentNo).Order(StringComparer.Ordinal));
            Assert.All(rows, r => Assert.Equal("12345678", r.PartyRegistrationNumber));

            if (hyphenDocs.Sum(l => l.DocumentNet) >= 1000m)
            {
                var warning = Assert.Single(warnings);
                Assert.Equal(string.Join(", ", hyphenDocs.Select(l => l.DocumentNo)), warning.Args!["documents"]);
                Assert.Equal(Text(hyphenDocs.Sum(l => l.DocumentNet)), warning.Args["amount"]);
            }
            else
            {
                Assert.Empty(warnings);
            }
        });
    }
}
