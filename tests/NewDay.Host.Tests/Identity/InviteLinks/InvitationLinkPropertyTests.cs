using CsCheck;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Host.Tests.Identity.IdentityGivens;

namespace NewDay.Host.Tests.Identity.InviteLinks;

/// <summary>
/// docs/specs/platform-hooks-invites.md Q14 (#264), property: random sequences of invitations, links (a fresh key each
/// time), cancellations and acceptances (through the latest link, an older one, a key never issued, or by verified
/// email), checked step by step against a small model. A key lets someone in only when it is the latest one issued
/// for a pending invitation that has not expired on the day; nothing is accepted twice; simulate and execute agree;
/// replaying the kernel gives the same invitations. No database.
/// </summary>
public sealed class InvitationLinkPropertyTests
{
    private static readonly Guid[] Invitations = [.. Enumerable.Range(1, 4).Select(i => new Guid($"00000000-0000-4000-8000-0000000001e{i}"))];

    /// <summary>One invitation per email, so a re-invite is always <c>invitation-exists</c> and never supersedes.</summary>
    private static string EmailOf(int invitation) => $"p{invitation}@x.test";

    private static readonly DateOnly Late = Nov13.AddDays(1);

    private enum Kind
    {
        Invite,
        Link,
        Cancel,
        AcceptLatest,
        AcceptOlder,
        AcceptNeverIssued,
        AcceptByEmail,
    }

    /// <summary>An operation: what, on which invitation, and a flag (invite: expires before Nov10; link and accept: on the day after the expiry).</summary>
    private sealed record Op(Kind Kind, int Invitation, bool Flag);

    private static readonly Gen<Op> OpGen = Gen.Select(
        Gen.Int[0, 6].Select(k => (Kind)k),
        Gen.Int[0, Invitations.Length - 1],
        Gen.Int[0, 4].Select(n => n == 0),
        (kind, invitation, flag) => new Op(kind, invitation, flag));

    private sealed class Model
    {
        public sealed class Invitation(DateOnly expiresOn)
        {
            public DateOnly ExpiresOn { get; } = expiresOn;

            public InvitationStatus Status { get; set; } = InvitationStatus.Pending;

            public List<string> Keys { get; } = [];

            public string? Latest => Keys.Count == 0 ? null : Keys[^1];
        }

        public Dictionary<int, Invitation> Invitations { get; } = [];
    }

    [Fact]
    public void Q14_only_the_latest_link_of_a_live_invitation_lets_someone_in_and_only_once()
    {
        OpGen.Array[1, 30].Sample(
            ops =>
            {
                var kernel = new InMemoryKernel(new IdentityModule());
                foreach (var setup in RolesAndSets())
                {
                    Check(kernel.Execute(Tenant, CommandPlan.Of(setup)).Succeeded, "setup must commit");
                }

                var model = new Model();
                var nextKey = 10;
                var nextPerson = 1;
                foreach (var op in ops)
                {
                    model.Invitations.TryGetValue(op.Invitation, out var invitation);
                    var day = op.Flag ? Late : Nov10;
                    Command command;
                    bool accepted;
                    switch (op.Kind)
                    {
                        case Kind.Invite:
                            command = new InvitePerson(NewId(), Invitations[op.Invitation], EmailOf(op.Invitation), op.Flag ? Nov10.AddDays(-1) : Nov13, []);
                            accepted = invitation is null;
                            if (accepted)
                            {
                                model.Invitations[op.Invitation] = new Model.Invitation(op.Flag ? Nov10.AddDays(-1) : Nov13);
                            }

                            break;

                        case Kind.Link:
                            var key = LinkKeys.Key(nextKey++ % 250);
                            command = new IssueInvitationLink(NewId(), Invitations[op.Invitation], LinkKeyHash(key), day);
                            accepted = invitation is { Status: InvitationStatus.Pending } && day <= invitation.ExpiresOn;
                            if (accepted)
                            {
                                invitation!.Keys.Add(key);
                            }

                            break;

                        case Kind.Cancel:
                            command = new CancelInvitation(NewId(), Invitations[op.Invitation]);
                            accepted = invitation is { Status: InvitationStatus.Pending };
                            if (accepted)
                            {
                                invitation!.Status = InvitationStatus.Cancelled;
                            }

                            break;

                        default:
                            var person = new Guid($"00000000-0000-4000-8000-{nextPerson:D12}");
                            var identity = new LinkedIdentity(EntraIssuer, "oid-" + nextPerson++);
                            string? presented = op.Kind switch
                            {
                                Kind.AcceptLatest => invitation?.Latest,
                                Kind.AcceptOlder => invitation is { Keys.Count: > 1 } ? invitation.Keys[0] : null,
                                Kind.AcceptNeverIssued => LinkKeys.Key(251 + (op.Invitation % 4)),
                                _ => null,
                            };
                            if (op.Kind != Kind.AcceptByEmail && presented is null)
                            {
                                continue;
                            }

                            command = op.Kind == Kind.AcceptByEmail
                                ? new AcceptInvitation(NewId(), Invitations[op.Invitation], person, identity.Issuer, identity.Subject, EmailOf(op.Invitation), true, day, "By email")
                                : new AcceptInvitation(NewId(), Invitations[op.Invitation], person, identity.Issuer, identity.Subject, "someone@else.test", false, day, "By link", presented);
                            var live = invitation is { Status: InvitationStatus.Pending } && day <= invitation.ExpiresOn;
                            accepted = live && (op.Kind == Kind.AcceptByEmail || presented == invitation!.Latest);
                            if (accepted)
                            {
                                invitation!.Status = InvitationStatus.Accepted;
                            }

                            break;
                    }

                    var plan = CommandPlan.Of(command);
                    var simulated = kernel.Simulate(Tenant, plan);
                    var executed = kernel.Execute(Tenant, plan);
                    Check(simulated.Succeeded == executed.Succeeded, $"simulate and execute disagree on {Describe(op, command)}");
                    Check(KernelJson.Canonical(simulated.Records) == KernelJson.Canonical(executed.Records), $"simulate and execute save different records on {Describe(op, command)}");
                    Check(executed.Succeeded == accepted, $"{Describe(op, command)} must be {(accepted ? "accepted" : "refused")}; got {KernelJson.Canonical(executed.Errors)}");
                    AssertMatches(model, kernel, Describe(op, command));
                }

                AssertMatches(model, kernel.Replay(), "replay");
            },
            iter: 200);
    }

    private static void AssertMatches(Model model, InMemoryKernel kernel, string after)
    {
        for (var i = 0; i < Invitations.Length; i++)
        {
            var state = kernel.State<InvitationState>(IdentityStreams.Invitation(Invitations[i]));
            if (!model.Invitations.TryGetValue(i, out var expected))
            {
                Check(state is null, $"invitation {i} must not exist after {after}");
                continue;
            }

            Check(state is not null, $"invitation {i} must exist after {after}");
            Check(state!.Status == expected.Status, $"invitation {i} must be {expected.Status}, is {state.Status}, after {after}");
            var hash = expected.Latest is null ? null : LinkKeyHash(expected.Latest);
            Check(state.LinkKeyHash == hash, $"invitation {i} must hold the hash of its latest key after {after}");
        }
    }

    private static string Describe(Op op, Command command) => $"{op} → {command.GetType().Name} {KernelJson.Canonical(command)}";

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new ScenarioFailedException(message);
        }
    }
}
