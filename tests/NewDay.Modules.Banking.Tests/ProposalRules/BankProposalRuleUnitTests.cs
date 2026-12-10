using System.Reflection;
using NewDay.Kernel;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Banking.Tests.ProposalRules.BankRulesKit;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// docs/specs/bank-entry-rules.md *Model*: the built-in rule (<c>BankProposalRules.BuiltIn</c>, today's choice over the
/// gathered facts: rule order, filters, the single-party test, allocation in opening order), the shared checks
/// (<c>BankProposalRules.Problems</c>, checks 1–6 in order) and the slot check (<c>BankProposalRules.Check</c>), on
/// requests built by hand, so each test isolates one rule of the model. Also the error texts of the Labels table.
/// </summary>
public sealed class BankProposalRuleUnitTests
{
    private static readonly Guid Entry = new("00000000-0000-4000-8000-0000000e0001");
    private static readonly Guid VendorV = BankTestData.VendorV;
    private static readonly Guid VendorW = BankTestData.VendorW;
    private static readonly DateOnly Nov5 = new(2026, 11, 5);
    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    private static PartyRef C => SalesStreams.Party(BankTestData.CustomerC);

    private static PartyRef D => SalesStreams.Party(BankTestData.CustomerD);

    private static PartyRef V => PurchaseStreams.Party(VendorV);

    private static BankOpenItemCandidate Item(string no, PartyRef party, decimal remaining, string currency = "EUR", OpenItemRole role = OpenItemRole.Invoice) =>
        new(no, party, role, currency, remaining, Nov5, Nov5.AddDays(14));

    private static BankReferenceCandidate Structured(string reference, params BankOpenItemCandidate[] items) => new(reference, BankReferenceSource.Structured, items);

    private static BankReferenceCandidate Token(string reference, params BankOpenItemCandidate[] items) => new(reference, BankReferenceSource.Remittance, items);

    private static BankEntryProposalRequest Request(
        decimal amount,
        IReadOnlyList<BankReferenceCandidate>? references = null,
        BankPaymentCandidate? payment = null,
        IReadOnlyList<BankVendorCandidate>? vendors = null,
        int decimals = 2) =>
        new(BankTestData.Company, Entry, "LHV", "1020", Nov20, Nov20, amount, "EUR", decimals, "A1", payment?.PaymentNo, vendors is null ? null : BankTestData.IbanA, null,
            references ?? [], payment, vendors ?? []);

    private static BankPaymentCandidate Payment(string no = "PM-1", bool reversed = false, bool fits = true, Guid? matched = null) =>
        new(no, PaymentDirection.Made, V, 1000.00m, "EUR", Nov20, reversed, fits, matched);

    private static BankVendorCandidate Vendor(Guid id, params BankOpenItemCandidate[] items) => new(id, PurchaseStreams.Party(id), items);

    private static BankProposedMatch? Answer(BankEntryProposalRequest request) => PendingBank.BuiltIn(request).Match;

    private static string Text(BankProposedMatch? match) => BankTestData.Json(match);

    private static string Expected(BankProposalKind kind, string rule, PartyRef? party, string? paymentNo, params PaymentApplication[] applications) =>
        BankTestData.Json(new BankProposedMatch(kind, rule, party, paymentNo, applications));

    // ==== the built-in rule, money in ==========================================================================================

    [Fact]
    public void BuiltIn_the_structured_candidate_applies_its_kept_items_up_to_the_entry_amount()
    {
        // B22/B23 over the request: min(Remaining, left) in order while left > 0.
        var request = Request(500.00m, [Structured("13", Item("SI-1", C, 434.00m))]);

        Assert.Equal(Expected(BankProposalKind.RecordReceived, BankProposalRules.Reference, C, null, new PaymentApplication("SI-1", 434.00m)), Text(Answer(request)));
    }

    [Fact]
    public void BuiltIn_allocates_in_opening_order_and_stops_when_nothing_is_left()
    {
        var request = Request(120.00m, [Structured("13", Item("SI-1", C, 100.00m), Item("SI-4", C, 50.00m), Item("SI-5", C, 30.00m))]);

        Assert.Equal(
            Expected(BankProposalKind.RecordReceived, BankProposalRules.Reference, C, null, new PaymentApplication("SI-1", 100.00m), new PaymentApplication("SI-4", 20.00m)),
            Text(Answer(request)));
    }

