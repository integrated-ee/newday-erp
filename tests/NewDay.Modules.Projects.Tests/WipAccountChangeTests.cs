using NewDay.Kernel;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Code review of the services stream (implementer's test): the project posting setup may name new WIP accounts at any
/// time. The next WIP posting reverses the posted WIP on the accounts that hold it and posts the WIP on the new ones,
/// so the WIP account's balance for the project is always the WIP of its last posting (spec services invariants).
/// </summary>
public sealed class WipAccountChangeTests
{
    private const string NewWipAccount = "1260";

    private const string NewRevenueAccount = "3060";

    private static readonly PartyRef Web1Party = ProjectStreams.Party(Web1);

    private static Command[] MoveSetup() =>
    [
        new CreateAccount(Id(), NewWipAccount, "Projektide lõpetamata tööd", AccountCategory.Asset),
        new CreateAccount(Id(), NewRevenueAccount, "Projektide lõpetamata tööde muutus", AccountCategory.Income),
        new SetProjectPostingSetup(Id(), NewWipAccount, NewRevenueAccount),
    ];

    [Fact]
    public void After_the_setup_moved_the_next_posting_moves_the_WIP_to_the_new_accounts()
    {
        var result = WithMonthApproved().GivenExecuted([.. WipSetup(), Wip(Nov30), .. MoveSetup()]).When(Wip(Dec31));

        result.ThenEvents(new ProjectWipPosted(Web1, Dec31, Dec31, 1529.65m, 1529.65m, 0m));
        result.ThenLines((WipAccount, -1529.65m), (WipRevenueAccount, 1529.65m), (NewWipAccount, 1529.65m), (NewRevenueAccount, -1529.65m));
        Assert.Equal(0m, Balance(result.Kernel, WipAccount, Web1Party));
        Assert.Equal(1529.65m, Balance(result.Kernel, NewWipAccount, Web1Party));
        Assert.Equal(
            (NewWipAccount, NewRevenueAccount, 2L),
            result.Kernel.State<ProjectWipAccountsState>(ProjectStreams.WipAccounts(Company, Web1)) is { } held ? (held.WipAccount, held.WipRevenueAccount, held.Version) : default);
    }

    [Fact]
    public void A_change_of_WIP_and_of_accounts_in_one_posting_reverses_the_old_and_posts_the_new_amount()
    {
        var kernel = MonthKernel([.. WipSetup(), Wip(Nov30), InvoiceTm(Nov3, Dec2), .. MoveSetup()]);

        var december = Run(kernel, Wip(Dec31));

        // E1, X1 and E2 (1058.40) were billed on 2 Dec: WIP is E3 alone (471.25).
        Assert.Equal(
            new[] { (WipAccount, -1529.65m), (WipRevenueAccount, 1529.65m), (NewWipAccount, 471.25m), (NewRevenueAccount, -471.25m) },
            AccountsAndAmounts(december.JournalEntries.Single()));
        Assert.Equal(0m, Balance(kernel, WipAccount, Web1Party));
        Assert.Equal(471.25m, Balance(kernel, NewWipAccount, Web1Party));
        Assert.Equal(471.25m, ProjectLedger(kernel)!.PostedWip);

        var again = Run(kernel, Wip(Dec31));
        Assert.Empty(again.Events);
        Assert.Empty(again.JournalEntries);
    }

    [Fact]
    public void A_setup_moved_before_any_WIP_was_posted_simply_posts_on_the_new_accounts()
    {
        var result = WithMonthApproved().GivenExecuted([.. WipSetup(), .. MoveSetup()]).When(Wip(Nov30));

        result.ThenLines((NewWipAccount, 1529.65m), (NewRevenueAccount, -1529.65m));
    }
}
