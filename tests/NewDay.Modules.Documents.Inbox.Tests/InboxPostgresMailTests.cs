using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// Spec IN47-IN49 on the PostgreSQL kernel (needs Docker): PostgreSQL text cannot hold a NUL, so a Message-ID with one
/// must be refused by the command (never thrown by the database) and the mailbox must still record the mail.
/// </summary>
public sealed class InboxPostgresMailTests(InboxPostgres postgres) : IClassFixture<InboxPostgres>
{
    private const string NulMessageId = "<a\u0000b@vendor.example>";

    private async Task<PostgresKernel> NewPostgresAsync() =>
        await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), [new InboxModule()], new PostgresKernelOptions(), Ct);

    [Fact]
    public async Task IN47_a_message_id_with_a_nul_is_refused_by_the_command_not_thrown_by_the_database()
    {
        // [SCENARIO] IN47 on PostgreSQL
        await using var pg = await NewPostgresAsync();

        var result = await pg.ExecuteAsync(Mailbox, CommandPlan.Of(FromMail(P1) with { MessageId = NulMessageId }), Ct);

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == InboxErrors.ProvenanceInvalid && e.Field == "messageId");
    }

    [Fact]
    public async Task IN48_IN49_a_mail_with_a_nul_in_its_message_id_becomes_an_item_and_is_acknowledged()
    {
        await using var pg = await NewPostgresAsync();
        var provider = new LocalInboundMailProvider();
        var worker = new InboundMailWorker(pg, new ContentStore(new MemoryBlobStore()), provider, InboxClassifiers.Of(ClassifyingModules()), Tenant);
        provider.Deliver(Mail(NulMessageId, attachments: Pdf()));

        var outcomes = await worker.PollAsync(Company, CompanyAddress, Ct);

        Assert.Equal(InboxOutcomeKind.Received, Assert.Single(outcomes).Kind);
        var state = (await pg.GetStateAsync(Tenant, StreamOf(P1), Ct))?.State as InboxItemState;
        Assert.NotNull(state);
        Assert.Null(state.Provenance.MessageId);
        Assert.Equal([InboxProvenanceFields.MessageId], state.Provenance.Unparseable);
        Assert.Empty(await provider.FetchAsync(CompanyAddress, Ct));
    }
}
