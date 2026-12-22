using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Documents.Inbox.Tests.AttachmentRecordData;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// #407 on the PostgreSQL kernel (needs Docker), with a second writer: the attach's existence read is a predicate on the
/// record's stream, not its version. Another server that appends to the invoice between the attach's phases (a credit
/// memo of it) leaves the attach's decision valid, so phase 2 commits it without deciding it again. A version read of
/// the invoice would have made it run again (review of PR #848, probe 1).
/// </summary>
public sealed class AttachmentRecordBetweenPhasesTests(InboxPostgres postgres) : IClassFixture<InboxPostgres>
{
    [Fact]
    public async Task A_credit_memo_appended_to_the_invoice_between_an_attachs_phases_leaves_the_attach_to_commit_without_a_rerun()
    {
        // [SCENARIO] #407: PI-1 posted. The attach to PI-1 is decided; before its phase 2 another server posts a credit
        // memo of PI-1, which appends to PI-1's stream. The attach commits on its first decision: the kernel's rerun
        // count does not move, the read of PI-1 is the predicate "exists", and the credit memo is on PI-1.
        var database = await postgres.CreateDatabaseAsync();
        var invoice = PurchaseStreams.Invoice(Company, "PI-1");
        var attach = Add(invoice.ToString());
        var interleaved = new List<int>();
        PostgresKernel? other = null;
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != attach.CommandId)
                {
                    return;
                }

                interleaved.Add(attempt);
                if (attempt == 0)
                {
                    var memo = await other!.ExecuteAsync(Person, CommandPlan.Of(new PostPurchaseCreditMemo(Id(), "PI-1", Nov5)), ct);
                    Assert.True(memo.Committed, Json(memo.Errors));
                }
            },
        };
        await using var pg = await PostgresKernel.CreateAsync(database, HandOnModules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
        await using var second = await PostgresKernel.CreateAsync(database, HandOnModules(), new PostgresKernelOptions(), Ct);
        other = second;
        Command[] givens = [.. CompanySetup(Company.Value), A1001()];
        foreach (var command in givens)
        {
            var given = await pg.ExecuteAsync(Person with { SignedInAt = DateTimeOffset.UtcNow }, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        var versionBefore = (await pg.GetStateAsync(Tenant, invoice, Ct))!.Version;
        var rerunsBefore = pg.Reruns;

        var result = await pg.ExecuteAsync(Person, CommandPlan.Of(attach), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal([0], interleaved);
        Assert.Equal(rerunsBefore, pg.Reruns);
        Assert.Equal(versionBefore + 1, (await pg.GetStateAsync(Tenant, invoice, Ct))!.Version);
        var read = Assert.IsType<ValueRead>(Assert.Single(result.Steps[0].Reads, r => r.Stream == invoice));
        Assert.Equal(true, read.Value);
        var attachments = (await pg.GetStateAsync(Tenant, DocumentStreams.Attachments(Company, invoice.ToString()), Ct))?.State as RecordAttachmentsState;
        Assert.Equal(attach.CommandId, Assert.Single(attachments!.Attachments).AttachmentId);
    }
}
