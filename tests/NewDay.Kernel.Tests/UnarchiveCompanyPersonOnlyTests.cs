using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.PersonOnly;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.PersonOnly.PersonOnlyKit;

namespace NewDay.Kernel.Tests;

/// <summary>
/// #859: <c>company.unarchive</c> keeps <c>company.unarchive-needs-person</c>, rule <c>person-required</c>
/// (docs/specs/company-archive.md CA9). The company is archived when the command is sent directly. An archived company
/// refuses every other command (CA20, CA40), a schedule and the command a follow-up answers among them, but not the answer
/// to a waiting request of exactly this command (CA65). In those scenarios it is not archived; unarchiving it is then
/// accepted and saves nothing (CA4).
/// </summary>
public sealed class UnarchiveCompanyPersonOnlyTests : SignedInPersonOnlyCommandTests
{
    private const string Admin = "admin-1";

    protected override KeptRefusal Kept => new(CompanyArchiveErrorCodes.UnarchiveNeedsPerson, "person-required");

    private static InMemoryKernel Kernel(IModule[] more, TimeProvider clock) =>
        new(ModuleCatalog.Build([new ArchiveToyModule(), new CompanyArchiveModule(), .. more]), clock);

    protected override PersonOnlyWorld World(IModule[] more, TimeProvider clock)
    {
        var kernel = Kernel(more, clock);
        Commit(kernel, SignedIn(Admin), new ArchiveCompany(Id()));
        return new PersonOnlyWorld(kernel, id => new UnarchiveCompany(id), Admin);
    }

    protected override PersonOnlyWorld WorldForOtherCommands(IModule[] more, TimeProvider clock) =>
        new(Kernel(more, clock), id => new UnarchiveCompany(id), Admin);

    [Theory]
    [InlineData("person-without-sign-in-time")]
    [InlineData("agent-for-person-with-sign-in-time")]
    public void Whoever_may_not_unarchive_leaves_the_company_archived_and_a_signed_in_person_unarchives_it(string who)
    {
        // CA2, CA9: the record tells whether the refusal held and whether the command worked.
        var world = World([], new PersonOnlyClock());
        var context = who == "person-without-sign-in-time" ? WithoutSignInTime(Admin) : NotAPerson(who, Admin);

        AssertRefused(world.Kernel, context, Kept, world.Make(Id()));
        Assert.True(Archived(world), "The refused command left the company archived.");

        AssertCommits(world.Kernel, SignedIn(Admin, TimeSpan.FromHours(8)), world.Make(Id()));
        Assert.False(Archived(world), "A person who signed in this morning unarchives it.");
    }

    [Fact]
    public void A_person_without_a_sign_in_time_and_without_a_reason_is_told_about_the_sign_in_first()
    {
        // CA6 asks a person for a reason; a person who may not run the command at all is not asked for one (ADR 0063, "before
        // the reason checks").
        var world = World([], new PersonOnlyClock());

        AssertRefused(world.Kernel, TestContexts.WithoutReason(WithoutSignInTime(Admin)), Kept, world.Make(Id()));

        var asked = world.Kernel.Execute(TestContexts.WithoutReason(SignedIn(Admin)), CommandPlan.Of(world.Make(Id())));
        Assert.Equal(KernelErrorCodes.ReasonRequired, Assert.Single(asked.Errors).Code);
    }

    private static bool Archived(PersonOnlyWorld world) =>
        world.Kernel.State<CompanyArchiveState>(CompanyArchive.RecordOf(Company))?.Archived == true;
}
