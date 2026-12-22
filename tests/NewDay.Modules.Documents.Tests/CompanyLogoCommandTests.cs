using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Tests.CompanyLogoKit;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> increment B (#503): the two logo commands at the kernel. Every
/// <c>When</c> simulates first and fails when simulate and commit differ or simulate writes. The route is in
/// NewDay.Host.Tests (<c>CompanyLogoHostTests</c>).
/// </summary>
public sealed class CompanyLogoCommandTests
{
    private static CommandContext As(ActorKind kind, bool forPerson = false) => TestContexts.SignedInNow with
    {
        Actor = new Actor("test-" + kind, kind),
        OnBehalfOf = forPerson ? new Actor("test-user", ActorKind.Person) : null,
    };

    // --- CL1, CL4, CL5, CL6: setting and clearing ----------------------------------------------------------------------------

    [Fact]
    public void The_logo_is_the_companys_own_record()
    {
        Assert.Equal("documents.company-logo", DocumentStreams.CompanyLogoCategory);
        Assert.Equal(StreamId.For("documents.company-logo", Company.Value.ToString("D")), DocumentStreams.CompanyLogo(Company));
    }

    [Fact]
    public void CL1_setting_a_logo_saves_version_1_and_the_change_log_names_who_and_why()
    {
        // [SCENARIO] CL1
        var command = Set(Logo1);

        var result = WithCompany().When(command);

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        result.ThenState(LogoRecord, new CompanyLogoState(Logo1));
        Assert.Equal([Logo1], Versions(result.Kernel));
        var audit = Assert.Single(result.Kernel.Audit, a => a.CommandId == command.CommandId);
        Assert.Equal((TestContexts.Default.Actor, TestContexts.Reason), (audit.Actor, audit.Provenance.Reason));
    }

    [Fact]
    public void CL3_setting_the_current_logo_again_saves_nothing()
    {
        // [SCENARIO] CL3
        var result = WithCompany().GivenExecuted(Set(Logo1)).When(Set(Logo1));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        result.ThenNoEvents();
        Assert.Equal([Logo1], Versions(result.Kernel));
    }

    [Fact]
    public void CL4_CL6_another_logo_and_the_first_one_again_are_new_versions()
    {
        // [SCENARIO] CL4, CL6
        var result = WithCompany().GivenExecuted(Set(Logo1), Set(Logo2)).When(Set(Logo1));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal([Logo1, Logo2, Logo1], Versions(result.Kernel));
    }

    [Fact]
    public void A_retry_of_a_set_command_with_the_same_id_does_not_bring_its_logo_back()
    {
        // Idempotency by command id, as for every command: CL6e is about a request, which gets a new id each time.
        var first = Set(Logo1);
        var kernel = NewKernel(null, first, Set(Logo2));

        var retry = Run(kernel, first);

        Assert.True(retry.Succeeded, Json(retry.Errors));
        Assert.Equal([Logo1, Logo2], Versions(kernel));
    }

    [Fact]
    public void CL5_clearing_saves_a_version_without_a_logo_and_clearing_again_saves_nothing()
    {
        // [SCENARIO] CL5
        var cleared = WithCompany().GivenExecuted(Set(Logo1)).When(Clear());
        Assert.True(cleared.Executed.Committed, Json(cleared.Executed.Errors));
        Assert.Equal([Logo1, null], Versions(cleared.Kernel));

        var again = WithCompany().GivenExecuted(Set(Logo1), Clear()).When(Clear());
        Assert.True(again.Executed.Succeeded, Json(again.Executed.Errors));
        Assert.Equal([Logo1, null], Versions(again.Kernel));

        var never = WithCompany().When(Clear());
        Assert.True(never.Executed.Succeeded, Json(never.Executed.Errors));
        Assert.Empty(Versions(never.Kernel));
    }

    [Fact]
    public void CL6b_the_kernel_can_restore_an_earlier_logo()
    {
        // [SCENARIO] CL6b: a kernel property; no signed-in caller can run this command (CL6a, in the host's tests).
        var result = WithCompany().GivenExecuted(Set(Logo1), Set(Logo2), Clear()).When(new RestoreRecordVersion(Id(), LogoRecord.ToString(), 1));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal([Logo1, Logo2, null, Logo1], Versions(result.Kernel));
    }

    [Fact]
    public void CL18_the_logo_is_of_one_company_only()
    {
        // [SCENARIO] CL18, the record; the bytes and the tenant are in the document and host tests.
        var kernel = NewKernel(null, Set(Logo1));
        var other = TestContexts.SignedInNow with { Company = new CompanyId(Guid.NewGuid()) };
        var created = kernel.Execute(other, CommandPlan.Of(NewCompany() with { CompanyId = other.Company.Value }));
        Assert.True(created.Committed, Json(created.Errors));
        var theirs = DocumentStreams.CompanyLogo(other.Company);
        Assert.Null(kernel.State<CompanyLogoState>(theirs));

        var set = kernel.Execute(other, CommandPlan.Of(Set(Logo2)));
        var clear = kernel.Execute(other, CommandPlan.Of(Clear()));

        Assert.True(set.Committed && clear.Committed, Json(set.Errors) + Json(clear.Errors));
        Assert.Equal(2, kernel.RecordVersions.Count(v => v.Record == theirs));
        Assert.Equal([Logo1], Versions(kernel));
    }

    // --- CL15a, CL15b: a person only --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ActorKind.Agent, false)]
    [InlineData(ActorKind.Agent, true)]
    [InlineData(ActorKind.Plugin, false)]
    [InlineData(ActorKind.Plugin, true)]
    public void CL15a_an_agent_or_plugin_can_neither_set_nor_clear_the_logo(ActorKind kind, bool forPerson)
    {
        // [SCENARIO] CL15a, the handlers; also when it acts for a person.
        foreach (var command in new Command[] { Set(Logo2), Clear() })
        {
            var result = WithCompany().GivenExecutedAs(TestContexts.SignedInNow, Set(Logo1)).As(As(kind, forPerson)).When(command);

            result.ThenRefused("company-logo.needs-person");
            Assert.Equal("person-required", Assert.Single(result.Executed.Errors).Rule);
            Assert.Equal([Logo1], Versions(result.Kernel));
        }
    }

    [Fact]
    public void CL15a_an_agent_is_refused_even_when_nothing_would_change()
    {
        WithCompany().GivenExecutedAs(TestContexts.SignedInNow, Set(Logo1)).As(As(ActorKind.Agent)).When(Set(Logo1)).ThenRefused("company-logo.needs-person");
        WithCompany().As(As(ActorKind.Agent)).When(Clear()).ThenRefused("company-logo.needs-person");
    }

    [Fact]
    public void CL15b_a_system_actor_and_a_person_without_a_recent_sign_in_may_set_and_clear()
    {
        // [SCENARIO] CL15b, and decision 7: no recent sign-in is needed.
        foreach (var context in new[] { As(ActorKind.System) with { SignedInAt = null }, TestContexts.Default, TestContexts.SignedIn(DateTimeOffset.UtcNow.AddHours(-9)) })
        {
            var kernel = NewKernel();

            var set = kernel.Execute(context, CommandPlan.Of(Set(Logo1)));
            var clear = kernel.Execute(context, CommandPlan.Of(Clear()));

            Assert.True(set.Committed, Json(set.Errors));
            Assert.True(clear.Committed, Json(clear.Errors));
            Assert.Equal([Logo1, null], Versions(kernel));
        }
    }

    // --- CL20: the handler's own checks --------------------------------------------------------------------------------------------

    public static TheoryData<string, string, long, string, int, int, string, string> BadReferences()
    {
        var sha = Logo1.Sha256;
        return new()
        {
            { "a short hash", sha[..63], 100, "image/png", 10, 10, "company-logo.unreadable", "sha256" },
            { "an upper-case hash", new string('A', 64), 100, "image/png", 10, 10, "company-logo.unreadable", "sha256" },
            { "a hash that is a path", "../" + sha[..61], 100, "image/png", 10, 10, "company-logo.unreadable", "sha256" },
            { "an empty hash", "", 100, "image/png", 10, 10, "company-logo.unreadable", "sha256" },
            { "length 0", sha, 0, "image/png", 10, 10, "company-logo.empty", "length" },
            { "one byte too many", sha, 262_145, "image/png", 10, 10, "company-logo.too-large", "length" },
            { "svg", sha, 100, "image/svg+xml", 10, 10, "company-logo.type-not-allowed", "mediaType" },
            { "a type that breaks out of the attribute", sha, 100, "image/png\" onerror=\"x", 10, 10, "company-logo.type-not-allowed", "mediaType" },
            { "2,001 wide", sha, 100, "image/png", 2_001, 10, "company-logo.dimensions-invalid", "width" },
            { "0 wide", sha, 100, "image/png", 0, 10, "company-logo.dimensions-invalid", "width" },
            { "2,001 high", sha, 100, "image/png", 10, 2_001, "company-logo.dimensions-invalid", "height" },
            { "0 high", sha, 100, "image/png", 10, 0, "company-logo.dimensions-invalid", "height" },
        };
    }

    [Theory]
    [MemberData(nameof(BadReferences))]
    public void CL20_the_handler_refuses_a_reference_that_no_checked_file_could_have(string what, string sha256, long length, string mediaType, int width, int height, string code, string field)
    {
        // [SCENARIO] CL20
        var result = WithCompany().When(new SetCompanyLogo(Id(), sha256, length, mediaType, width, height));

        var error = Assert.Single(result.Executed.Errors);
        Assert.True((error.Code, error.Field) == (code, field), $"{what}: got {error.Code} ({error.Field})");
        Assert.Empty(Versions(result.Kernel));
    }

    [Fact]
    public void CL10_CL11_the_handler_accepts_the_limits_themselves()
    {
        var largest = new CompanyLogo(Logo1.Sha256, 262_144, "image/jpeg", 2_000, 2_000);
        var smallest = new CompanyLogo(Logo2.Sha256, 1, "image/png", 1, 1);

        Assert.Equal([largest, smallest], Versions(NewKernel(null, Set(largest), Set(smallest))));
    }

    // --- Properties ------------------------------------------------------------------------------------------------------------------

    private enum Who
    {
        Person,
        System,
        Agent,
        AgentForPerson,
        Plugin,
    }

    [Fact]
    public void Property_only_persons_and_the_system_change_the_logo_and_simulate_equals_commit_and_replay_rebuilds_it()
    {
        // [INVARIANT] Any sequence of commands by any actors: the record's versions are the changes the test's own model
        // makes from the persons' and the system's commands alone.
        var step = Gen.Select(Gen.Enum<Who>(), Gen.OneOf(new CompanyLogo?[] { null, Logo1, Logo2, LogoJ }), (who, logo) => (who, logo));
        step.Array[1, 12].Sample(
            steps =>
            {
                var kernel = NewKernel();
                var expected = new List<CompanyLogo?>();
                foreach (var (who, logo) in steps)
                {
                    var context = who switch
                    {
                        Who.Person => TestContexts.Default,
                        Who.System => As(ActorKind.System),
                        Who.Agent => As(ActorKind.Agent),
                        Who.AgentForPerson => As(ActorKind.Agent, forPerson: true),
                        _ => As(ActorKind.Plugin),
                    };
                    var plan = CommandPlan.Of(logo is null ? Clear() : Set(logo));
                    var allowed = who is Who.Person or Who.System;
                    if (allowed && !Equals(expected.LastOrDefault(), logo))
                    {
                        expected.Add(logo);
                    }

                    var before = Versions(kernel);
                    var simulated = kernel.Simulate(context, plan);
                    Assert.Equal(before, Versions(kernel));
                    var executed = kernel.Execute(context, plan);

                    Assert.Equal((allowed, allowed), (simulated.Succeeded, executed.Succeeded));
                    Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
                    Assert.Equal(expected, Versions(kernel));
                }

                ReplayAssert.RebuildsIdenticalState(kernel);
                Assert.Equal(expected.LastOrDefault(), Current(kernel.Replay()));
            },
            iter: 40,
            threads: 1);
    }
}
