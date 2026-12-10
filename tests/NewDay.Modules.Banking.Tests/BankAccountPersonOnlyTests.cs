using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec docs/specs/slice-4/seller-master-data.md decision 12 (SM9), from the review of #282: company bank accounts are
/// printed on documents, so creating or changing one is for a person who signed in within the last 15 minutes (the
/// kernel's step-up), as for payment files; agents and plugins are refused; in-process system actors are exempt.
/// </summary>
public sealed class BankAccountPersonOnlyTests
{
    private static CommandContext Stale => Person("stale-user", minutesAgo: 20);

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    public void SM9_an_agent_or_plugin_cannot_create_or_change_a_company_bank_account(ActorKind kind)
    {
        // [SCENARIO] SM9
        var kernel = NewKernel(null, NewLhv());
        var actor = As(kind) with { SignedInAt = DateTimeOffset.UtcNow };

        var create = Exec(kernel, actor, NewLhv("SEB", "EE231010220000000001", name: "SEB"));
        var rename = Exec(kernel, actor, new UpdateBankAccount(Id(), Lhv, Name: "Renamed"));

        foreach (var result in new[] { create, rename })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((BankErrors.AccountNeedsPerson, "person-required"), (error.Code, error.Rule));
        }

        Assert.Null(kernel.State<BankAccountState>(BankStreams.Account(Company, "SEB")));
        Assert.Equal(LhvName, kernel.State<BankAccountState>(BankStreams.Account(Company, Lhv))!.Name);
    }

    [Fact]
    public void SM9_an_agent_acting_for_a_person_is_refused()
    {
        // [SCENARIO] SM9
        var kernel = NewKernel(null);

        var result = Exec(kernel, AgentForP, NewLhv());

        Assert.Equal(BankErrors.AccountNeedsPerson, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void SM9_a_person_needs_a_recent_sign_in_to_create_or_change_one()
    {
        // [SCENARIO] SM9: signed in 20 minutes ago or with no sign-in time: refused; a minute ago: committed.
        var kernel = NewKernel(null);

        var stale = Exec(kernel, Stale, NewLhv());
        var unknown = Exec(kernel, TestContexts.Default, NewLhv());
        var fresh = Exec(kernel, P, NewLhv());
        var staleUpdate = Exec(kernel, Stale, new UpdateBankAccount(Id(), Lhv, Blocked: true));
        var freshUpdate = Exec(kernel, P, new UpdateBankAccount(Id(), Lhv, Blocked: true));

        foreach (var refused in new[] { stale, unknown, staleUpdate })
        {
            Assert.Equal((KernelErrorCodes.RecentSignInRequired, "recent-sign-in"), (Assert.Single(refused.Errors).Code, refused.Errors[0].Rule));
        }

        Assert.True(fresh.Committed, Json(fresh.Errors));
        Assert.True(freshUpdate.Committed, Json(freshUpdate.Errors));
        Assert.True(kernel.State<BankAccountState>(BankStreams.Account(Company, Lhv))!.Blocked);
    }

    [Fact]
    public void SM9_an_in_process_system_actor_is_exempt()
    {
        // [SCENARIO] SM9: seeds run as the system actor without a sign-in.
        var kernel = NewKernel(null);

        var created = Exec(kernel, As(ActorKind.System), NewLhv());
        var updated = Exec(kernel, As(ActorKind.System), new UpdateBankAccount(Id(), Lhv, Name: "Renamed"));

        Assert.True(created.Committed, Json(created.Errors));
        Assert.True(updated.Committed, Json(updated.Errors));
    }
}
