using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Modules.Sales.Tests.SalesTestData;
using static NewDay.Modules.Sales.Tests.VatTreatmentPersonOnlyTests;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-treatment-person-only.md</c> T69–T70 on PostgreSQL (Testcontainers, needs Docker): the rule
/// holds on the real kernel exactly as in memory, the pending proposal is stored and read back, a state stored before
/// this change reads as "nothing pending", and a person's acceptance racing an agent's rejection commits exactly one.
/// </summary>
public sealed class VatTreatmentPersonOnlyPostgresTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private static readonly StreamId C = SalesStreams.Customer(Company, CustomerC);

    /// <summary>The T69 sequence: who runs what, in order.</summary>
    private static (CommandContext Context, Command Command)[] Sequence() =>
    [
        (TestContexts.AgentForUser, NewCustomer()),                                                                // T51: v1, domestic pending
        (TestContexts.Default, new AcceptCustomerVatTreatment(Id(), CustomerC, 1)),                                // v2 domestic
        (TestContexts.AgentForUser, new UpdateCustomer(Id(), CustomerC, VatTreatment: PartyVatTreatment.NonEu)),   // T53: refused
        (TestContexts.AgentForUser, new ProposeCustomerVatTreatment(Id(), CustomerC, PartyVatTreatment.NonEu)),    // T57: v3
        (TestContexts.AgentForUser, new AcceptCustomerVatTreatment(Id(), CustomerC, 3)),                           // T59: refused
        (TestContexts.Default, new AcceptCustomerVatTreatment(Id(), CustomerC, 3)),                                // T58: v4 non-eu
    ];

    [Fact]
    public async Task T69_the_postgres_kernel_gives_the_same_results_and_states_as_the_in_memory_kernel()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());
        var memory = NewKernel(null);

        var outcomes = new List<(string Pg, string Memory, string PgState, string MemoryState)>();
        foreach (var (context, command) in Sequence())
        {
            var p = await pg.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            var m = memory.Execute(context, CommandPlan.Of(command));
            outcomes.Add((Json(new { p.Committed, p.Errors, p.Records }), Json(new { m.Committed, m.Errors, m.Records }), Json(await StateAsync(pg)), Json(memory.State<CustomerState>(C))));
        }

        Assert.All(outcomes, o => Assert.Equal(o.Memory, o.Pg));
        Assert.All(outcomes, o => Assert.Equal(o.MemoryState, o.PgState));

        // The steps that matter, on PostgreSQL: the agent's create left only a proposal, the agent's change and
        // acceptance were refused, and the person's acceptance put non-eu in effect.
        Assert.Equal(StateC(4, PartyVatTreatment.NonEu, null), await StateAsync(pg));
        var versions = (await pg.ReadRecordVersionsAsync(TestContexts.Default.Tenant, C, Ct)).OrderBy(v => v.Version).Select(v => Assert.IsType<CustomerState>(v.State)).ToArray();
        Assert.Equal(
            new[] { StateC(1, null, PartyVatTreatment.Domestic), StateC(2, PartyVatTreatment.Domestic, null), StateC(3, PartyVatTreatment.Domestic, PartyVatTreatment.NonEu), StateC(4, PartyVatTreatment.NonEu, null) }.Select(Json),
            versions.Select(Json));
    }

    [Fact]
    public async Task T69_a_state_stored_before_this_change_reads_as_nothing_pending_and_takes_a_proposal()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());
        await Exec(pg, NewCustomer());
        await StripPendingAsync(database, C);

        Assert.Equal(StateC(1, PartyVatTreatment.Domestic, null), await StateAsync(pg));

        await pg.ExecuteAsync(TestContexts.AgentForUser, CommandPlan.Of(new ProposeCustomerVatTreatment(Id(), CustomerC, PartyVatTreatment.NonEu)), Ct);
        Assert.Equal(StateC(2, PartyVatTreatment.Domestic, PartyVatTreatment.NonEu), await StateAsync(pg));
    }

    [Fact]
    public async Task T70_a_persons_acceptance_racing_an_agents_rejection_commits_exactly_one()
    {
        // [SCENARIO] T70: whichever commits first, the other sees nothing pending or a newer version; the final state is
        // the winner's, never a mix (e.g. non-eu in effect with the proposal still pending, or a version 4).
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());

        for (var i = 0; i < 6; i++)
        {
            var customer = Guid.NewGuid();
            var stream = SalesStreams.Customer(Company, customer);
            await Exec(pg, NewCustomer(customer));
            var proposed = await pg.ExecuteAsync(TestContexts.AgentForUser, CommandPlan.Of(new ProposeCustomerVatTreatment(Id(), customer, PartyVatTreatment.NonEu)), Ct);
            Assert.True(proposed.Committed, Json(proposed.Errors));

            var accept = Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new AcceptCustomerVatTreatment(Id(), customer, 2)), Ct), Ct);
            var reject = Task.Run(() => pg.ExecuteAsync(TestContexts.AgentForUser, CommandPlan.Of(new RejectCustomerVatTreatment(Id(), customer)), Ct), Ct);
            var results = await Task.WhenAll(accept, reject);

            Assert.Single(results, r => r.Committed);
            var loser = Assert.Single(results, r => !r.Committed);
            Assert.Contains(loser.Errors, e => e.Code is SalesErrors.CustomerNoPendingVatTreatment or SalesErrors.CustomerVersionConflict);

            var state = Assert.IsType<CustomerState>((await pg.GetStateAsync(TestContexts.Default.Tenant, stream, Ct))?.State);
            var expected = results[0].Committed ? PartyVatTreatment.NonEu : PartyVatTreatment.Domestic;
            Assert.Equal((3L, (PartyVatTreatment?)expected, (PartyVatTreatment?)null), (state.Version, state.VatTreatment, state.PendingVatTreatment));
        }
    }

    private static async Task<CustomerState> StateAsync(PostgresKernel pg) =>
        Assert.IsType<CustomerState>((await pg.GetStateAsync(TestContexts.Default.Tenant, C, Ct))?.State);

    /// <summary>Makes the customer's current state row look like one stored before this change (test setup only).</summary>
    private static async Task StripPendingAsync(string database, StreamId stream)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("UPDATE stream SET state = state - 'pendingVatTreatment' WHERE category = @category AND key = @key", connection);
        command.Parameters.AddWithValue("category", stream.Category);
        command.Parameters.AddWithValue("key", stream.Key);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    private static async Task<ExecutionResult> Exec(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }
}
