using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.FourEyes;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>Spec docs/specs/second-person-setting.md SP25 (#1107), the vendor's part, on PostgreSQL (needs Docker).</summary>
public sealed class VendorSecondPersonPostgresTests(PurchasePostgres postgres) : IClassFixture<PurchasePostgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task CommitsAsync(PostgresKernel kernel, CommandContext who, Command command)
    {
        var result = await kernel.ExecuteAsync(who, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
    }

    [Fact]
    public async Task SP25_a_confirmation_decided_while_it_was_off_is_decided_again_when_it_is_turned_on_before_the_commit()
    {
        // [SCENARIO] SP25 as SP12, [INVARIANT] nothing commits on a setting that no longer holds.
        var confirm = new ConfirmVendorBankAccountChange(Id(), VendorV, 2);
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var other = await PostgresKernel.CreateAsync(connectionString, AllModules(), new PostgresKernelOptions(), Ct);
        var attempts = 0;
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, _, _) =>
            {
                if (plan.PlanId == confirm.CommandId && ++attempts == 1)
                {
                    await CommitsAsync(other, P, new SetSecondPerson(Id(), true));
                }
            },
        };
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, AllModules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
        await CommitsAsync(kernel, TestContexts.Default, NewCompany());
        await CommitsAsync(kernel, TestContexts.Default, ApplyPack());
        await CommitsAsync(kernel, TestContexts.Default, NewVendor());
        await CommitsAsync(kernel, P, new SetSecondPerson(Id(), false));
        await CommitsAsync(kernel, P, new SetVendorCallbackPhone(Id(), VendorV, PhoneAsTyped));
        await CommitsAsync(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount(IbanB)]));
        await CommitsAsync(kernel, P, Callback(2));

        var result = await kernel.ExecuteAsync(P, CommandPlan.Of(confirm), Ct);

        Assert.True(attempts >= 1, "The setting must have been turned on between decision and commit.");
        Assert.False(result.Committed);
        Assert.Equal(PurchaseErrors.VendorFourEyesSamePerson, Assert.Single(result.Errors).Code);
        var vendor = await kernel.StateAsync<VendorState>(PurchaseStreams.Vendor(Company, VendorV), Ct);
        Assert.Empty(vendor!.BankAccounts);
        Assert.Equal(Json(new[] { new VendorBankAccount(IbanB) }), Json(vendor.PendingBankAccounts));
    }
}
