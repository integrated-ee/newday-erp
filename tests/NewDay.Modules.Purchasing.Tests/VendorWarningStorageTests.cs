using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> section 5 and "Tests that change" (the vendor equivalents of CW40–CW42), on
/// the in-memory kernel and on PostgreSQL (Testcontainers, needs Docker): a vendor saved with another vendor's
/// registration and VAT number stores both warnings on its audit record; a retry returns them as decided, in order,
/// equal on both kernels, also after the other vendor's numbers changed.
/// </summary>
public sealed class VendorWarningStorageTests(PurchasePostgres postgres) : IClassFixture<PurchasePostgres>
{
    private static readonly Guid VendorX = new("00000000-0000-4000-8000-00000000f0f3");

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

    /// <summary>X: "Kontoritarbed Duplikaat" with V's registration and VAT numbers (as P34).</summary>
    private static CreateVendor X() =>
        new(Id(), VendorX, "Kontoritarbed Duplikaat", EstonianPostingGroups.Domestic, 14, VendorVReg, VendorVVat, "Pärnu mnt 10", null, PartyVatTreatment.Domestic);

    private static void AssertNamesV1(IReadOnlyList<TypedError> warnings)
    {
        Assert.Equal(new[] { PurchaseErrors.VendorDuplicateRegistrationNumber, PurchaseErrors.VendorDuplicateVatNumber }.Order(StringComparer.Ordinal), warnings.Select(w => w.Code).Order(StringComparer.Ordinal));
        Assert.All(warnings, w =>
        {
            Assert.Equal(("V-0001", VendorV.ToString("D")), (w.Args!["number"], w.Args["vendorId"]));
            Assert.Equal(2, w.Args.Count);
            Assert.DoesNotContain(VendorVName, w.Message, StringComparison.Ordinal);
            Assert.Null(ShippedWarnings.Violation(w, ShippedWarnings.All));
        });
    }

    [Fact]
    public async Task A_vendor_saved_with_duplicate_warnings_stores_them_and_a_retry_returns_them_equal_on_both_kernels()
    {
        // [SCENARIO] CW40/CW41 for vendors.
        var kernels = await KernelsAsync();
        try
        {
            var retries = new List<string>();
            foreach (var kernel in kernels)
            {
                await CommitAsync(kernel, NewCompany());
                await CommitAsync(kernel, ApplyPack());
                await CommitAsync(kernel, NewVendor());
                var x = X();

                var first = await CommitAsync(kernel, x);
                var audit = Assert.Single(await Assert.IsAssignableFrom<IKernelHistory>(kernel).FindAuditAsync(TestContexts.Default.Tenant, [x.CommandId], Ct));
                var again = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(x), Ct);

                Assert.Equal(2, first.Warnings.Count);
                AssertNamesV1(first.Warnings);
                Assert.Equal(Json(first.Warnings), Json(audit.Warnings));
                Assert.True(again.Duplicate && again.Committed);
                Assert.Equal(Json(first.Warnings), Json(again.Warnings));
                Assert.Equal(Json(first.Steps[0].Warnings), Json(Assert.Single(again.Steps).Warnings));
                retries.Add(Json(again.Warnings));
            }

            Assert.Equal(retries[0], retries[1]);
        }
        finally
        {
            await DisposeAllAsync(kernels);
        }
    }

    [Fact]
    public async Task After_V_changes_its_numbers_a_retry_of_X_still_returns_the_warnings_naming_V_0001()
    {
        // [SCENARIO] CW42 for vendors: a retry returns what was stored, never a new decision.
        var kernels = await KernelsAsync();
        try
        {
            foreach (var kernel in kernels)
            {
                await CommitAsync(kernel, NewCompany());
                await CommitAsync(kernel, ApplyPack());
                await CommitAsync(kernel, NewVendor());
                var x = X();
                var first = await CommitAsync(kernel, x);
                await CommitAsync(kernel, new UpdateVendor(Id(), VendorV, RegistrationNumber: Optional.Of("10000099"), VatNumber: Optional.Of("EE100000099")));

                var again = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(x), Ct);

                Assert.True(again.Duplicate);
                AssertNamesV1(again.Warnings);
                Assert.Equal(Json(first.Warnings), Json(again.Warnings));
            }
        }
        finally
        {
            await DisposeAllAsync(kernels);
        }
    }
}
