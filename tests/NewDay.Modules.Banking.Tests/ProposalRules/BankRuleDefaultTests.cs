using NewDay.Kernel;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;
using static NewDay.Modules.Banking.Tests.ProposalRules.BankRulesKit;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>
/// docs/specs/bank-entry-rules.md §2, the default unchanged (BER3–BER6): with no binding record the built-in rule proposes
/// exactly what bank.md's matcher proposes, marks nothing, reads the binding once and reads only the facts of each entry's
/// direction (decision 4). BER100 covers the same on 300 generated worlds (<see cref="Ber100GoldenTests"/>).
/// </summary>
public sealed class BankRuleDefaultTests
{
    [Fact]
    public void BER3_an_unbound_import_of_S1_gives_B11s_proposals_with_provider_source_and_external_ref_null()
    {
        // [SCENARIO] BER3 (B10, B11): the same proposals, and every new member of every proposal null.
        var w = Plain();

        var result = Commit(w, S1());

        Assert.Equal(Json(B11()), Json(Imported(result)));
        foreach (var proposal in Imported(result).OfType<BankEntryProposal>())
        {
            Assert.Equal((null, null, null), (PendingBank.ProviderOf(proposal), PendingBank.SourceOf(proposal), PendingBank.ExternalRefOf(proposal)));
        }
    }

    [Fact]
    public void BER3_the_serialized_proposal_gains_only_null_provider_source_and_external_ref()
    {
        // [SCENARIO] BER3 / decision 8: the JSON change is additive; with the three null members removed the event is bank.md's.
        var w = Plain();

        var imported = All<BankEntryImported>(Commit(w, S1()))[0];
        var json = System.Text.Json.Nodes.JsonNode.Parse(Json(imported))!["proposal"]!.AsObject();

        Assert.Equal(
            ["applications", "externalRef", "kind", "party", "paymentNo", "provider", "rule", "source"],
            json.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Null(json["provider"]);
        Assert.Null(json["source"]);
        Assert.Null(json["externalRef"]);
    }

    [Fact]
    public void BER3_the_current_proposal_of_an_unbound_entry_is_the_imported_one_and_nothing_replaced_it()
    {
        // [SCENARIO] BER3 / BankEntries.ProposalOf: Replacement ?? Entry.Proposal.
        var w = Plain(S1());

        var state = Entry(w.Kernel, E1);

        Assert.Null(PendingBank.ReplacementOf(state));
        Assert.Null(PendingBank.ReplacementByOf(state));
        Assert.Equal(Json(state.Entry.Proposal), Json(PendingBank.ProposalOf(state)));
    }

    [Fact]
    public void BER4_the_read_set_has_the_binding_once_at_version_0_and_no_stream_of_the_other_direction()
    {
        // [SCENARIO] BER4: L3 (money out) carries the remittance text 2024, a valid 7-3-1 token. It is never looked up as a
        // reference, and the money-in lines' payer IBAN is never looked up as a vendor IBAN.
        var w = Plain();
        var s1 = S1();
        var lines = s1.Lines.ToArray();
        lines[2] = lines[2] with { RemittanceText = "2024" };

        var result = Commit(w, s1 with { Lines = lines });

        Assert.Equal(Json(B11()), Json(Imported(result)));
        var binding = RuleBindings.RecordOf(Company, Slot);
        var bindingReads = result.Steps.SelectMany(s => s.Reads).Where(r => r.Stream == binding).ToArray();
        Assert.Single(bindingReads);
        Assert.Equal(0L, Assert.IsType<VersionRead>(bindingReads[0]).Version);
        Assert.False(HasRead(result, PaymentStreams.Reference(Company, "2024")), "a money-out line's token was looked up as a reference");
        Assert.DoesNotContain(ReadStreams(result), s => s == $"purchasing.vendor-iban/{Company.Value:D}:{PayerIban}");
    }

    [Fact]
    public void BER5_every_valid_token_of_a_money_in_line_is_read_even_after_one_already_matched()
    {
        // [SCENARIO] BER5: scheme EE-731; SI-2 reference 26; a document of C with reference 2024 (7-3-1 valid) that is not
        // open (here SI-3, a golden item settled in full: the shipped sales numbering cannot give SI-3 the reference 2024).
        // Today's matcher stops at 26; the gatherer reads 2024 and SI-3's item too. REF and ARVE fail the check digits and
        // are never looked up.
        var w = World(toys: false, extra: [new GoldenItemsModule()]);
        Given(w.Kernel, P, new OpenGoldenItem(Id(), "SI-3", CustomerC, CustomerName, Eur, 50.00m, "2024"));
        Given(w.Kernel, P, BankTestData.Receive(50.00m, applications: Apply("SI-3")));

        var result = Commit(w, Statement("LHV-BER5", 0m, Credit(124.00m, remittance: "ref 26, arve 2024", bankRef: "R5")));

        Assert.Equal(
            Json(PendingBank.Proposal(BankProposalKind.RecordReceived, BankProposalRules.RemittanceReference, C, null, [Apply("SI-2", 124.00m)])),
            Json(Imported(result)[0]));
        Assert.True(HasRead(result, PaymentStreams.Reference(Company, "2024")), "the second valid token was not read");
        Assert.True(HasRead(result, PaymentStreams.OpenItem(Company, "SI-3")), "the second token's item was not read, so a change to it would not rerun the import");
        Assert.False(HasRead(result, PaymentStreams.Reference(Company, "REF")));
        Assert.False(HasRead(result, PaymentStreams.Reference(Company, "ARVE")));
    }

    [Fact]
    public void BER6_a_duplicate_entry_gets_no_proposal_and_the_bound_provider_is_not_asked_for_it()
    {
        // [SCENARIO] BER6 (B15): S2's second line repeats L4's bank reference A4.
        var w = World(more: S1());
        Bind(w, BankRuleToys.Pass);
        var s2 = Statement(S2Id, 555.50m, Credit(1.00m, bankRef: "B9"), Debit(2.50m, bankRef: "A4"));

        var result = Commit(w, s2);

        var entries = All<BankEntryImported>(result).OrderBy(e => e.Line).ToArray();
        Assert.Equal(E4, entries[1].DuplicateOf);
        Assert.Null(entries[1].Proposal);
        Assert.Equal(1, w.Spy[BankRuleToys.Pass]);
        Assert.Equal(EntryId(S2Id, 1), Assert.Single(w.Spy.Asks).Request.EntryId);
    }
}
