using NewDay.Kernel;
using NewDay.Modules.Banking;
using NewDay.Modules.Banking.Tests.ProposalRules;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// docs/specs/bank-entry-rules.md BER31 (decisions 1, 6 and 14, and inbox-hand-on IN70–IN79): <c>bank-import.propose</c>
/// and <c>bank-import.confirm</c> ask <c>bank.entry-proposal</c> through the import handler. The confirmed entries carry
/// the bound provider's proposal; a state-check refusal of the propose is prefixed <c>statements[0]</c> by ImportAll and
/// names the statement and line; a refusal the kernel raises has no field; both are recorded on the inbox item. The
/// mailed statement is the inbox givens' S1 (one line F1, −2.50 on 5 Nov, bank reference F1), so the toy hints are keyed
/// on F1 and use the inbox givens' vendor V.
/// </summary>
public sealed class BankRuleHandOnTests
{
    private const string Slot = "bank.entry-proposal";

    private static PartyRef V => PurchaseStreams.Party(VendorV);

    private static (HandOnRig Rig, BankSpy Spy) Rig(string provider, BankProposedMatch? hint = null)
    {
        var spy = new BankSpy();
        var rig = new HandOnRig(extraModules: [new BankRuleToys(spy)]);
        Given(rig.Kernel, Person, new SetRuleBinding(Id(), Slot, provider));
        if (hint is not null)
        {
            Given(rig.Kernel, Person, new SetToyBankHint(Id(), "F1", hint));
        }

        return (rig, spy);
    }

    private static string? ArgOf(TypedError error, string name) => error.Args is { } args && args.TryGetValue(name, out var value) ? value : null;

    [Fact]
    public async Task BER31_the_confirmed_import_carries_the_bound_providers_proposal_and_reads_the_binding_and_the_hint()
    {
        // [SCENARIO] BER31: the proposal commits as IN70; on confirm, the entry's proposal is the hint's, Provider toy.hint.
        var (rig, _) = Rig(BankRuleToys.Hint, new BankProposedMatch(BankProposalKind.RecordMade, PendingBank.Custom, V, null, []));
        var outcome = await rig.BankAsync(await rig.MailAsync(S1, "statement.xml"));
        Assert.Equal(InboxHandOnOutcomeKind.Proposed, outcome.Kind);

        var confirmed = Ok(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), ItemOf(S1)));

        var entry = Assert.Single(confirmed.Events.Select(e => e.Event).OfType<BankEntryImported>());
        Assert.Equal(
            Json(PendingBank.Proposal(BankProposalKind.RecordMade, PendingBank.Custom, V, null, [], provider: BankRuleToys.Hint)),
            Json(entry.Proposal));
        var reads = confirmed.Steps.SelectMany(s => s.Reads).OfType<VersionRead>().ToArray();
        Assert.Contains(reads, r => r.Stream == RuleBindings.RecordOf(Company, Slot) && r.Version == 1);
        Assert.Contains(reads, r => r.Stream == BankRuleToys.HintOf(Company, "F1") && r.Version == 1);
    }

    [Fact]
    public async Task BER31_a_state_check_refusal_of_the_propose_is_prefixed_names_the_line_and_is_recorded_on_the_item()
    {
        // [SCENARIO] BER31 (the spec's toy.closed-doc case, on a money-out line): the hint applies PI-9, which is no open item.
        var (rig, _) = Rig(BankRuleToys.Hint, new BankProposedMatch(BankProposalKind.RecordMade, PendingBank.Custom, V, null, [new PaymentApplication("PI-9", 2.50m)]));

        var outcome = await rig.BankAsync(await rig.MailAsync(S1, "statement.xml"));

        Assert.Equal(InboxHandOnOutcomeKind.Refused, outcome.Kind);
        var error = Assert.Single(outcome.Errors!, e => e.Code == KernelErrorCodes.RuleResultInvalid);
        Assert.Equal("statements[0]", error.Field);
        Assert.Equal((Slot, BankRuleToys.Hint, "1"), (ArgOf(error, "slot"), ArgOf(error, "provider"), ArgOf(error, "line")));
        Assert.NotNull(ArgOf(error, "statementId"));
        var refused = Assert.IsType<InboxHandOnRefused>(Assert.Single(EventsOf(rig.Kernel, InboxIds.HandOnRefusalCommandId(Tenant, Company, ItemOf(S1)))).Event);
        Assert.Contains(refused.Errors, e => e.Code == KernelErrorCodes.RuleResultInvalid && e.Field == "statements[0]");
        Assert.Null(rig.Kernel.State<BankImportProposalState>(BankStreams.ImportProposal(Company, ItemOf(S1))));
    }

    [Fact]
    public async Task BER31_a_provider_failure_of_the_propose_has_no_field_and_is_recorded_on_the_item()
    {
        // [SCENARIO] BER31 / Known limits: the kernel's refusal is thrown out of the handler, without ImportAll's prefix.
        var (rig, _) = Rig(BankRuleToys.Throws);

        var outcome = await rig.BankAsync(await rig.MailAsync(S1, "statement.xml"));

        Assert.Equal(InboxHandOnOutcomeKind.Refused, outcome.Kind);
        var error = Assert.Single(outcome.Errors!, e => e.Code == KernelErrorCodes.RuleProviderFailed);
        Assert.Null(error.Field);
        Assert.Null(ArgOf(error, "line"));
        Assert.DoesNotContain(BankRuleToys.ThrowSecret, Json(outcome.Errors), StringComparison.Ordinal);
        Assert.Single(EventsOf(rig.Kernel, InboxIds.HandOnRefusalCommandId(Tenant, Company, ItemOf(S1))));
    }

    [Fact]
    public async Task BER31_a_refused_confirm_leaves_the_pending_import_pending()
    {
        // [SCENARIO] BER31 / decision 14: proposed with toy.pass, then bound to toy.throws before P confirms.
        var (rig, _) = Rig(BankRuleToys.Pass);
        Assert.Equal(InboxHandOnOutcomeKind.Proposed, (await rig.BankAsync(await rig.MailAsync(S1, "statement.xml"))).Kind);
        Given(rig.Kernel, Person, new SetRuleBinding(Id(), Slot, BankRuleToys.Throws));

        var result = rig.Kernel.Execute(SignedInPerson, CommandPlan.Of(new ConfirmBankImport(Id(), ItemOf(S1))));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == KernelErrorCodes.RuleProviderFailed && e.Field is null);
        Assert.Equal(BankImportStatus.Pending, rig.Kernel.State<BankImportProposalState>(BankStreams.ImportProposal(Company, ItemOf(S1)))!.Status);
        Assert.DoesNotContain(rig.Kernel.Log, e => e.Event is BankEntryImported);
    }
}
