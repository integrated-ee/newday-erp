using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.PersonOnly;
using static NewDay.Kernel.Tests.PersonOnly.PersonOnlyKit;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// #859 keeps the module's own check of <c>vendor.update</c>: only unblocking a vendor needs a person (P54), while a
/// declaration would cover the whole command, renaming a vendor from a schedule included. So the three routes the
/// declaration closes stay open for it, even when it unblocks: a person whose sign-in time is not known, a sync reactor's
/// follow-up inside a person's plan, and a schedule, which runs as the person who saved it.
/// </summary>
public sealed class VendorUpdateNotPersonOnlyTests
{
    private const string NewName = "Renamed OÜ";

    private static UpdateVendor RenameAndUnblock(Guid id) => new(id, VendorV, Name: NewName, Blocked: false);

    private static InMemoryKernel WithBlockedVendor(IModule[] more, TimeProvider clock)
    {
        var kernel = VendorControlWorld.WithVendor(more, clock);
        Commit(kernel, SignedIn(VendorControlWorld.P), new UpdateVendor(PurchaseTestData.Id(), VendorV, Blocked: true));
        Assert.True(Vendor(kernel).Blocked);
        return kernel;
    }

    private static VendorState Vendor(InMemoryKernel kernel) =>
        kernel.State<VendorState>(PurchaseStreams.Vendor(PurchaseTestData.Company, VendorV)) ?? throw new InvalidOperationException("Vendor V is not there.");

    private static void AssertRenamedAndUnblocked(InMemoryKernel kernel) => Assert.Equal((NewName, false), (Vendor(kernel).Name, Vendor(kernel).Blocked));

    [Fact]
    public void A_person_whose_sign_in_time_is_not_known_still_unblocks_a_vendor()
    {
        var kernel = WithBlockedVendor([], new PersonOnlyClock());

        AssertCommits(kernel, WithoutSignInTime(VendorControlWorld.P), RenameAndUnblock(PurchaseTestData.Id()));

        AssertRenamedAndUnblocked(kernel);
    }

    [Fact]
    public void A_follow_up_in_a_persons_plan_still_unblocks_a_vendor()
    {
        var asking = new AskingModule();
        var kernel = WithBlockedVendor([asking], new PersonOnlyClock());
        asking.Answer = RenameAndUnblock;

        var result = AssertCommits(kernel, SignedIn(VendorControlWorld.P), new Ask(PurchaseTestData.Id()));

        Assert.IsType<UpdateVendor>(result.Steps[^1].Command);
        AssertRenamedAndUnblocked(kernel);
    }

    [Fact]
    public async Task A_schedule_still_unblocks_a_vendor_while_nobody_is_signed_in()
    {
        var clock = new PersonOnlyClock();
        var kernel = WithBlockedVendor([new SchedulerModule()], clock);
        var step = new ScheduledStep("vendor.update", JsonSerializer.SerializeToElement(new { vendorId = VendorV, name = NewName, blocked = false }));
        Commit(kernel, SignedIn(VendorControlWorld.P), new CreateSchedule(PurchaseTestData.Id(), "unblock", "Unblock V", [step], EveryNoon, Reason: "test"));

        clock.Now = Now.AddHours(2).AddSeconds(30);
        var report = Assert.Single(await RunDueAsync(kernel, new NobodySignedIn(), clock));

        Assert.True(report.Outcome == ScheduleRunOutcome.Succeeded, KernelJson.Canonical(report.Errors));
        AssertRenamedAndUnblocked(kernel);
        Assert.Equal(new Actor(VendorControlWorld.P, ActorKind.Person), Assert.Single(kernel.Audit, a => a.CommandName == "vendor.update" && a.PlanId == report.PlanId).Actor);
    }

    /// <summary>Allows every principal; nobody is signed in when a schedule runs.</summary>
    private sealed class NobodySignedIn : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }
}
