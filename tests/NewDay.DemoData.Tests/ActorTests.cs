using System.Text.RegularExpressions;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>DD8 and the actor and provenance rules of docs/specs/demo-data.md 1.4–1.6, on the small run.</summary>
[Collection(SmallRunGroup.Name)]
public sealed partial class ActorTests(SmallRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    [Fact]
    public void The_in_process_actors_are_the_dev_seed_s_principals()
    {
        Assert.Equal(new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), DemoActors.Owner);
        Assert.Equal(new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person), DemoActors.Accountant);
        Assert.Equal(new Actor(DemoActors.AgentId.ToString("D"), ActorKind.Agent), DemoActors.Agent);
        Assert.DoesNotContain(DemoActors.AgentId, new[] { Guid.Empty, DevTenant.McpAgentId, DevTenant.AdminPersonId, DevTenant.AccountantPersonId, DevTenant.ServicePrincipalId });
    }

    [Fact]
    public void DD8_every_command_is_sent_by_the_actor_section_1_4_gives_it()
    {
        // [SCENARIO] DD8. The one command with two actors is project.invoice-time-and-expenses: the accountant sends only the
        // re-invoice of the credit memo story (posting date 16 Nov 2026, explicit entry ids).
        foreach (var (plan, command, name, json) in Run.Commands)
        {
            var role = ActorTable.RoleOf(name);
            Assert.True(role is not null, $"{name} (plan {plan.Key}) is not in the actor table of 1.4.");
            if (name == "project.invoice-time-and-expenses" && plan.Actor == DemoActorRole.Accountant)
            {
                Assert.Equal(new DateOnly(2026, 11, 16), json.Date("postingDate"));
                Assert.NotEmpty(json.Arr("entryIds"));
                continue;
            }

            Assert.True(role == plan.Actor, $"{name} (plan {plan.Key}) was sent as {plan.Actor}, the table says {role}.");
        }
    }

    [Fact]
    public void DD8_every_audit_record_carries_its_plan_s_actor_and_the_agent_acts_for_the_accountant()
    {
        var plans = Run.Plans.ToDictionary(p => p.Plan.PlanId);
        Assert.All(Run.Audit, a =>
        {
            var plan = plans[a.PlanId];
            Assert.Equal(ActorTable.ActorOf(plan.Actor), a.Actor);
            Assert.Equal(plan.Actor == DemoActorRole.Agent ? DemoActors.Accountant : null, a.OnBehalfOf);
        });
    }

    [Fact]
    public void DD8_at_least_three_quarters_of_the_records_are_the_agent_s_and_the_person_only_commands_are_persons()
    {
        var audit = Run.Audit;
        var agent = audit.Count(a => a.Actor == DemoActors.Agent);
        Assert.True(agent * 4 >= audit.Count * 3, $"{agent} of {audit.Count} records are by the agent.");

        var personOnly = audit.Where(a =>
            a.CommandName.StartsWith("journal.", StringComparison.Ordinal)
            || a.CommandName.StartsWith("vat.", StringComparison.Ordinal)
            || a.CommandName.StartsWith("period.", StringComparison.Ordinal)
            || a.CommandName == "bank-account.create"
            || a.CommandName.EndsWith(".accept-vat-treatment", StringComparison.Ordinal)).ToArray();
        Assert.Contains(personOnly, a => a.CommandName == "journal.post");
        Assert.Contains(personOnly, a => a.CommandName == "vat.file-return");
        Assert.Contains(personOnly, a => a.CommandName == "period.close");
        Assert.Contains(personOnly, a => a.CommandName == "bank-account.create");
        Assert.All(personOnly, a => Assert.Equal(ActorKind.Person, a.Actor.Kind));
    }

    [Fact]
    public void The_accountant_is_given_the_Accountant_role_for_every_company_right_after_company_create()
    {
        // 1.4, access to the new company: companies null keeps the accountant's access to Demo OÜ.
        var assign = Run.Commands.Where(c => c.Name == "identity.assign-role").ToArray();
        if (assign.Length > 0)
        {
            var (plan, _, _, json) = Assert.Single(assign);
            Assert.Equal(DemoActorRole.Owner, plan.Actor);
            Assert.Equal(DemoStage.Setup, plan.Stage);
            Assert.False(json.Has("companies"), "The role is granted for a list of companies, which would remove Demo OÜ.");
            Assert.Equal(1, Run.Plans.ToList().IndexOf(plan));
        }
    }

    [Fact]
    public void Vendor_bank_accounts_go_through_four_eyes_in_setup()
    {
        // 1.4: the agent requests, the accountant sets the callback phone and records the callback, the owner confirms.
        var steps = Run.Commands.Where(c => c.Name is "vendor.request-bank-account-change" or "vendor.set-callback-phone" or "vendor.record-bank-account-callback" or "vendor.confirm-bank-account-change").ToArray();
        var byVendor = steps.GroupBy(s => s.Json.Id("vendorId")).ToArray();
        Assert.Equal(Run.CommandsNamed("vendor.create").Count, byVendor.Length);
        Assert.All(Run.CommandsNamed("vendor.create"), v => Assert.Empty(v.Arr("bankAccounts")));
        foreach (var vendor in byVendor)
        {
            Assert.Equal(
                ["vendor.request-bank-account-change", "vendor.set-callback-phone", "vendor.record-bank-account-callback", "vendor.confirm-bank-account-change"],
                vendor.Select(s => s.Name).ToArray());
            Assert.Equal([DemoActorRole.Agent, DemoActorRole.Accountant, DemoActorRole.Accountant, DemoActorRole.Owner], vendor.Select(s => s.Plan.Actor).ToArray());
        }
    }

    [Fact]
    public void Every_plan_carries_a_reason_that_reads_like_work_and_one_vouched_demo_source()
    {
        // 1.6: a reason of at most 300 characters from templates; one source of kind demo, id {scenario}@{version}/{activity}.
        Assert.All(Run.Plans, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Provenance.Reason));
            Assert.True(p.Provenance.Reason!.Length <= 300, $"Plan {p.Key}'s reason is {p.Provenance.Reason.Length} characters.");
            Assert.DoesNotContain("{", p.Provenance.Reason, StringComparison.Ordinal);
            var source = Assert.Single(p.Provenance.Sources);
            Assert.Equal("demo", source.Kind);
            Assert.Matches(SourceId(), source.Id);
            Assert.True(source.Id.Length <= 200);
            Assert.True(p.Provenance.Vouched, $"Plan {p.Key}'s source is not vouched.");
            Assert.Equal(Demo.Canonical(p.Provenance), Demo.Canonical(p.Context?.Provenance));
        });

        // Reasons come from templates per activity, so the run has many different ones.
        Assert.True(Run.Plans.Select(p => p.Provenance.Reason).Distinct().Count() >= 20);
        Assert.Contains(Run.Plans, p => p.Provenance.Sources[0].Id == "projects-company@2/bank");
    }

    [Fact]
    public void The_audit_trail_holds_the_plan_s_provenance()
    {
        var plans = Run.Plans.ToDictionary(p => p.Plan.PlanId);
        Assert.All(Run.Audit, a => Assert.Equal(plans[a.PlanId].Provenance.Sources, a.Provenance.Sources));
    }

    [GeneratedRegex(@"^projects-company@2/[a-z0-9-]+(\?manifest&.+)?$")]
    private static partial Regex SourceId();
}
