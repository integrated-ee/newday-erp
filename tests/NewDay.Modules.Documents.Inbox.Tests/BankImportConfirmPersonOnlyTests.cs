using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.PersonOnly;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using static NewDay.Kernel.Tests.PersonOnly.PersonOnlyKit;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// #859: <c>bank-import.confirm</c> keeps <c>bank-import.needs-person</c> on <c>proposalId</c> (docs/specs/slice-4/inbox-hand-on.md
/// IN72). The given is IN70's: statement S1 came in through the inbox and the bank worker proposed its import; the worker
/// (the system) still proposes, and still may not confirm.
/// </summary>
public sealed class BankImportConfirmPersonOnlyTests : SignedInPersonOnlyCommandTests
{
    protected override KeptRefusal Kept => new(BankErrors.ImportNeedsPerson, "import-confirmed-by-person", "proposalId");

    protected override PersonOnlyWorld World(IModule[] more, TimeProvider clock)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. HandOnModules(), .. more]), clock);
        Given(kernel, SignedIn("test-user"), Basics());
        Given(kernel, SignedIn("test-user"), Upload(S1, "statement.xml", InboundMediaTypes.Detect(S1)!, InboundKinds.BankStatement, Camt053Format.FormatCode));
        Given(kernel, BankWorker, new ProposeBankImport(Guid.NewGuid(), ItemOf(S1), Sha(S1), Camt053Format.FormatCode, [ProposedS1()]));
        Assert.Equal(BankImportStatus.Pending, kernel.State<BankImportProposalState>(BankStreams.ImportProposal(InboxTestData.Company, ItemOf(S1)))?.Status);
        return new PersonOnlyWorld(kernel, id => new ConfirmBankImport(id, ItemOf(S1)), "test-user");
    }

    [Fact]
    public void An_agent_naming_an_unknown_import_is_told_only_that_a_person_must_do_it() =>
        AssertAnAgentIsRefusedBeforeAnythingIsLookedUp(id => new ConfirmBankImport(id, new Guid("00000000-0000-4000-8000-0000000859e1")));
}
