using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/provenance-and-activity-log.md section 6 (PV80-PV82, #51) on both kernels: a reason that may name a
/// person is sealed with the document key of the subjects its step names, so it never lies in plaintext in the audit
/// table and reads as the placeholder once the person is erased (or restricted during retention); a reason of a step
/// naming nobody stays as written (unattributed free text).
/// </summary>
public abstract class ProvenancePersonalDataScenarios(IPdKernelFactory factory)
{
    private const string SaleReason = "Mari Maasikas asked to be invoiced";

    private const string NoteReason = "Quarterly segment review";

    private readonly PdClock _clock = new();

    private static CommandContext Because(CommandContext context, string reason) => context with { Provenance = new Provenance(reason) };

    /// <summary>P and Q registered; S-1 to P posted with <see cref="SaleReason"/>; a segment note (names nobody) with <see cref="NoteReason"/>; S-1 paid.</summary>
    private async Task<(PdKernel Kernel, Guid Sale, Guid Note)> GivenAsync()
    {
        _clock.Now = PdData.Nov5;
        var kernel = await factory.StartAsync(_clock);
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        var sale = PdData.SaleS1();
        var note = new NoteSegment(PdData.Id(), "SEGMENT-REVIEW-1");
        await kernel.Under.GivenAsync(Because(Ctx, SaleReason), sale);
        await kernel.Under.GivenAsync(Because(Ctx, NoteReason), note);
        await kernel.Under.GivenAsync(PdData.PayS1());
        return (kernel, sale.CommandId, note.CommandId);
    }

    private static async Task<string?> ReasonAsync(PdKernel kernel, Guid command) =>
        Assert.Single(await kernel.Under.History.FindAuditAsync(Ctx.Tenant, [command], Ct)).Provenance.Reason;

    private Task<ExecutionResult> EraseAsync(PdKernel kernel) =>
        kernel.Under.ExecuteAsync(Because(PdData.Person(_clock), "Erasure request by the data subject"), PdData.Erase(PdData.P));

    [Fact]
    public async Task PV80_reasons_read_back_as_written_and_a_reason_naming_a_subject_is_not_stored_in_plaintext()
    {
        // [SCENARIO] PV80: on PostgreSQL no text column of audit_record holds the sale's reason; the note's reason names
        // nobody and is stored as written.
        var (kernel, sale, note) = await GivenAsync();
        await using var _ = kernel;

        Assert.Equal(SaleReason, await ReasonAsync(kernel, sale));
        Assert.Equal(NoteReason, await ReasonAsync(kernel, note));

        if (kernel.Under is PostgresUnderTest postgres)
        {
            Assert.Equal(0L, await CountAuditRowsContainingAsync(postgres.ConnectionString, "Mari Maasikas asked"));
            Assert.Equal(1L, await CountAuditRowsContainingAsync(postgres.ConnectionString, NoteReason));
        }
    }

    [Fact]
    public async Task PV81_after_full_erasure_the_reason_of_a_step_naming_the_person_reads_as_the_placeholder()
    {
        // [SCENARIO] PV81: in the audit record and in the activity log; the note's reason and the "has reason" flag stay.
        var (kernel, sale, note) = await GivenAsync();
        await using var _ = kernel;
        _clock.Now = PdData.ErasureDay;

        var erased = await EraseAsync(kernel);

        Assert.True(erased.Committed, Canon.Json(erased.Errors));
        Assert.Equal(ErasedPersonalData.Placeholder, await ReasonAsync(kernel, sale));
        Assert.Equal(NoteReason, await ReasonAsync(kernel, note));
        var log = await kernel.Under.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, 50, null, Ct);
        var row = Assert.Single(log.Entries, e => e.Audit.CommandId == sale);
        Assert.Equal(ErasedPersonalData.Placeholder, row.Audit.Provenance.Reason);
        Assert.Contains(sale, (await kernel.Under.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, new ActivityQuery { HasReason = true }, 50, null, Ct)).Entries.Select(e => e.Audit.CommandId));
    }

    [Fact]
    public async Task PV82_during_retention_the_reason_is_restricted_and_reads_as_the_placeholder()
    {
        // [SCENARIO] PV82: the document key is kept but restricted; ordinary reads show the placeholder.
        var (kernel, sale, note) = await GivenAsync();
        await using var _ = kernel;
        _clock.Now = PdData.InRetention;

        var erased = await EraseAsync(kernel);

        Assert.True(erased.Committed, Canon.Json(erased.Errors));
        Assert.Equal(ErasedPersonalData.Placeholder, await ReasonAsync(kernel, sale));
        Assert.Equal(NoteReason, await ReasonAsync(kernel, note));
    }

    private static async Task<long> CountAuditRowsContainingAsync(string connectionString, string text)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM audit_record a WHERE strpos(a::text, @t) > 0", connection);
        command.Parameters.AddWithValue("t", text);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}

public sealed class InMemoryProvenancePersonalDataScenarios() : ProvenancePersonalDataScenarios(new InMemoryPdKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresProvenancePersonalDataScenarios(PostgresServer server) : ProvenancePersonalDataScenarios(new PostgresPdKernelFactory(server));
