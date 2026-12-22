using System.Globalization;
using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// The inbox under the #787 erratum of docs/specs/slice-3/bank.md (decision 28, "The inbox"): <c>bank-import.propose</c>
/// and <c>bank-import.confirm</c> refuse a file of more than 500 lines in total with <c>bank-statement.too-many-lines</c>
/// (field <c>statements</c>), after the checks that read nothing per line; the refusal is recorded on the item as every
/// hand-on refusal is; a file of 500 lines in total is proposed and confirmed in one commit as before (B124, B125).
/// </summary>
public sealed class BankLineCapInboxTests
{
    private const string ProposeSuggestion = "Upload the file with POST /bank/statements, which splits it.";

    private const string ConfirmSuggestion = "Reject the proposal, then upload the file with POST /bank/statements.";

    private static StreamId ProposalStream(Guid item) => BankStreams.ImportProposal(Company, item);

    private static BankImportProposalState? Proposal(InMemoryKernel kernel, Guid item) => kernel.State<BankImportProposalState>(ProposalStream(item));

    /// <summary>
    /// A camt.053 file (message <paramref name="messageId"/>) of LHV statements for 5 Nov, each of the given number of lines
    /// of −0.01 (bank references <c>{id}-{i}</c>), opening 100.00, balanced.
    /// </summary>
    private static byte[] File(string messageId, params (string Id, int Lines)[] statements)
    {
        var xml = new StringBuilder();
        xml.Append(CultureInfo.InvariantCulture, $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
              <BkToCstmrStmt>
                <GrpHdr><MsgId>{messageId}</MsgId><CreDtTm>2026-11-06T06:00:00</CreDtTm></GrpHdr>

            """);
        foreach (var (id, lines) in statements)
        {
            var closing = (100.00m - (lines * 0.01m)).ToString("0.00", CultureInfo.InvariantCulture);
            xml.Append(CultureInfo.InvariantCulture, $"""
                    <Stmt>
                      <Id>{id}</Id>
                      <FrToDt><FrDtTm>2026-11-05T00:00:00</FrDtTm><ToDtTm>2026-11-05T23:59:59</ToDtTm></FrToDt>
                      <Acct><Id><IBAN>{LhvIban}</IBAN></Id><Ccy>EUR</Ccy></Acct>
                      <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
                      <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">{closing}</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>

                """);
            for (var i = 1; i <= lines; i++)
            {
                xml.Append(CultureInfo.InvariantCulture, $"""      <Ntry><Amt Ccy="EUR">0.01</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts><BookgDt><Dt>2026-11-05</Dt></BookgDt><AcctSvcrRef>{id}-{i}</AcctSvcrRef></Ntry>""");
                xml.Append('\n');
            }

            xml.Append("    </Stmt>\n");
        }

        xml.Append("  </BkToCstmrStmt>\n</Document>\n");
        var bytes = Encoding.UTF8.GetBytes(xml.ToString());
        var read = new Camt053Format().Read(bytes);
        Assert.True(read.Succeeded, Json(read.Error));
        Assert.Equal(statements.Select(s => s.Lines), read.Statements.Select(s => s.Lines.Count));
        return bytes;
    }

    private static ProposedBankStatement[] Proposed(byte[] file) =>
        [.. new Camt053Format().Read(file).Statements.Select(s => new ProposedBankStatement(s.Iban, s.StatementId, s.FromDate, s.ToDate, s.Currency, s.OpeningBalance, s.ClosingBalance, s.Lines))];

    private static void AssertCapRefusal(TypedError error, string suggestion, string reason)
    {
        Assert.Equal((BankErrors.StatementTooManyLines, "statements", "document-max-lines"), (error.Code, error.Field, error.Rule));
        var arg = Assert.Single(error.Args ?? new Dictionary<string, string>());
        Assert.Equal(("max", "500"), (arg.Key, arg.Value));
        Assert.NotNull(error.Suggestion);
        Assert.Equal((suggestion, reason), (error.Suggestion!.Command, error.Suggestion.Reason));
    }

    // ---- B124 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B124_the_bank_inbox_worker_is_refused_too_many_lines_for_a_file_of_600_lines_and_records_it_on_the_item()
    {
        // [SCENARIO] B124: two LHV statements of 300 lines each.
        var file = File("MSG-787-600", ("S-A", 300), ("S-B", 300));
        var rig = new HandOnRig();
        var recorded = await rig.MailAsync(file, "statement.xml");

        var outcome = await rig.BankAsync(recorded);

        Assert.Equal(InboxHandOnOutcomeKind.Refused, outcome.Kind);
        AssertCapRefusal(Assert.Single(outcome.Errors!), "bank-statement.import", ProposeSuggestion);
        var refused = Assert.Single(All<InboxHandOnRefused>(rig.Kernel));
        Assert.Equal("bank-import.propose", refused.Target);
        Assert.Equal(new InboxHandOnError(BankErrors.StatementTooManyLines, "statements", "document-max-lines"), Assert.Single(refused.Errors));
        Assert.Equal(1, refused.ErrorCount);
        Assert.Equal((1, (int?)1), (Item(rig.Kernel, file)!.HandOnRefusal!.Errors.Count, Item(rig.Kernel, file)!.HandOnRefusal!.ErrorCount));
        Assert.Empty(All<BankImportProposed>(rig.Kernel));
        Assert.Empty(All<BankStatementImported>(rig.Kernel));
        Assert.Null(Proposal(rig.Kernel, ItemOf(file)));
    }

    [Fact]
    public async Task B124_the_propose_command_itself_refuses_a_file_of_more_than_500_lines_suggesting_the_upload()
    {
        var file = File("MSG-787-600b", ("S-A", 300), ("S-B", 300));
        var rig = new HandOnRig();
        await rig.MailAsync(file, "statement.xml");

        var error = Refused(rig.Kernel, BankWorker, new ProposeBankImport(Id(), ItemOf(file), Sha(file), Camt053Format.FormatCode, Proposed(file)), BankErrors.StatementTooManyLines, "statements");

        AssertCapRefusal(error, "bank-statement.import", ProposeSuggestion);
        var all = rig.Kernel.Simulate(BankWorker, CommandPlan.Of(new ProposeBankImport(Id(), ItemOf(file), Sha(file), Camt053Format.FormatCode, Proposed(file))));
        Assert.Single(all.Errors);
    }

    [Fact]
    public async Task B124_a_file_of_501_lines_in_total_is_refused_though_each_statement_is_under_the_cap()
    {
        // The total over the file's statements counts, not each statement's.
        var over = File("MSG-787-501", ("S-A", 300), ("S-B", 201));
        var rig = new HandOnRig();
        await rig.MailAsync(over, "over.xml");

        Refused(rig.Kernel, BankWorker, new ProposeBankImport(Id(), ItemOf(over), Sha(over), Camt053Format.FormatCode, Proposed(over)), BankErrors.StatementTooManyLines, "statements");
    }

    [Fact]
    public async Task B124_a_file_of_500_lines_in_total_is_proposed_and_confirmed_as_IN70_and_IN71_in_one_commit_within_a_footprint_of_1030()
    {
        // [SCENARIO] B124: S-B of 200 lines (500 in total).
        var file = File("MSG-787-500", ("S-A", 300), ("S-B", 200));
        var rig = new HandOnRig(maxPlanFootprint: 1030);
        var item = ItemOf(file);

        var outcome = await rig.BankAsync(await rig.MailAsync(file, "statement.xml"));

        Assert.Equal(InboxHandOnOutcomeKind.Proposed, outcome.Kind);
        Assert.Equal(BankImportStatus.Pending, Proposal(rig.Kernel, item)!.Status);
        Assert.Empty(All<InboxHandOnRefused>(rig.Kernel));

        var result = Ok(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), item));

        Assert.DoesNotContain(result.Errors, e => e.Code == KernelErrorCodes.PlanTooLarge);
        Assert.Equal(["S-A", "S-B"], result.Events.Select(e => e.Event).OfType<BankStatementImported>().Select(s => s.StatementId));
        Assert.Equal(500, result.Events.Count(e => e.Event is BankEntryImported));
        Assert.Equal(BankImportStatus.Confirmed, Proposal(rig.Kernel, item)!.Status);
    }

    [Fact]
    public async Task B124_IN99_a_file_of_1000_lines_outside_its_period_keeps_its_1000_line_errors_and_gets_no_cap()
    {
        // IN99 is unchanged: the per-line checks of a file over the cap report first; the cap comes only when they pass.
        var file = File("MSG-787-1000", ("LHV-IN-1000", 1000));
        var shifted = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(file).Replace("<BookgDt><Dt>2026-11-05</Dt></BookgDt>", "<BookgDt><Dt>2026-11-06</Dt></BookgDt>", StringComparison.Ordinal));
        var rig = new HandOnRig();
        await rig.MailAsync(shifted, "statement.xml");

        var result = rig.Kernel.Simulate(BankWorker, CommandPlan.Of(new ProposeBankImport(Id(), ItemOf(shifted), Sha(shifted), Camt053Format.FormatCode, Proposed(shifted))));

        Assert.Equal(1000, result.Errors.Count);
        Assert.All(result.Errors, e => Assert.Equal(BankErrors.StatementLineOutsidePeriod, e.Code));
        Assert.DoesNotContain(result.Errors, e => e.Code == BankErrors.StatementTooManyLines);
    }

    [Fact]
    public async Task B124_an_unknown_IBAN_in_a_file_over_the_cap_is_refused_as_today_without_the_cap()
    {
        // The checks that read nothing per line (bank account by IBAN, B12, B16, B17) run first, so the errors are today's.
        var file = File("MSG-787-UNKNOWN", ("S-A", 300), ("S-B", 300));
        var unknown = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(file).Replace(LhvIban, UnknownIban, StringComparison.Ordinal));
        var rig = new HandOnRig();
        await rig.MailAsync(unknown, "statement.xml");

        var result = rig.Kernel.Simulate(BankWorker, CommandPlan.Of(new ProposeBankImport(Id(), ItemOf(unknown), Sha(unknown), Camt053Format.FormatCode, Proposed(unknown))));

        Assert.Contains(result.Errors, e => (e.Code, e.Field) == (BankErrors.AccountNotFound, "statements[0].iban"));
        Assert.DoesNotContain(result.Errors, e => e.Code == BankErrors.StatementTooManyLines);
    }

    // ---- B125 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task B125_confirming_a_600_line_proposal_recorded_before_the_cap_is_refused_suggesting_reject_and_rejecting_it_is_accepted()
    {
        // [SCENARIO] B125: the pending proposal is seeded as its bank.import-proposed (and the item completed with it).
        var file = File("MSG-787-OLD", ("S-OLD", 600));
        var rig = new HandOnRig();
        await rig.MailAsync(file, "statement.xml");
        var item = ItemOf(file);
        var read = Assert.Single(new Camt053Format().Read(file).Statements);
        rig.Kernel.Seed(
            ProposalStream(item),
            new BankImportProposed(item, item, Sha(file), Camt053Format.FormatCode, [new BankImportStatement(Lhv, read.Iban, read.StatementId, read.FromDate, read.ToDate, read.Currency, read.OpeningBalance, read.ClosingBalance, read.Lines)]));
        rig.Kernel.Seed(StreamOf(file), new InboxItemCompleted(item, Record(ProposalStream(item))));
        Assert.Equal(BankImportStatus.Pending, Proposal(rig.Kernel, item)!.Status);

        // Refused checks that nothing was written.
        var error = Refused(rig.Kernel, SignedInPerson, new ConfirmBankImport(Id(), item), BankErrors.StatementTooManyLines, "statements");

        AssertCapRefusal(error, "bank-import.reject", ConfirmSuggestion);
        Assert.Equal(BankImportStatus.Pending, Proposal(rig.Kernel, item)!.Status);
        Assert.Empty(All<BankStatementImported>(rig.Kernel));

        Ok(rig.Kernel, Person, new RejectBankImport(Id(), item, "Upload it in parts"));

        Assert.Equal(BankImportStatus.Rejected, Proposal(rig.Kernel, item)!.Status);
        Assert.Empty(All<BankStatementImported>(rig.Kernel));
    }
}