    [Fact]
    public void BuiltIn_keeps_only_invoices_with_something_open_in_the_entry_currency()
    {
        var request = Request(
            100.00m,
            [Structured("13", Item("CM-1", C, 40.00m, role: OpenItemRole.CreditMemo), Item("SI-9", C, 60.00m, "USD"), Item("SI-8", C, -5.00m), Item("SI-1", C, 70.00m))]);

        Assert.Equal(Expected(BankProposalKind.RecordReceived, BankProposalRules.Reference, C, null, new PaymentApplication("SI-1", 70.00m)), Text(Answer(request)));
    }

    [Fact]
    public void BuiltIn_skips_a_candidate_whose_kept_items_have_two_parties_and_tries_the_next_token()
    {
        // The single-party test; the next candidate is a remittance token, so its rule is remittance-reference and its party D.
        var request = Request(
            50.00m,
            [Structured("13", Item("SI-1", C, 434.00m), Item("GX-1", D, 20.00m)), Token("26", Item("SI-2", D, 124.00m))]);

        Assert.Equal(Expected(BankProposalKind.RecordReceived, BankProposalRules.RemittanceReference, D, null, new PaymentApplication("SI-2", 50.00m)), Text(Answer(request)));
    }

    [Fact]
    public void BuiltIn_a_second_party_dropped_by_the_filters_does_not_block_the_candidate()
    {
        // "the kept items have more than one party": D's item is in USD, so only C's item is kept.
        var request = Request(50.00m, [Structured("13", Item("SI-1", C, 434.00m), Item("GX-1", D, 20.00m, "USD"))]);

        Assert.Equal(Expected(BankProposalKind.RecordReceived, BankProposalRules.Reference, C, null, new PaymentApplication("SI-1", 50.00m)), Text(Answer(request)));
    }

    [Fact]
    public void BuiltIn_a_first_token_that_finds_nothing_falls_through_to_a_later_token()
    {
        var request = Request(124.00m, [Token("2024"), Token("26", Item("SI-2", C, 124.00m))]);

        Assert.Equal(Expected(BankProposalKind.RecordReceived, BankProposalRules.RemittanceReference, C, null, new PaymentApplication("SI-2", 124.00m)), Text(Answer(request)));
    }

    [Fact]
    public void BuiltIn_money_in_with_no_candidate_answering_is_null()
    {
        Assert.Null(Answer(Request(124.00m)));
        Assert.Null(Answer(Request(124.00m, [Token("26", Item("SI-2", C, 0.00m))])));
    }

    [Fact]
    public void BuiltIn_money_in_never_uses_the_money_out_facts()
    {
        Assert.Null(Answer(Request(1000.00m, payment: Payment(), vendors: [Vendor(VendorV, Item("PI-1", V, -1000.00m))])));
    }

    // ==== the built-in rule, money out =========================================================================================

