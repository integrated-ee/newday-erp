using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Modules.Sales.Tests.CustomFieldTestData;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/custom-fields.md</c> on PostgreSQL (Testcontainers, needs Docker): the custom field rules
/// give the same results, states and history as in memory (CF23-CF46), values live inside the existing JSON state (no
/// migration: a state stored without them reads as none), and under concurrent <c>schema.add-field</c> every customer is
/// validated against exactly the field set version its command read (CF39, the spike's commit-time property).
/// </summary>
public sealed class CustomFieldPostgresTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private static Command[] Sequence() =>
    [
        .. AllCustomerFields(),
        ProjectCode(),
        NewCustomerWith(V("""{"region":"north","credit_limit":1500.50,"contract_end":"2027-06-30"}""")),  // CF23: v1
        NewCustomerWith(V("""{"region":"west","colour":"red"}"""), CustomerD),                           // CF24, CF26: refused
        ChangeC(V("""{"credit_limit":2000,"account_manager":"Mari"}""")),                                // CF33: v2
        Remove("region"),                                                                                // CF40
        ChangeC(name: "Acme AS"),                                                                        // v3 keeps region
        ChangeC(V("""{"region":"south"}""")),                                                            // CF32: refused
        InvoiceWith(null),                                                                               // CF45: refused, no number
        InvoiceWith(V("""{"project_code":"P-7"}""")),                                                    // CF44: SI-1
        new RestoreCustomerVersion(Id(), CustomerC, 1),                                                  // CF41: v4 = v1's values
    ];

    [Fact]
    public async Task The_postgres_kernel_gives_the_same_results_states_and_history_as_the_in_memory_kernel()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());
        var memory = Books();

        foreach (var command in Sequence())
        {
            var p = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            var m = memory.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.Equal(Json(new { m.Committed, m.Errors, m.Records, m.Numbers, Events = m.Events.Select(e => e.Event) }), Json(new { p.Committed, p.Errors, p.Records, p.Numbers, Events = p.Events.Select(e => e.Event) }));
        }

        var state = Assert.IsType<CustomerState>((await pg.GetStateAsync(TestContexts.Default.Tenant, C, Ct))?.State);
        Assert.Equal(Json(memory.State<CustomerState>(C)), Json(state));
        Assert.Equal(4, state.Version);
        Assert.Equal("north", state.Custom!["region"].GetString());
        Assert.Equal(1500.50m, Number(state.Custom["credit_limit"]));

        var fields = Assert.IsType<CustomFieldSet>((await pg.GetStateAsync(TestContexts.Default.Tenant, CustomerFields, Ct))?.State);
        Assert.Equal(Json(FieldSet(memory)), Json(fields));
        Assert.True(fields.Find("region")!.Removed);

        // CF40: every version keeps the removed field's value.
        var versions = (await pg.ReadRecordVersionsAsync(TestContexts.Default.Tenant, C, Ct)).OrderBy(v => v.Version).Select(v => Assert.IsType<CustomerState>(v.State)).ToArray();
        Assert.Equal([1L, 2L, 3L, 4L], versions.Select(v => v.Version));
        Assert.All(versions, v => Assert.Equal("north", v.Custom!["region"].GetString()));
        Assert.Equal("Mari", versions[2].Custom!["account_manager"].GetString());

        // CF44, CF46: the invoice keeps its value, and the series has no gap.
        var invoice = Assert.IsType<SalesInvoiceState>((await pg.GetStateAsync(TestContexts.Default.Tenant, SalesStreams.Invoice(Company, "SI-1"), Ct))?.State);
        AssertCustom(V("""{"project_code":"P-7"}"""), invoice.Invoice.Custom);
    }

    [Fact]
    public async Task A_customer_stored_without_custom_values_reads_as_none_and_takes_them()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());
        await Exec(pg, NewCustomer());
        await StripCustomAsync(database, C);
        await Exec(pg, Region(required: true));

        var before = Assert.IsType<CustomerState>((await pg.GetStateAsync(TestContexts.Default.Tenant, C, Ct))?.State);
        Assert.True(before.Custom is null || before.Custom.Count == 0);

        // Not retroactive (CF36): a change without the required field commits; then the value is set.
        await Exec(pg, ChangeC(name: "Acme AS"));
        await Exec(pg, ChangeC(V("""{"region":"south"}""")));

        var after = Assert.IsType<CustomerState>((await pg.GetStateAsync(TestContexts.Default.Tenant, C, Ct))?.State);
        Assert.Equal((3L, "south"), (after.Version, after.Custom!["region"].GetString()));
    }

    [Fact]
    public async Task Under_concurrent_add_field_every_customer_is_validated_against_the_field_set_its_command_read()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());

        // Ten required text fields, each with a default; twenty customers created without custom values meanwhile.
        var adds = Enumerable.Range(0, 10).Select(i => Task.Run(
            () => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Field(FormattableString.Invariant($"f{i}"), CustomFieldType.Text) with { Required = true, Default = J(FormattableString.Invariant($"\"d{i}\"")) }), Ct), Ct));
        var customers = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToArray();
        var creates = customers.Select(c => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(NewCustomer(c)), Ct), Ct)).ToArray();
        var added = await Task.WhenAll(adds);
        var created = await Task.WhenAll(creates);

        Assert.All(added, r => Assert.True(r.Committed, Json(r.Errors)));
        var history = (await pg.ReadRecordVersionsAsync(TestContexts.Default.Tenant, CustomerFields, Ct)).ToDictionary(v => v.Version, v => Assert.IsType<CustomFieldSet>(v.State));
        Assert.Equal(10, history.Count);

        var committed = 0;
        for (var i = 0; i < customers.Length; i++)
        {
            if (!created[i].Committed)
            {
                continue;
            }

            committed++;
            var read = created[i].Steps[0].Reads.OfType<VersionRead>().SingleOrDefault(r => r.Stream == CustomerFields);
            Assert.True(read is not null, "customer.create must read the customer field set.");
            var expected = read.Version == 0
                ? CustomValues.Empty
                : CustomValues.Of([.. history[read.Version].Active.Select(f => (f.Name, (object?)f.Default!.Value))]);
            var state = Assert.IsType<CustomerState>((await pg.GetStateAsync(TestContexts.Default.Tenant, SalesStreams.Customer(Company, customers[i]), Ct))?.State);
            AssertCustom(expected, state.Custom);
        }

        Assert.True(committed > 0, "At least one customer must commit.");

        // After the storm a create gets every default.
        var last = Guid.NewGuid();
        await Exec(pg, NewCustomer(last));
        var final = Assert.IsType<CustomerState>((await pg.GetStateAsync(TestContexts.Default.Tenant, SalesStreams.Customer(Company, last), Ct))?.State);
        Assert.Equal(10, final.Custom!.Count);
        Assert.Equal(JsonValueKind.String, final.Custom["f9"].ValueKind);
    }

    [Fact]
    public async Task CF64_a_field_added_between_a_creates_phases_makes_it_rerun_and_take_the_new_default()
    {
        // [SCENARIO] CF39 forced, not left to timing: the create is decided on "no fields", then another server adds a
        // required field with a default before the create's phase 2. The read of the field set must make it rerun.
        var database = await postgres.CreateDatabaseAsync();
        var create = NewCustomer();
        var attempts = new List<int>();
        PostgresKernel? other = null;
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != create.CommandId)
                {
                    return;
                }

                attempts.Add(attempt);
                if (attempt == 0)
                {
                    var added = await other!.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Vip(required: true)), ct);
                    Assert.True(added.Committed, Json(added.Errors));
                }
            },
        };
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
        await using var second = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        other = second;
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());

        var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(create), Ct);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        // The field was added while the create was between its phases (however the kernel then re-decides it: a new
        // attempt or a re-decision under the lock); the committed customer must carry the new field's default.
        Assert.Equal(0, attempts[0]);
        var state = Assert.IsType<CustomerState>((await pg.GetStateAsync(TestContexts.Default.Tenant, C, Ct))?.State);
        AssertCustom(V("""{"vip":false}"""), state.Custom);
        var read = result.Steps[0].Reads.OfType<VersionRead>().Single(r => r.Stream == CustomerFields);
        Assert.Equal(1, read.Version);
    }

    [Fact]
    public async Task CF64_a_required_field_without_default_added_between_the_phases_refuses_the_create()
    {
        var database = await postgres.CreateDatabaseAsync();
        var create = NewCustomer();
        PostgresKernel? other = null;
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId == create.CommandId && attempt == 0)
                {
                    var added = await other!.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Region(required: true)), ct);
                    Assert.True(added.Committed, Json(added.Errors));
                }
            },
        };
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
        await using var second = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        other = second;
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());

        var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(create), Ct);

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == CustomFieldErrorCodes.ValueRequired && e.Field == "custom.region");
        Assert.Null(await pg.GetStateAsync(TestContexts.Default.Tenant, C, Ct));
    }

    /// <summary>Makes the customer's current state row look like one stored before custom fields (test setup only).</summary>
    private static async Task StripCustomAsync(string database, StreamId stream)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("UPDATE stream SET state = state - 'custom' WHERE category = @category AND key = @key", connection);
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
