using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;
using static NewDay.Modules.Sales.Tests.VatFromItemTests;
using static NewDay.Modules.Sales.Tests.VatTreatmentPersonOnlyTests;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-treatment-person-only.md</c>, invariants, customers: whatever people, agents, plugins and the
/// system run in whatever order, the treatment in effect changes only by a person's command (an acceptance taking
/// exactly the pending proposal), the proposal changes only by create, propose, accept and reject, every step's
/// simulation agrees with its execution and changes nothing, and posting never uses a proposal.
/// </summary>
public sealed class VatTreatmentPersonOnlyPropertyTests
{
    private static readonly StreamId N = SalesStreams.Customer(Company, CustomerN);

    private static readonly string[] ActorNames = ["person", "agent-for-user", "plugin", "system"];

    private static readonly PartyVatTreatment?[] Treatments = [PartyVatTreatment.Domestic, PartyVatTreatment.Eu, PartyVatTreatment.NonEu];

    /// <summary>A command and the actor running it; an accept of version -1 is replaced by an accept of the current version.</summary>
    private sealed record Step(string Actor, Command Command);

    private static readonly Gen<Step> Steps = Gen.Select(
        Gen.OneOf(ActorNames),
        Gen.Int[0, 7],
        Gen.OneOf(Treatments),
        Gen.Int[1, 10],
        (actor, kind, treatment, version) => new Step(actor, kind switch
        {
            0 => new UpdateCustomer(Guid.NewGuid(), CustomerN, VatTreatment: treatment),
            1 => new UpdateCustomer(Guid.NewGuid(), CustomerN, Name: FormattableString.Invariant($"Nordic {version}"), VatTreatment: treatment),
            2 => new UpdateCustomer(Guid.NewGuid(), CustomerN, Name: FormattableString.Invariant($"Nordic {version}")),
            3 => new RestoreCustomerVersion(Guid.NewGuid(), CustomerN, version),
            4 => new ProposeCustomerVatTreatment(Guid.NewGuid(), CustomerN, treatment),
            5 => new AcceptCustomerVatTreatment(Guid.NewGuid(), CustomerN, -1),
            6 => new AcceptCustomerVatTreatment(Guid.NewGuid(), CustomerN, version),
            _ => new RejectCustomerVatTreatment(Guid.NewGuid(), CustomerN),
        }));

    private static readonly Gen<(string Actor, PartyVatTreatment? Treatment, Step[] Steps)> Sequences = Gen.Select(
        Gen.OneOf(ActorNames),
        Gen.OneOf(Treatments),
        Steps.Array[1, 16],
        (actor, treatment, steps) => (actor, treatment, steps));

    private static readonly Type[] ChangesTreatment = [typeof(CreateCustomer), typeof(UpdateCustomer), typeof(RestoreCustomerVersion), typeof(AcceptCustomerVatTreatment)];

    private static readonly Type[] ChangesProposal = [typeof(CreateCustomer), typeof(ProposeCustomerVatTreatment), typeof(AcceptCustomerVatTreatment), typeof(RejectCustomerVatTreatment)];

    [Fact]
    public void Only_a_person_changes_a_customers_treatment_in_effect_and_simulate_equals_commit_at_every_step()
    {
        Sequences.Sample(
            sequence =>
            {
                var kernel = NewKernel(null);
                var byCommand = new Dictionary<Guid, (CommandContext Context, Command Command)>();

                var create = NewCustomerN(sequence.Treatment);
                byCommand[create.CommandId] = (Actor(sequence.Actor), create);
                _ = SimulateThenExecute(kernel, Actor(sequence.Actor), create);

                foreach (var step in sequence.Steps)
                {
                    var command = step.Command is AcceptCustomerVatTreatment { ExpectedVersion: -1 } accept
                        ? accept with { ExpectedVersion = kernel.State<CustomerState>(N)?.Version ?? 1 }
                        : step.Command;
                    byCommand[command.CommandId] = (Actor(step.Actor), command);
                    _ = SimulateThenExecute(kernel, Actor(step.Actor), command);
                }

                var versions = kernel.RecordVersions.Where(v => v.Record == N).OrderBy(v => v.Version).ToArray();
                CustomerState? before = null;
                foreach (var version in versions)
                {
                    var after = Assert.IsType<CustomerState>(version.State);
                    var (context, command) = byCommand[version.CommandId];
                    if (before?.VatTreatment != after.VatTreatment)
                    {
                        Assert.Equal(ActorKind.Person, context.Actor.Kind);
                        Assert.Contains(command.GetType(), ChangesTreatment);
                        if (command is AcceptCustomerVatTreatment)
                        {
                            Assert.Equal(before?.PendingVatTreatment, after.VatTreatment);
                            Assert.Null(after.PendingVatTreatment);
                        }
                    }

                    if (before?.PendingVatTreatment != after.PendingVatTreatment)
                    {
                        Assert.Contains(command.GetType(), ChangesProposal);
                    }

                    before = after;
                }

                // A proposal is never used: a line without a category is defaulted from the treatment in effect only.
                var current = kernel.State<CustomerState>(N);
                if (current is null)
                {
                    return;
                }

                var invoice = new PostSalesInvoice(Guid.NewGuid(), CustomerN, Nov5, [Defaulted(1m, 100.00m)]);
                var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(invoice));
                if (current.VatTreatment is null)
                {
                    Assert.Contains(result.Errors, e => e.Code == SalesErrors.CustomerVatTreatmentRequired && e.Field == "lines[0].taxCategory");
                    Assert.False(result.Committed);
                }
                else
                {
                    Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
                    var line = Assert.Single(Assert.Single(result.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).Lines);
                    Assert.Equal(current.VatTreatment, line.TaxDefault?.Treatment);
                }
            },
            iter: 60,
            threads: 1);
    }

    [Fact]
    public void A_customer_created_by_anything_but_a_person_never_has_a_treatment_until_a_person_acts()
    {
        // Decision 4 as a property: with only agents, plugins and the system acting, the customer never gets a treatment.
        var nonPersons = Gen.OneOf("agent-for-user", "plugin", "system");
        Gen.Select(nonPersons, Gen.OneOf(Treatments), Steps.Array[1, 12], (actor, treatment, steps) => (Actor: actor, Treatment: treatment, Steps: steps)).Sample(
            sequence =>
            {
                var (actor, treatment, steps) = sequence;
                var kernel = NewKernel(null);
                _ = SimulateThenExecute(kernel, Actor(actor), NewCustomerN(treatment));
                foreach (var step in steps)
                {
                    var command = step.Command is AcceptCustomerVatTreatment { ExpectedVersion: -1 } accept
                        ? accept with { ExpectedVersion = kernel.State<CustomerState>(N)?.Version ?? 1 }
                        : step.Command;
                    _ = SimulateThenExecute(kernel, Actor(step.Actor == "person" ? actor : step.Actor), command);
                }

                Assert.All(
                    kernel.RecordVersions.Where(v => v.Record == N),
                    v => Assert.Null(Assert.IsType<CustomerState>(v.State).VatTreatment));
            },
            iter: 40,
            threads: 1);
    }
}
