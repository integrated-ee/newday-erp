using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> section 5 (CW40–CW43), on the in-memory kernel and on PostgreSQL
/// (Testcontainers, needs Docker): the duplicate-VAT warning a customer was saved with is stored on its audit record, a
/// retry returns it exactly as decided (equal on both kernels) even after the other customer changed, and a new
/// decision sees the current state.
/// </summary>
public sealed class CustomerWarningStorageTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private const string SaareKala = "Saare Kala OÜ";

    private async Task<IKernel[]> KernelsAsync() =>
    [
        new InMemoryKernel(ModuleCatalog.Build(AllModules())),
        await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct),
    ];

    private static async ValueTask DisposeAllAsync(IKernel[] kernels)
    {
        foreach (var kernel in kernels.OfType<IAsyncDisposable>())
        {
            await kernel.DisposeAsync();
        }
    }

    private static async Task<ExecutionResult> CommitAsync(IKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        return result;
    }

    /// <summary>Company EE with the pack and customer C "Acme OÜ" (C-0001, registration 10000001, VAT EE100000001).</summary>
    private static async Task GivenCAsync(IKernel kernel)
    {
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewCustomer() })
        {
            await CommitAsync(kernel, command);
        }
    }

    /// <summary>D: "Saare Kala OÜ" with C's VAT number and no registration number.</summary>
    private static CreateCustomer D(Guid? customerId = null, Guid? commandId = null) =>
        PartyKit.Customer(customerId ?? CustomerD, SaareKala, vatNumber: "EE100000001", commandId: commandId);

    private static async Task<AuditRecord> AuditAsync(IKernel kernel, Guid commandId) =>
        Assert.Single(await Assert.IsAssignableFrom<IKernelHistory>(kernel).FindAuditAsync(TestContexts.Default.Tenant, [commandId], Ct));

    /// <summary>CW40's warning exactly: the duplicate-VAT code on <c>vatNumber</c>, naming the other customer by number and id only.</summary>
    private static void AssertDuplicateVat(TypedError warning, string number, Guid customer)
    {
        Assert.Equal((SalesErrors.CustomerDuplicateVatNumber, "vatNumber", "unique-vat-number"), (warning.Code, warning.Field, warning.Rule));
        Assert.Equal(number, warning.Args!["number"]);
        Assert.Equal(customer.ToString("D"), warning.Args["customerId"]);
        Assert.Equal(2, warning.Args.Count);
        Assert.Contains(number, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerName, warning.Message, StringComparison.Ordinal);
        Assert.Null(ShippedWarnings.Violation(warning, ShippedWarnings.All));
    }

    [Fact]
    public async Task CW40_D_is_saved_as_C_0002_with_the_duplicate_vat_warning_and_its_audit_record_stores_it()
    {
        // [SCENARIO] CW40 (both kernels)
        var kernels = await KernelsAsync();
        try
        {
            var stored = new List<string>();
            foreach (var kernel in kernels)
            {
                await GivenCAsync(kernel);
                var d = D();

                var result = await CommitAsync(kernel, d);

                Assert.Equal("C-0002", Assert.Single(result.Numbers).Value);
                AssertDuplicateVat(Assert.Single(result.Warnings), "C-0001", CustomerC);
                Assert.Equal(Json(result.Warnings), Json(Assert.Single(result.Steps).Warnings));
                var audit = await AuditAsync(kernel, d.CommandId);
                Assert.Equal(Json(result.Warnings), Json(audit.Warnings));
                stored.Add(Json(audit.Warnings));
            }

            Assert.Equal(stored[0], stored[1]);
        }
        finally
        {
            await DisposeAllAsync(kernels);
        }
    }

    [Fact]
    public async Task CW41_a_retry_of_D_is_a_duplicate_with_the_same_warning_equal_on_both_kernels()
    {
        // [SCENARIO] CW41: before #324 the duplicate came back with no warnings.
        var kernels = await KernelsAsync();
        try
        {
            var retries = new List<string>();
            foreach (var kernel in kernels)
            {
                await GivenCAsync(kernel);
                var d = D();
                var first = await CommitAsync(kernel, d);

                var again = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(d), Ct);

                Assert.True(again.Duplicate && again.Committed);
                Assert.Equal(Json(first.Warnings), Json(again.Warnings));
                Assert.Equal(Json(first.Steps[0].Warnings), Json(Assert.Single(again.Steps).Warnings));
                AssertDuplicateVat(Assert.Single(again.Warnings), "C-0001", CustomerC);
                retries.Add(Json(new { again.Warnings, again.Numbers, steps = again.Steps.Select(s => s.Warnings) }));
            }

            Assert.Equal(retries[0], retries[1]);
        }
        finally
        {
            await DisposeAllAsync(kernels);
        }
    }

    [Fact]
    public async Task CW42_after_C_changes_its_vat_number_a_retry_of_D_still_returns_the_warning_as_decided()
    {
        // [SCENARIO] CW42: stored as decided, though deciding D now would not warn.
        var kernels = await KernelsAsync();
        try
        {
            foreach (var kernel in kernels)
            {
                await GivenCAsync(kernel);
                var d = D();
                var first = await CommitAsync(kernel, d);
                await CommitAsync(kernel, new UpdateCustomer(Id(), CustomerC, VatNumber: Optional.Of("EE100000002")));

                // Control: a fresh decision of D's payload now names D (C-0002), the only holder of EE100000001, never C-0001.
                var fresh = await kernel.SimulateAsync(TestContexts.Default, CommandPlan.Of(D(Id(), Id())), Ct);
                Assert.DoesNotContain(fresh.Warnings, w => w.Args?.GetValueOrDefault("number") == "C-0001");

                var again = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(d), Ct);

                Assert.True(again.Duplicate);
                AssertDuplicateVat(Assert.Single(again.Warnings), "C-0001", CustomerC);
                Assert.Equal(Json(first.Warnings), Json(again.Warnings));
            }
        }
        finally
        {
            await DisposeAllAsync(kernels);
        }
    }

    [Fact]
    public async Task CW43_a_new_simulation_of_Ds_payload_sees_the_current_state_and_names_C_0001_and_C_0002()
    {
        // [SCENARIO] CW43: a new decision is never read from storage.
        var kernels = await KernelsAsync();
        try
        {
            var outcomes = new List<string>();
            foreach (var kernel in kernels)
            {
                await GivenCAsync(kernel);
                await CommitAsync(kernel, D());

                var simulated = await kernel.SimulateAsync(TestContexts.Default, CommandPlan.Of(D(Id(), Id())), Ct);

                Assert.False(simulated.Duplicate);
                Assert.True(simulated.Succeeded, Json(simulated.Errors));
                Assert.Equal(2, simulated.Warnings.Count);
                Assert.All(simulated.Warnings, w => Assert.Equal(SalesErrors.CustomerDuplicateVatNumber, w.Code));
                Assert.Equal(
                    new[] { ("C-0001", CustomerC.ToString("D")), ("C-0002", CustomerD.ToString("D")) },
                    simulated.Warnings.Select(w => (w.Args!["number"], w.Args["customerId"])).OrderBy(p => p.Item1, StringComparer.Ordinal).ToArray());
                Assert.All(simulated.Warnings, w => Assert.Null(ShippedWarnings.Violation(w, ShippedWarnings.All)));
                outcomes.Add(Json(simulated.Warnings));
            }

            Assert.Equal(outcomes[0], outcomes[1]);
        }
        finally
        {
            await DisposeAllAsync(kernels);
        }
    }
}
