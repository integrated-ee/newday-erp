using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Banking.Tests.ProposalRules;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// docs/specs/bank-entry-rules.md BER31's confirm path and erratum BERE3 on the inbox (#549, from the #579 review). A
/// state-check refusal of <c>bank-import.confirm</c> is <c>kernel.rule-result-invalid</c> with ImportAll's prefix
/// (<c>statements[0]</c>) naming the statement and the line, and leaves the import pending. A bound provider's 500-character
/// document number never reaches the refusal recorded on the inbox item: the text names the application by index only.
/// The mailed statement is the inbox givens' S1 (one line F1, −2.50 on 5 Nov, bank reference F1); vendor V is the inbox
/// givens'.
/// </summary>
public sealed class BankRuleConfirmRefusalTests
{
    private const string Slot = "bank.entry-proposal";

    private static PartyRef V => PurchaseStreams.Party(VendorV);

    private static HandOnRig Rig(string provider)
    {
        var rig = new HandOnRig(extraModules: [new BankRuleToys(new BankSpy())]);
        Given(rig.Kernel, Person, new SetRuleBinding(Id(), Slot, provider));
        return rig;
    }

    private static string? ArgOf(TypedError error, string name) => error.Args is { } args && args.TryGetValue(name, out var value) ? value : null;

    [Fact]
    public async Task BER31_a_state_check_refusal_of_the_confirm_is_prefixed_names_the_statement_and_line_and_leaves_the_import_pending()
    {
        // [SCENARIO] BER31 (confirm path): proposed under toy.pass; then bound to toy.hint with a hint for F1 that applies
        // PI-9, no open item, before P confirms.
        var rig = Rig(BankRuleToys.Pass);
        Assert.Equal(InboxHandOnOutcomeKind.Proposed, (await rig.BankAsync(await rig.MailAsync(S1, "statement.xml"))).Kind);
        Given(rig.Kernel, Person, new SetRuleBinding(Id(), Slot, BankRuleToys.Hint));
        Given(rig.Kernel, Person, new SetToyBankHint(Id(), "F1", new BankProposedMatch(BankProposalKind.RecordMade, PendingBank.Custom, V, null, [new PaymentApplication("PI-9", 2.50m)])));

        var result = rig.Kernel.Execute(SignedInPerson, CommandPlan.Of(new ConfirmBankImport(Id(), ItemOf(S1))));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors, e => e.Code == KernelErrorCodes.RuleResultInvalid);
        Assert.Equal("statements[0]", error.Field);
        Assert.Equal((Slot, BankRuleToys.Hint, "1"), (ArgOf(error, "slot"), ArgOf(error, "provider"), ArgOf(error, "line")));
        Assert.False(string.IsNullOrEmpty(ArgOf(error, "statementId")));
        Assert.Equal("applications[0] (PI-9) is not an open item of this company.", ArgOf(error, "problem"));
        Assert.Equal(BankImportStatus.Pending, rig.Kernel.State<BankImportProposalState>(BankStreams.ImportProposal(Company, ItemOf(S1)))!.Status);
        Assert.DoesNotContain(rig.Kernel.Log, e => e.Event is BankEntryImported);
    }

    [Fact]
    public async Task BERE3_a_providers_500_character_document_is_not_in_the_refusal_recorded_on_the_inbox_item()
    {
        // [ERRATUM] BERE3: the hint for F1 applies a 500-character document number.
        var document = new string('A', 500);
        var rig = Rig(BankRuleToys.Hint);
        Given(rig.Kernel, Person, new SetToyBankHint(Id(), "F1", new BankProposedMatch(BankProposalKind.RecordMade, PendingBank.Custom, V, null, [new PaymentApplication(document, 2.50m)])));

        var outcome = await rig.BankAsync(await rig.MailAsync(S1, "statement.xml"));

        Assert.Equal(InboxHandOnOutcomeKind.Refused, outcome.Kind);
        var refused = Assert.IsType<InboxHandOnRefused>(Assert.Single(EventsOf(rig.Kernel, InboxIds.HandOnRefusalCommandId(Tenant, Company, ItemOf(S1)))).Event);
        var stored = Json(refused);
        Assert.DoesNotContain(document[..51], stored, StringComparison.Ordinal);
        Assert.DoesNotContain(document[..51], Json(outcome.Errors), StringComparison.Ordinal);
        Assert.Single(refused.Errors, e => e.Code == KernelErrorCodes.RuleResultInvalid && e.Field == "statements[0]");
        var error = Assert.Single(outcome.Errors!, e => e.Code == KernelErrorCodes.RuleResultInvalid);
        Assert.Equal("applications[0] is not an open item of this company.", ArgOf(error, "problem"));
    }
}
