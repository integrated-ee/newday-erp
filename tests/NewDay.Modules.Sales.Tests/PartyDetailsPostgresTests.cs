using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using Npgsql;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> on PostgreSQL (Testcontainers, needs Docker): P10 (numbers gapless and
/// unique under concurrency), P35 (of two concurrent creates with the same VAT number the one committed second warns),
/// the new fields and warnings exactly as on the in-memory kernel, and a stored state without the new members reads
/// with them null.
/// </summary>
public sealed class PartyDetailsPostgresTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private static IModule[] Modules() => [.. AllModules(), new PurchasingModule()];

    private async Task<PostgresKernel> KernelAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, Modules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());
        return pg;
    }

    private static async Task<ExecutionResult> Exec(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    private static async Task<TState> StateAsync<TState>(PostgresKernel pg, StreamId stream)
        where TState : class =>
        Assert.IsType<TState>((await pg.GetStateAsync(TestContexts.Default.Tenant, stream, Ct))?.State);

    [Fact]
    public async Task P10_concurrent_creates_get_exactly_the_numbers_C_0001_to_C_0012_and_V_0001_to_V_0006()
    {
        await using var pg = await KernelAsync();
        var customers = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToArray();
        var vendors = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();

        var tasks = customers.Select(id => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Customer(id, "Customer " + id.ToString("N")[..6])), Ct), Ct))
            .Concat(vendors.Select(id => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new CreateVendor(Guid.NewGuid(), id, "Vendor " + id.ToString("N")[..6], Localization.EE.EstonianPostingGroups.Domestic, VatTreatment: PartyVatTreatment.Domestic)), Ct), Ct)))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
        var customerNumbers = new List<string>();
        foreach (var id in customers)
        {
            customerNumbers.Add((await StateAsync<CustomerState>(pg, SalesStreams.Customer(Company, id))).Number!);
        }

        var vendorNumbers = new List<string>();
        foreach (var id in vendors)
        {
            vendorNumbers.Add((await StateAsync<VendorState>(pg, PurchaseStreams.Vendor(Company, id))).Number!);
        }

        Assert.Equal(Enumerable.Range(1, 12).Select(i => $"C-{i:0000}"), customerNumbers.Order(StringComparer.Ordinal));
        Assert.Equal(Enumerable.Range(1, 6).Select(i => $"V-{i:0000}"), vendorNumbers.Order(StringComparer.Ordinal));
        Assert.Equal(customerNumbers.Order(StringComparer.Ordinal), results.Take(12).SelectMany(r => r.Numbers).Select(n => n.Value).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task P35_of_two_concurrent_creates_with_the_same_vat_number_the_one_committed_second_warns_about_the_first()
    {
        await using var pg = await KernelAsync();

        for (var i = 0; i < 5; i++)
        {
            var vat = $"EE10000{i:0000}";
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            var results = await Task.WhenAll(
                Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Customer(a, "A " + i, vatNumber: vat)), Ct), Ct),
                Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Customer(b, "B " + i, vatNumber: vat)), Ct), Ct));

            Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
            var numbers = new[] { (await StateAsync<CustomerState>(pg, SalesStreams.Customer(Company, a))).Number!, (await StateAsync<CustomerState>(pg, SalesStreams.Customer(Company, b))).Number! };
            var (first, second) = string.CompareOrdinal(numbers[0], numbers[1]) < 0 ? (0, 1) : (1, 0);
            var ids = new[] { a, b };

            Assert.Empty(results[first].Warnings);
            var warning = Assert.Single(results[second].Warnings);
            Assert.Equal(SalesErrors.CustomerDuplicateVatNumber, warning.Code);
            Assert.Equal((numbers[first], ids[first].ToString("D")), (warning.Args!["number"], warning.Args["customerId"]));
        }
    }

    [Fact]
    public async Task The_new_fields_warnings_and_blocked_refusals_are_the_same_on_postgres_as_in_memory()
    {
        await using var pg = await KernelAsync();
        var memory = Books();
        Command[] sequence =
        [
            Customer(CustomerC, CustomerName, "10000001", "EE100000001", "Tartu mnt 1", " arved@acme.ee ", "+372 5123 4567", "Mari Maasikas", "10115", "Tallinn", "ee", "ET"),
            Customer(CustomerD, "Saare Kala OÜ", "10000001", "ee 100 000 001"),
            new UpdateCustomer(Id(), CustomerD, Email: Optional.Of("arved")),
            new UpdateCustomer(Id(), CustomerC, Blocked: true),
            V1Invoice(),
            new RestoreCustomerVersion(Id(), CustomerC, 1),
            new UpdateCustomer(Id(), CustomerC, Blocked: false, City: Optional.Clear<string?>()),
            V1Invoice(),
        ];

        foreach (var command in sequence)
        {
            var p = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            var m = memory.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.Equal(Json(new { m.Committed, m.Errors, m.Warnings, m.Records, m.Numbers }), Json(new { p.Committed, p.Errors, p.Warnings, p.Records, p.Numbers }));
        }

        Assert.Equal(Json(memory.State<CustomerState>(C)), Json(await StateAsync<CustomerState>(pg, C)));
        Assert.Equal(Json(memory.State<CustomerState>(D)), Json(await StateAsync<CustomerState>(pg, D)));
        var c = await StateAsync<CustomerState>(pg, C);
        Assert.Equal(("C-0001", "arved@acme.ee", "EE", "et", (string?)null, false), (c.Number, c.Email, c.CountryCode, c.LanguageCode, c.City, c.Blocked));
    }

    private static async Task<string> IndexRowsAsync(IStateStore store)
    {
        var rows = await store.ListStatesAsync(TestContexts.Default.Tenant, SalesStreams.CustomerNumberIndexCategory, "", null, 1000, Ct);
        return Json(rows.OrderBy(r => r.Stream.Key, StringComparer.Ordinal).Select(r => new { key = r.Stream.Key, r.Version, r.State }).ToArray());
    }

    [Fact]
    public async Task P50_a_400_letter_cyrillic_number_is_the_same_typed_error_on_both_kernels()
    {
        // [SCENARIO] P50 (review of #248): before the cap it reached the index key and PostgreSQL threw (a 500).
        await using var pg = await KernelAsync();
        var memory = Books();
        var cyrillic = new string('Ж', 399) + "1";

        foreach (var command in new Command[] { Customer(CustomerC, CustomerName, vatNumber: cyrillic), Customer(CustomerC, CustomerName, registrationNumber: cyrillic) })
        {
            var p = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            var m = memory.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.False(p.Committed);
            Assert.Equal(Json(m.Errors), Json(p.Errors));
            Assert.Contains(p.Errors, e => e.Code is SalesErrors.CustomerVatNumberTooLong or SalesErrors.CustomerRegistrationNumberTooLong);
        }

        Assert.Null(await pg.GetStateAsync(TestContexts.Default.Tenant, C, Ct));
    }

    [Fact]
    public async Task P56_two_concurrent_updates_setting_the_same_vat_number_warn_once_naming_the_other()
    {
        // [SCENARIO] P56 (review of #248): no number is drawn, so only the index row read can order them. Both plans are
        // held between their phases until both are decided on the same index rows; the one that commits second reruns
        // (its read of the row changed) and warns about the first.
        var database = await postgres.CreateDatabaseAsync();
        var held = new System.Collections.Concurrent.ConcurrentDictionary<Guid, bool>();
        var arrived = 0;
        var bothDecided = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (attempt == 0 && held.ContainsKey(plan.PlanId))
                {
                    if (Interlocked.Increment(ref arrived) % 2 == 0)
                    {
                        bothDecided.TrySetResult();
                    }

                    await bothDecided.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                }
            },
        };
        await using var pg = await PostgresKernel.CreateAsync(database, Modules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());

        for (var i = 0; i < 5; i++)
        {
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            await Exec(pg, Customer(a, "A " + i));
            await Exec(pg, Customer(b, "B " + i));
            arrived = 0;
            bothDecided = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var vat = $"EE20000{i:0000}";
            var updateA = new UpdateCustomer(Guid.NewGuid(), a, VatNumber: Optional.Of(vat));
            var updateB = new UpdateCustomer(Guid.NewGuid(), b, VatNumber: Optional.Of(vat));
            held.TryAdd(updateA.CommandId, true);
            held.TryAdd(updateB.CommandId, true);

            var results = await Task.WhenAll(
                Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(updateA), Ct), Ct),
                Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(updateB), Ct), Ct));

            Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
            var warned = Assert.Single(results, r => r.Warnings.Count > 0);
            var warning = Assert.Single(warned.Warnings);
            var other = warned == results[0] ? b : a;
            Assert.Equal((SalesErrors.CustomerDuplicateVatNumber, other.ToString("D")), (warning.Code, warning.Args!["customerId"]));
        }
    }

    [Fact]
    public async Task P57_a_rebuild_gives_index_rows_identical_to_the_live_ones_and_to_the_in_memory_kernel()
    {
        await using var pg = await KernelAsync();
        var memory = Books();
        Command[] sequence =
        [
            Customer(CustomerD, "Beta AS", "10000001", "EE100000001"),
            NewCustomer(),
            Customer(CustomerE, "Gamma AS", "1000 0001", "ee 100 000 001"),
            new UpdateCustomer(Id(), CustomerD, VatNumber: Optional.Of("EE100000009")),
            new UpdateCustomer(Id(), CustomerE, RegistrationNumber: Optional.Clear<string?>()),
            new RestoreCustomerVersion(Id(), CustomerD, 1),
            new UpdateCustomer(Id(), CustomerC, VatNumber: Optional.Of("EE100000009")),
        ];
        foreach (var command in sequence)
        {
            await Exec(pg, command);
            memory.Execute(TestContexts.Default, CommandPlan.Of(command));
        }

        var live = await IndexRowsAsync(pg);
        await pg.RebuildProjectionsAsync(Ct);
        var rebuilt = await IndexRowsAsync(pg);

        Assert.NotEqual("[]", live);
        Assert.Equal(live, rebuilt);
        Assert.Equal(await IndexRowsAsync(memory), live);
        Assert.Equal(PartyDetailsPropertyTests.IndexRows(memory), PartyDetailsPropertyTests.IndexRows(memory.Replay()));
    }

    [Fact]
    public async Task A_customer_row_stored_before_this_change_reads_without_number_and_new_fields()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, Modules(), new PostgresKernelOptions(), Ct);
        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());
        await Exec(pg, Customer(CustomerC, CustomerName, "10000001", email: "arved@acme.ee", city: "Tallinn"));

        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                "UPDATE stream SET state = state - 'number' - 'email' - 'phone' - 'contactName' - 'postalCode' - 'city' - 'countryCode' - 'languageCode' - 'blocked' WHERE category = @category AND key = @key",
                connection);
            command.Parameters.AddWithValue("category", C.Category);
            command.Parameters.AddWithValue("key", C.Key);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        var state = await StateAsync<CustomerState>(pg, C);
        Assert.Equal(((string?)null, (string?)null, (string?)null, false), (state.Number, state.Email, state.City, state.Blocked));
        Assert.Equal((CustomerName, "10000001", 1L), (state.Name, state.RegistrationNumber, state.Version));
    }
}