    [Fact]
    public void BuiltIn_an_unlinked_fitting_end_to_end_payment_is_linked()
    {
        Assert.Equal(Expected(BankProposalKind.LinkPayment, BankProposalRules.EndToEndId, null, "PM-1"), Text(Answer(Request(-1000.00m, payment: Payment()))));
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    public void BuiltIn_a_reversed_unfitting_or_linked_payment_falls_through_to_the_vendor_iban(bool reversed, bool fits, bool matched)
    {
        var request = Request(-1000.00m, payment: Payment(reversed: reversed, fits: fits, matched: matched ? Guid.NewGuid() : null), vendors: [Vendor(VendorV, Item("PI-1", V, -1000.00m))]);

        Assert.Equal(Expected(BankProposalKind.RecordMade, BankProposalRules.VendorIban, V, null, new PaymentApplication("PI-1", 1000.00m)), Text(Answer(request)));
    }

    [Fact]
    public void BuiltIn_the_vendor_iban_needs_exactly_one_vendor_and_exactly_one_item_of_that_amount_and_currency()
    {
        Assert.Null(Answer(Request(-1000.00m, vendors: [Vendor(VendorV, Item("PI-1", V, -1000.00m)), Vendor(VendorW, Item("PI-2", PurchaseStreams.Party(VendorW), -1000.00m))])));
        Assert.Null(Answer(Request(-1000.00m, vendors: [Vendor(VendorV, Item("PI-1", V, -1000.00m), Item("PI-3", V, -1000.00m))])));
        Assert.Null(Answer(Request(-1000.00m, vendors: [Vendor(VendorV, Item("PI-1", V, -999.99m))])));
        Assert.Null(Answer(Request(-1000.00m, vendors: [Vendor(VendorV, Item("PI-1", V, -1000.00m, "USD"))])));
        Assert.Null(Answer(Request(-1000.00m, vendors: [])));

        // Another item of another amount or currency beside the one that fits does not block it.
        Assert.Equal(
            Expected(BankProposalKind.RecordMade, BankProposalRules.VendorIban, V, null, new PaymentApplication("PI-1", 1000.00m)),
            Text(Answer(Request(-1000.00m, vendors: [Vendor(VendorV, Item("PI-4", V, -250.00m), Item("PI-1", V, -1000.00m), Item("PI-5", V, -1000.00m, "USD"))]))));
    }

    [Fact]
    public void BuiltIn_money_out_never_uses_the_reference_candidates()
    {
        Assert.Null(Answer(Request(-434.00m, [Structured("13", Item("SI-1", C, 434.00m))])));
    }

    // ==== Problems: checks 1–6 =================================================================================================

    private static BankProposedMatch Match(BankProposalKind kind, PartyRef? party, string? paymentNo, params PaymentApplication[] applications) =>
        new(kind, PendingBank.Custom, party, paymentNo, applications);

    private static (int, string, string) P(int check, string field) => (check, field, CheckText[check]);

    [Fact]
    public void Problems_a_valid_match_has_none()
    {
        Assert.Empty(PendingBank.Problems(124.00m, 2, Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-2", 124.00m))));
        Assert.Empty(PendingBank.Problems(124.00m, 2, Match(BankProposalKind.RecordReceived, C, null)));
        Assert.Empty(PendingBank.Problems(-1000.00m, 2, Match(BankProposalKind.LinkPayment, null, "PM-1")));
        Assert.Empty(PendingBank.Problems(-1000.00m, 2, Match(BankProposalKind.RecordMade, V, null, new PaymentApplication("PI-1", 1000.00m))));
    }

    [Fact]
    public void Problems_check_1_the_kind_fits_the_direction()
    {
        Assert.Equal([P(1, "kind")], PendingBank.Problems(-10.00m, 2, Match(BankProposalKind.RecordReceived, C, null)));
        Assert.Equal([P(1, "kind")], PendingBank.Problems(10.00m, 2, Match(BankProposalKind.RecordMade, V, null)));
    }

    [Fact]
    public void Problems_check_2_only_the_built_in_codes_and_custom()
    {
        foreach (var rule in new[] { BankProposalRules.Reference, BankProposalRules.RemittanceReference, BankProposalRules.EndToEndId, BankProposalRules.VendorIban, PendingBank.Custom })
        {
            Assert.Empty(PendingBank.Problems(10.00m, 2, new BankProposedMatch(BankProposalKind.RecordReceived, rule, C, null, [])));
        }

        foreach (var rule in new[] { PendingBank.External, "Custom", "", "acme", BankRuleToys.FreeRuleCode })
        {
            Assert.Equal([(2, "rule", CheckText[2])], PendingBank.Problems(10.00m, 2, new BankProposedMatch(BankProposalKind.RecordReceived, rule, C, null, [])));
        }
    }

    [Fact]
    public void Problems_check_3_a_receipt_needs_a_customer_and_a_payment_made_a_vendor()
    {
        Assert.Equal([P(3, "partyId")], PendingBank.Problems(10.00m, 2, Match(BankProposalKind.RecordReceived, null, null)));
        Assert.Equal([P(3, "partyId")], PendingBank.Problems(10.00m, 2, Match(BankProposalKind.RecordReceived, V, null)));
        Assert.Equal([P(3, "partyId")], PendingBank.Problems(-10.00m, 2, Match(BankProposalKind.RecordMade, C, null)));
    }

    [Fact]
    public void Problems_check_4_reports_the_first_offending_member_in_the_order_party_applications_payment()
    {
        Assert.Equal([P(4, "partyId")], PendingBank.Problems(-10.00m, 2, Match(BankProposalKind.LinkPayment, C, null, new PaymentApplication("PI-1", 1.00m))));
        Assert.Equal([P(4, "applications")], PendingBank.Problems(-10.00m, 2, Match(BankProposalKind.LinkPayment, null, null, new PaymentApplication("PI-1", 1.00m))));
        Assert.Equal([P(4, "paymentNo")], PendingBank.Problems(-10.00m, 2, Match(BankProposalKind.LinkPayment, null, null)));
        Assert.Equal([P(4, "paymentNo")], PendingBank.Problems(-10.00m, 2, Match(BankProposalKind.LinkPayment, null, "")));
        Assert.Equal([P(4, "paymentNo")], PendingBank.Problems(-10.00m, 2, Match(BankProposalKind.LinkPayment, null, new string('9', 51))));
        Assert.Empty(PendingBank.Problems(-10.00m, 2, Match(BankProposalKind.LinkPayment, null, new string('9', 50))));
        Assert.Equal([P(4, "paymentNo")], PendingBank.Problems(10.00m, 2, Match(BankProposalKind.RecordReceived, C, "PM-1")));
    }

    [Fact]
    public void Problems_check_5_one_failure_per_application_on_its_member()
    {
        var match = Match(
            BankProposalKind.RecordReceived,
            C,
            null,
            new PaymentApplication("SI-1", 1.00m),
            new PaymentApplication(" ", 1.00m),
            new PaymentApplication("SI-1", 1.00m),
            new PaymentApplication("SI-3", null),
            new PaymentApplication("SI-4", 0.00m),
            new PaymentApplication("SI-5", -1.00m),
            new PaymentApplication("SI-6", 1.001m),
            new PaymentApplication("SI-7", 1.00m, true));

        Assert.Equal(
            [
                P(5, "applications[1].documentNo"), P(5, "applications[2].documentNo"), P(5, "applications[3].amount"), P(5, "applications[4].amount"),
                P(5, "applications[5].amount"), P(5, "applications[6].amount"), P(5, "applications[7].writeOffRemainder"),
            ],
            PendingBank.Problems(1000.00m, 2, match));
    }

    [Fact]
    public void Problems_check_5_trailing_zeros_do_not_count_and_the_precision_is_the_currencys()
    {
        Assert.Empty(PendingBank.Problems(10.00m, 2, Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-1", 1.000000m))));
        Assert.Equal([P(5, "applications[0].amount")], PendingBank.Problems(10m, 0, Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-1", 1.5m))));
        Assert.Empty(PendingBank.Problems(10.000m, 3, Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-1", 1.005m))));
    }

    [Fact]
    public void Problems_check_5_more_than_100_applications_is_one_failure_on_applications()
    {
        PaymentApplication[] many = [.. Enumerable.Range(1, 101).Select(i => new PaymentApplication("SI-" + i, 0.01m))];

        var problems = PendingBank.Problems(1000.00m, 2, Match(BankProposalKind.RecordReceived, C, null, many));

        Assert.Equal([P(5, "applications")], problems);
        Assert.Empty(PendingBank.Problems(1000.00m, 2, Match(BankProposalKind.RecordReceived, C, null, many[..100])));
    }

    [Fact]
    public void Problems_check_6_the_sum_within_the_entry_and_only_when_check_5_found_nothing()
    {
        Assert.Equal([P(6, "applications")], PendingBank.Problems(124.00m, 2, Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-1", 100.00m), new PaymentApplication("SI-2", 24.01m))));
        Assert.Empty(PendingBank.Problems(124.00m, 2, Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-1", 100.00m), new PaymentApplication("SI-2", 24.00m))));
        // BERE2: one amount above |entry| is check 5 on its amount, before any sum.
        Assert.Equal([P(5, "applications[0].amount")], PendingBank.Problems(-124.00m, 2, Match(BankProposalKind.RecordMade, V, null, new PaymentApplication("PI-1", 124.01m))));
        Assert.Equal([P(6, "applications")], PendingBank.Problems(-124.00m, 2, Match(BankProposalKind.RecordMade, V, null, new PaymentApplication("PI-1", 124.00m), new PaymentApplication("PI-2", 0.01m))));
        Assert.Equal([P(5, "applications[0].amount")], PendingBank.Problems(124.00m, 2, Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-1", 500.001m))));
    }

    [Fact]
    public void Problems_reports_every_check_in_order()
    {
        var problems = PendingBank.Problems(-10.00m, 2, new BankProposedMatch(BankProposalKind.RecordReceived, "x", V, "PM-1", [new PaymentApplication("", 1.00m)]));

        Assert.Equal([P(1, "kind"), (2, "rule", CheckText[2]), P(3, "partyId"), P(4, "paymentNo"), P(5, "applications[0].documentNo")], problems);
    }

    // ==== the slot check =======================================================================================================

    [Fact]
    public void Check_a_null_match_passes_and_otherwise_the_first_problem_is_the_text()
    {
        var request = Request(124.00m);

        Assert.Null(PendingBank.Check(request, new BankEntryProposalResult(null)));
        Assert.Null(PendingBank.Check(request, new BankEntryProposalResult(Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-2", 124.00m)))));
        Assert.Equal(CheckText[1], PendingBank.Check(request, new BankEntryProposalResult(new BankProposedMatch(BankProposalKind.RecordMade, "x", V, null, []))));
        Assert.Equal(CheckText[5], PendingBank.Check(request, new BankEntryProposalResult(Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-2", 124.01m))))); // BERE2
        Assert.Equal(CheckText[6], PendingBank.Check(request, new BankEntryProposalResult(Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-1", 124.00m), new PaymentApplication("SI-2", 0.01m)))));
    }

    [Fact]
    public void Check_uses_the_requests_amount_and_precision()
    {
        var request = Request(10m, decimals: 0);

        Assert.Equal(CheckText[5], PendingBank.Check(request, new BankEntryProposalResult(Match(BankProposalKind.RecordReceived, C, null, new PaymentApplication("SI-2", 1.5m)))));
    }

    // ==== error texts (Labels) =================================================================================================

    /// <summary>The Labels table, with erratum BERE3's form: <c>{application}</c> always, <c>[ ({document})]</c> only when the value is safe.</summary>
    public static TheoryData<string, string, string> ErrorTexts() => new()
    {
        { "bank-entry.proposal-invalid", "The proposal does not fit the entry: {problem}", "Ettepanek ei sobi kandega: {problem}" },
        { "bank-entry.proposal-document-not-open", "{application}[ ({document})] is not an open item of this company.", "{application}[ ({document})] ei ole selle ettevõtte avatud kirje." },
        { "bank-entry.proposal-document-mismatch", "{application}[ ({document})] belongs to another party, is in another currency, or is on the other side of the entry.", "{application}[ ({document})] kuulub teisele osapoolele, on teises valuutas või kande teisel poolel." },
        { "bank-entry.proposal-amount-exceeds-open", "{application}[ ({document})] has only {open} open.", "{application}[ ({document})]: avatud on ainult {open}." },
        { "bank-entry.proposal-party-not-found", "No customer or vendor has the id[ {party}].", "Ühelgi kliendil ega hankijal pole tunnust[ {party}]." },
        { "bank-entry.source-invalid", "The source is 1–{max} letters, digits, dots, underscores or hyphens.", "Lähtesüsteem on 1–{max} tähte, numbrit, punkti, alakriipsu või sidekriipsu." },
        { "bank-entry.external-ref-invalid", "The external reference is 1–{max} letters, digits or the characters . _ : / # -.", "Väline viide on 1–{max} tähte, numbrit või märki . _ : / # -." },
    };

    [Theory]
    [MemberData(nameof(ErrorTexts))]
    public void Labels_each_new_error_code_has_the_spec_text_in_en_and_et(string code, string en, string et)
    {
        // Labels table. Named by string: the constant is found by its value among the Banking assembly's error classes.
        var field = typeof(BankModule).Assembly.GetTypes()
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
            .SingleOrDefault(f => f.IsLiteral && f.FieldType == typeof(string) && (string?)f.GetRawConstantValue() == code);
        Assert.True(field is not null, $"No public constant of the Banking module has the value {code}.");
        var texts = field!.GetCustomAttributes<TextAttribute>().ToDictionary(t => t.Language, t => t.Text, StringComparer.Ordinal);

        Assert.Equal(en, texts.GetValueOrDefault("en"));
        Assert.Equal(et, texts.GetValueOrDefault("et"));
    }
}
