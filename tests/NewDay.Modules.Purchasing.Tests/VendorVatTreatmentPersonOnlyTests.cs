using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-treatment-person-only.md</c> T67 (#273, #194 item 60 option b), vendors: the VAT treatment a
/// vendor has in effect changes only by a signed-in person. A vendor created from an inbound e-invoice by an agent
/// gets the stated treatment only as a proposal (beside its bank accounts, which are pending too); an agent's update or
/// restore that would change it is refused naming <c>vendor.propose-vat-treatment</c>; only a person accepts. Every
/// command is simulated first and must agree with its execution (design rule 3).
/// </summary>
public sealed class VendorVatTreatmentPersonOnlyTests
{
    private const string PersonRequired = "person-required";

    private static readonly StreamId V = PurchaseStreams.Vendor(Company, VendorV);

    private static readonly StreamId W = PurchaseStreams.Vendor(Company, VendorW);

    public static readonly TheoryData<string> NonPersons = new("agent", "agent-for-user", "plugin", "system");

    private static readonly VendorBankAccount A = new(IbanA);

    private static CommandContext Actor(string name) => name switch
    {
        "person" => TestContexts.Default,
        "agent" => As(ActorKind.Agent),
        "agent-for-user" => TestContexts.AgentForUser,
        "plugin" => As(ActorKind.Plugin),
        "system" => As(ActorKind.System),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown actor."),
    };

    /// <summary>Vendor V as <see cref="NewVendor"/> creates it, at this version, treatment, proposal and bank accounts.</summary>
    private static VendorState StateV(long version, PartyVatTreatment? treatment, PartyVatTreatment? pending, IReadOnlyList<VendorBankAccount>? inEffect = null, IReadOnlyList<VendorBankAccount>? pendingAccounts = null, string name = VendorVName) =>
        new(VendorV, name, EstonianPostingGroups.Domestic, 14, VendorVReg, VendorVVat, VendorVAddress, inEffect ?? [], pendingAccounts, version, treatment, pending, Number: "V-0001"); // Number: spec slice-4/parties P1 (#248)

    private static VendorState? StateOf(InMemoryKernel kernel, StreamId stream) => kernel.State<VendorState>(stream);

    private static void AssertState(VendorState expected, InMemoryKernel kernel) => Assert.Equal(Json(expected), Json(StateOf(kernel, V)));

    private static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Count,
        Journal = kernel.Journal.Count,
        Versions = kernel.RecordVersions.Count,
        Audit = kernel.Audit.Count,
        States = kernel.Streams().Where(s => s.Key.Category == PurchaseStreams.VendorCategory).OrderBy(s => s.Key.Key, StringComparer.Ordinal).Select(s => s.Value.State).ToArray(),
    });

    private static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events,
        journal = s.JournalEntries,
        numbers = s.Numbers,
        records = s.Records,
        errors = s.Errors,
    }).ToArray());

    private static ExecutionResult SimulateThenExecute(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(context, plan);
        Assert.Equal(before, Snapshot(kernel));
        var executed = kernel.Execute(context, plan);
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    private static ExecutionResult Ok(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var result = SimulateThenExecute(kernel, context, commands);
        Assert.True(result.Committed && result.Succeeded, $"Must commit, but got {Json(result.Errors)}");
        return result;
    }

    private static TypedError Refused(InMemoryKernel kernel, CommandContext context, string code, params Command[] commands)
    {
        var before = Snapshot(kernel);
        var result = SimulateThenExecute(kernel, context, commands);
        Assert.False(result.Committed, $"Expected {code}, but the plan committed.");
        Assert.Equal(before, Snapshot(kernel));
        return Assert.Single(result.Errors, e => e.Code == code);
    }

    private static PurchaseLine Defaulted(decimal quantity, decimal unitPrice, string account, string productGroup) =>
        new("Item", quantity, unitPrice, account, TaxCategory: null, ProductGroup: productGroup);

    private static PostPurchaseInvoice InvoiceOf(Guid vendor, string vendorInvoiceNo, params PurchaseLine[] lines) => new(Id(), vendor, vendorInvoiceNo, Nov3, Nov5, lines);

    private static PurchaseInvoicePosted Posted(ExecutionResult result) => Assert.Single(result.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>());

    private static ProposeVendorVatTreatment Propose(Guid vendor, PartyVatTreatment? treatment, long? expectedVersion = null) => new(Id(), vendor, treatment, expectedVersion);

    private static AcceptVendorVatTreatment Accept(Guid vendor, long expectedVersion) => new(Id(), vendor, expectedVersion);

    private static RejectVendorVatTreatment Reject(Guid vendor, long? expectedVersion = null) => new(Id(), vendor, expectedVersion);

    // --- T50, T51: a person's create takes effect, anyone else's is a proposal -----------------------------------

    [Fact]
    public void T50_a_vendor_created_by_a_person_has_the_treatment_in_effect_and_nothing_pending()
    {
        var kernel = NewKernel(null);

        Ok(kernel, TestContexts.Default, NewVendor());

        AssertState(StateV(1, PartyVatTreatment.Domestic, null), kernel);
    }

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void T51_a_vendor_created_from_an_e_invoice_by_anything_but_a_person_has_its_treatment_and_bank_account_only_pending(string actor)
    {
        // [SCENARIO] T51/T67 with purchases P11: the e-invoice intake creates the vendor; neither the IBAN nor the VAT
        // treatment it read takes effect by itself.
        // Approved-test change (#32, policy-engine decision 7 a): an agent or plugin creating a vendor WITH an IBAN and no
        // vouched provenance now waits for approval, so V is created without bank accounts here; the treatment proposal
        // is what this test is about. The IBAN part is checked below: still pending for the system (P11), waiting for a
        // person for an agent or a plugin.
        var kernel = NewKernel(null);

        Ok(kernel, Actor(actor), NewVendor());
        Ok(kernel, Actor(actor), NewVendorW());

        AssertState(StateV(1, null, PartyVatTreatment.Domestic), kernel);
        var w = StateOf(kernel, W)!;
        Assert.Equal(((PartyVatTreatment?)null, (PartyVatTreatment?)PartyVatTreatment.Eu), (w.VatTreatment, w.PendingVatTreatment));

        var withIban = NewVendor(vendorId: Guid.NewGuid(), bankAccounts: [A]);
        var created = kernel.Execute(Actor(actor), CommandPlan.Of(withIban));
        if (actor == "system")
        {
            Assert.True(created.Committed, KernelJson.Canonical(created.Errors));
            Assert.Equal([A], StateOf(kernel, PurchaseStreams.Vendor(Company, withIban.VendorId))!.PendingBankAccounts);
        }
        else
        {
            Assert.False(created.Committed);
            Assert.Equal(AutonomyLevel.ApprovalRequired, created.Policy?.Level);
            Assert.Null(StateOf(kernel, PurchaseStreams.Vendor(Company, withIban.VendorId)));
        }
    }

    [Fact]
    public void T51_until_a_person_accepts_a_purchase_line_without_a_category_is_refused_and_one_naming_it_posts()
    {
        var kernel = NewKernel(null);
        Ok(kernel, TestContexts.AgentForUser, NewVendor());

        var error = Refused(kernel, TestContexts.AgentForUser, PurchaseErrors.VendorVatTreatmentRequired,
            InvoiceOf(VendorV, "A-1001", Defaulted(2m, 150.00m, EstonianAccounts.Purchases, EstonianPostingGroups.Goods)));
        Assert.Equal(("lines[0].taxCategory", "vat-treatment-required", "vendor.accept-vat-treatment"), (error.Field, error.Rule, error.Suggestion?.Command));

        var named = Posted(Ok(kernel, TestContexts.AgentForUser, P21Invoice()));
        Assert.Equal(("PI-1", 81.60m), (named.No, named.Tax));
    }

    // --- T53, T55: changes by anything but a person ---------------------------------------------------------------

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void T53_an_update_that_changes_the_vendors_treatment_by_anything_but_a_person_is_refused_suggesting_the_proposal(string actor)
    {
        var kernel = NewKernel(null, NewVendor());

        var error = Refused(kernel, Actor(actor), PurchaseErrors.VendorVatTreatmentNeedsPerson,
            new UpdateVendor(Id(), VendorV, Name: "Kontoritarbed AS", VatTreatment: PartyVatTreatment.NonEu));

        Assert.Equal(("vatTreatment", PersonRequired, "vendor.propose-vat-treatment"), (error.Field, error.Rule, error.Suggestion?.Command));
        AssertState(StateV(1, PartyVatTreatment.Domestic, null), kernel);
    }

    [Fact]
    public void T54_an_agents_vendor_update_that_keeps_the_treatment_is_accepted()
    {
        var kernel = NewKernel(null, NewVendor());

        Ok(kernel, TestContexts.AgentForUser, new UpdateVendor(Id(), VendorV, Name: "Kontoritarbed AS", VatTreatment: PartyVatTreatment.Domestic));

        AssertState(StateV(2, PartyVatTreatment.Domestic, null, name: "Kontoritarbed AS"), kernel);
    }

    [Fact]
    public void T55_an_agents_vendor_restore_that_would_bring_back_another_treatment_is_refused_on_the_version()
    {
        var kernel = NewKernel(null, NewVendor(), new UpdateVendor(Id(), VendorV, VatTreatment: PartyVatTreatment.NonEu));

        var error = Refused(kernel, TestContexts.AgentForUser, PurchaseErrors.VendorVatTreatmentNeedsPerson, new RestoreVendorVersion(Id(), VendorV, 1));

        Assert.Equal(("version", PersonRequired, "vendor.propose-vat-treatment"), (error.Field, error.Rule, error.Suggestion?.Command));
        AssertState(StateV(2, PartyVatTreatment.NonEu, null), kernel);
        Ok(kernel, TestContexts.Default, new RestoreVendorVersion(Id(), VendorV, 1));
        AssertState(StateV(3, PartyVatTreatment.Domestic, null), kernel);
    }

    // --- T57-T63: propose, accept, reject ------------------------------------------------------------------------

    [Fact]
    public void T57_T58_a_proposal_is_never_used_and_a_persons_acceptance_puts_it_in_effect()
    {
        var kernel = NewKernel(null, NewVendor());

        Ok(kernel, TestContexts.AgentForUser, Propose(VendorV, PartyVatTreatment.NonEu));
        AssertState(StateV(2, PartyVatTreatment.Domestic, PartyVatTreatment.NonEu), kernel);
        var domestic = Assert.Single(Posted(Ok(kernel, TestContexts.Default, InvoiceOf(VendorV, "S-1", Defaulted(1m, 200.00m, OtherExpenses, EstonianPostingGroups.Services)))).Lines);
        Assert.Equal((EstonianTaxCategories.Standard, (PartyVatTreatment?)PartyVatTreatment.Domestic), (domestic.TaxCategory, domestic.TaxDefault?.Treatment));

        Ok(kernel, TestContexts.Default, Accept(VendorV, 2));
        AssertState(StateV(3, PartyVatTreatment.NonEu, null), kernel);
        var reverseCharged = Assert.Single(Posted(Ok(kernel, TestContexts.Default, InvoiceOf(VendorV, "S-2", Defaulted(1m, 200.00m, OtherExpenses, EstonianPostingGroups.Services)))).Lines);
        Assert.Equal((EstonianTaxCategories.ReverseChargePurchase, (PartyVatTreatment?)PartyVatTreatment.NonEu, 48.00m), (reverseCharged.TaxCategory, reverseCharged.TaxDefault?.Treatment, reverseCharged.SelfAssessedTax));
    }

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void T59_a_vendor_acceptance_by_anything_but_a_person_is_refused_and_saves_nothing(string actor)
    {
        var kernel = NewKernel(null, NewVendor());
        Ok(kernel, TestContexts.AgentForUser, Propose(VendorV, PartyVatTreatment.NonEu));

        var error = Refused(kernel, Actor(actor), PurchaseErrors.VendorVatTreatmentNeedsPerson, Accept(VendorV, 2));

        Assert.Equal(((string?)null, PersonRequired), (error.Field, error.Rule));
        AssertState(StateV(2, PartyVatTreatment.Domestic, PartyVatTreatment.NonEu), kernel);
    }

    [Fact]
    public void T60_T61_T62_no_pending_a_stale_version_and_anyone_rejecting()
    {
        var kernel = NewKernel(null, NewVendor());
        Assert.Equal("vendorId", Refused(kernel, TestContexts.Default, PurchaseErrors.VendorNoPendingVatTreatment, Accept(VendorV, 1)).Field);
        Assert.Equal("vendorId", Refused(kernel, TestContexts.Default, PurchaseErrors.VendorNoPendingVatTreatment, Reject(VendorV)).Field);

        Ok(kernel, TestContexts.AgentForUser, Propose(VendorV, PartyVatTreatment.NonEu)); // v2
        Ok(kernel, TestContexts.AgentForUser, Reject(VendorV));                            // v3: an agent may reject
        AssertState(StateV(3, PartyVatTreatment.Domestic, null), kernel);
        Ok(kernel, TestContexts.AgentForUser, Propose(VendorV, PartyVatTreatment.NonEu)); // v4

        Assert.Equal("expectedVersion", Refused(kernel, TestContexts.Default, PurchaseErrors.VendorVersionConflict, Accept(VendorV, 2)).Field);
        var pending = Refused(kernel, TestContexts.AgentForUser, PurchaseErrors.VendorVatTreatmentProposalPending, Propose(VendorV, PartyVatTreatment.Domestic));
        Assert.Equal(("vendorId", "vendor.reject-vat-treatment"), (pending.Field, pending.Suggestion?.Command));
        AssertState(StateV(4, PartyVatTreatment.Domestic, PartyVatTreatment.NonEu), kernel);
    }

    [Fact]
    public void T64_T65_a_vendor_proposal_is_validated_and_eu_needs_a_foreign_vat_number()
    {
        var kernel = NewKernel(null, NewVendor(), NewVendorW());

        Assert.Equal("vatTreatment", Refused(kernel, TestContexts.AgentForUser, PurchaseErrors.VendorVatTreatmentRequired, Propose(VendorV, null)).Field);
        Assert.Equal("vatTreatment", Refused(kernel, TestContexts.AgentForUser, EstonianPartyVatNumbers.EuPartyEstonianVatNumber, Propose(VendorV, PartyVatTreatment.Eu)).Field);
        Assert.Equal("vendorId", Refused(kernel, TestContexts.AgentForUser, PurchaseErrors.VendorNotFound, Propose(Id(), PartyVatTreatment.NonEu)).Field);

        // A person makes W non-eu; an agent proposes eu back; a person then clears the VAT number (non-eu needs none):
        // accepting eu is refused, because the acceptance checks again.
        Ok(kernel, TestContexts.Default, new UpdateVendor(Id(), VendorW, VatTreatment: PartyVatTreatment.NonEu)); // v2
        Ok(kernel, TestContexts.AgentForUser, Propose(VendorW, PartyVatTreatment.Eu));                          // v3
        Ok(kernel, TestContexts.Default, new UpdateVendor(Id(), VendorW, VatNumber: Optional.Clear<string?>())); // v4: non-eu needs none

        var error = Refused(kernel, TestContexts.Default, PurchaseErrors.VendorVatNumberRequired, Accept(VendorW, 4));
        Assert.Null(error.Field);
        Assert.Equal(PartyVatTreatment.NonEu, StateOf(kernel, W)!.VatTreatment);
    }

    [Fact]
    public void T67_no_treatment_command_touches_the_vendors_bank_accounts()
    {
        // [SCENARIO] T67: the proposal, acceptance and rejection change only the treatment and the proposal.
        var kernel = NewKernel(null, NewVendor(bankAccounts: [A]));
        var confirmed = FourEyes.Confirm(kernel, 1); // v2: A in effect, the #215 way (callback phone, callback, a second person)
        Assert.True(confirmed.Committed && confirmed.Succeeded, Json(confirmed.Errors));
        Ok(kernel, TestContexts.AgentForUser, new RequestVendorBankAccountChange(Id(), VendorV, [new VendorBankAccount(IbanB)])); // v3: B pending

        Ok(kernel, TestContexts.AgentForUser, Propose(VendorV, PartyVatTreatment.NonEu)); // v4
        Ok(kernel, TestContexts.Default, Accept(VendorV, 4));                             // v5
        Ok(kernel, TestContexts.AgentForUser, Propose(VendorV, PartyVatTreatment.Domestic)); // v6
        Ok(kernel, TestContexts.Default, Reject(VendorV));                                    // v7

        AssertState(StateV(7, PartyVatTreatment.NonEu, null, inEffect: [A], pendingAccounts: [new VendorBankAccount(IbanB)]), kernel);
    }

    [Fact]
    public void T68_retrying_a_vendor_acceptance_returns_its_result_instead_of_refusing_with_nothing_pending()
    {
        var kernel = NewKernel(null);
        Ok(kernel, TestContexts.AgentForUser, NewVendor());
        var accept = Accept(VendorV, 1);
        var first = Ok(kernel, TestContexts.Default, accept);
        var before = Snapshot(kernel);

        foreach (var retry in new[] { kernel.Execute(TestContexts.Default, CommandPlan.Of(accept)), kernel.Execute(TestContexts.Default, new CommandPlan(Guid.NewGuid(), [accept])) })
        {
            Assert.True(retry.Committed && retry.Succeeded && retry.Duplicate, Json(retry.Errors));
            Assert.Equal(Json(first.Records), Json(retry.Records));
        }

        Assert.Equal(before, Snapshot(kernel));
        AssertState(StateV(2, PartyVatTreatment.Domestic, null), kernel);
    }

    // --- invariant -----------------------------------------------------------------------------------------------

    private static readonly string[] ActorNames = ["person", "agent-for-user", "plugin", "system"];

    private static readonly PartyVatTreatment?[] Treatments = [PartyVatTreatment.Domestic, PartyVatTreatment.Eu, PartyVatTreatment.NonEu];

    private sealed record Step(string Actor, Command Command);

    private static readonly Gen<Step> Steps = Gen.Select(
        Gen.OneOf(ActorNames),
        Gen.Int[0, 7],
        Gen.OneOf(Treatments),
        Gen.Int[1, 10],
        (actor, kind, treatment, version) => new Step(actor, kind switch
        {
            0 => new UpdateVendor(Guid.NewGuid(), VendorW, VatTreatment: treatment),
            1 => new UpdateVendor(Guid.NewGuid(), VendorW, Name: FormattableString.Invariant($"Cloudware {version}"), VatTreatment: treatment),
            2 => new UpdateVendor(Guid.NewGuid(), VendorW, Name: FormattableString.Invariant($"Cloudware {version}")),
            3 => new RestoreVendorVersion(Guid.NewGuid(), VendorW, version),
            4 => new ProposeVendorVatTreatment(Guid.NewGuid(), VendorW, treatment),
            5 => new AcceptVendorVatTreatment(Guid.NewGuid(), VendorW, -1),
            6 => new AcceptVendorVatTreatment(Guid.NewGuid(), VendorW, version),
            _ => new RejectVendorVatTreatment(Guid.NewGuid(), VendorW),
        }));

    [Fact]
    public void Only_a_person_changes_a_vendors_treatment_in_effect_and_simulate_equals_commit_at_every_step()
    {
        // Invariant of the spec, vendors: every saved version whose treatment in effect differs from the version before
        // was saved by a person's create, update, restore or accept; an accept takes exactly the pending proposal.
        Gen.Select(Gen.OneOf(ActorNames), Steps.Array[1, 16], (actor, steps) => (Actor: actor, Steps: steps)).Sample(
            sequence =>
            {
                var kernel = NewKernel(null);
                var byCommand = new Dictionary<Guid, (CommandContext Context, Command Command)>();
                var create = NewVendorW();
                byCommand[create.CommandId] = (Actor(sequence.Actor), create);
                _ = SimulateThenExecute(kernel, Actor(sequence.Actor), create);
                foreach (var step in sequence.Steps)
                {
                    var command = step.Command is AcceptVendorVatTreatment { ExpectedVersion: -1 } accept
                        ? accept with { ExpectedVersion = StateOf(kernel, W)?.Version ?? 1 }
                        : step.Command;
                    byCommand[command.CommandId] = (Actor(step.Actor), command);
                    _ = SimulateThenExecute(kernel, Actor(step.Actor), command);
                }

                VendorState? before = null;
                foreach (var version in kernel.RecordVersions.Where(v => v.Record == W).OrderBy(v => v.Version))
                {
                    var after = Assert.IsType<VendorState>(version.State);
                    var (context, command) = byCommand[version.CommandId];
                    if (before?.VatTreatment != after.VatTreatment)
                    {
                        Assert.Equal(ActorKind.Person, context.Actor.Kind);
                        Assert.Contains(command.GetType(), new[] { typeof(CreateVendor), typeof(UpdateVendor), typeof(RestoreVendorVersion), typeof(AcceptVendorVatTreatment) });
                        if (command is AcceptVendorVatTreatment)
                        {
                            Assert.Equal(before?.PendingVatTreatment, after.VatTreatment);
                            Assert.Null(after.PendingVatTreatment);
                        }
                    }

                    if (before?.PendingVatTreatment != after.PendingVatTreatment)
                    {
                        Assert.Contains(command.GetType(), new[] { typeof(CreateVendor), typeof(ProposeVendorVatTreatment), typeof(AcceptVendorVatTreatment), typeof(RejectVendorVatTreatment) });
                    }

                    before = after;
                }
            },
            iter: 60,
            threads: 1);
    }
}
