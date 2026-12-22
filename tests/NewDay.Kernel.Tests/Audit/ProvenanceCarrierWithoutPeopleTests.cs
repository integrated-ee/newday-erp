using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Review of #866 (spec docs/specs/provenance-shared-key.md decision 3, PV104): a carrier whose list names nobody (none,
/// empty, or no subject that parses) kept its texts as written. The inventory hands only a text that has a sealed form to
/// the shared callback, with no people, so the keyring reads it as <c>[erased]</c> instead of showing ciphertext, and
/// sealing keeps it; the replace-only forms ask nobody and change nothing.
/// </summary>
public sealed class ProvenanceCarrierWithoutPeopleTests
{
    private const string Erased = ErasedPersonalData.Placeholder;

    /// <summary>A valid <c>pd1:</c> value (PD6's pinned name of Mari).</summary>
    private const string Pd1 = "pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI";

    /// <summary>A valid <c>pd2:</c> value (PSK1 (a)).</summary>
    private const string Pd2 = PersonalDataSharedCipherTests.VectorA;

    private static ApprovalRequested Requested(Provenance provenance, IReadOnlyList<ProvenanceSeal>? list) => new(
        new Guid("00000000-0000-4000-8000-0000000b0001"),
        new Guid("00000000-0000-4000-8000-0000000b0002"),
        [],
        new Actor("agent-1", ActorKind.Agent),
        new Actor("ann", ActorKind.Person),
        null,
        provenance,
        new PolicyDecision(AutonomyLevel.ApprovalRequired, "refunds", 1, false, new Guid("00000000-0000-4000-8000-0000000b0001"), null),
        ProvenanceSealedFor: list);

    private static Provenance Pasted() =>
        new(Pd1, [new SourceReference("file", "f-1", Label: "Plain.pdf"), new SourceReference("file", "f-2", Label: Pd2)]);

    public static TheoryData<string, ProvenanceSeal[]?> Lists() => new()
    {
        { "no list", null },
        { "an empty list", [] },
        { "a list naming no subject that parses", [new ProvenanceSeal("not a subject", PersonalDataKeyKind.Document)] },
    };

    [Theory]
    [MemberData(nameof(Lists))]
    public void Only_a_text_that_has_a_sealed_form_goes_to_the_shared_callback_and_with_no_people(string list, ProvenanceSeal[]? seals)
    {
        // [UNIT] The opening side: the reason and the second label (sealed forms) are handed over, the plain label is not.
        var shared = new List<SharedPersonalText>();

        var opened = PersonalDataInventory.Transform(Requested(Pasted(), seals), _ => null, text =>
        {
            shared.Add(text);
            return Erased;
        });

        Assert.True(
            shared.Select(s => (s.Path, s.Value)).SequenceEqual([(ProvenanceSealing.ReasonPath, Pd1), (ProvenanceSealing.LabelPath(1), Pd2)]),
            $"{list}: handed over {string.Join(", ", shared.Select(s => s.Path))}");
        Assert.All(shared, s => Assert.Empty(s.People));
        Assert.Equal((Erased, "Plain.pdf", Erased), (opened.Provenance?.Reason, opened.Provenance?.Sources[0].Label, opened.Provenance?.Sources[1].Label));
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public void The_replace_only_form_asks_nobody_and_keeps_every_text(string list, ProvenanceSeal[]? seals)
    {
        // [UNIT] Hiding, masking and listing: nobody to ask, so nothing changes.
        var asked = 0;

        var hidden = PersonalDataInventory.Transform(Requested(Pasted(), seals), _ =>
        {
            asked++;
            return Erased;
        });

        Assert.True(asked == 0, $"{list}: asked {asked} times");
        Assert.Equal((Pd1, "Plain.pdf", Pd2), (hidden.Provenance?.Reason, hidden.Provenance?.Sources[0].Label, hidden.Provenance?.Sources[1].Label));
    }

    [Fact]
    public void The_keyring_reads_a_pasted_ciphertext_of_nobody_as_erased_and_sealing_keeps_it()
    {
        // [UNIT] The PostgreSQL kernel's read and write of such a carrier (PSK31 with an empty list at the keyring).
        var tenant = TestContexts.Default.Tenant;
        var keyring = new PersonalDataKeyring(new InMemoryPersonalDataKeyStore(), () => tenant, _ => ValueTask.FromResult(tenant));
        var requested = Requested(Pasted(), []);

        var stored = keyring.Serialize(requested);
        var read = (ApprovalRequested?)keyring.Deserialize(stored, typeof(ApprovalRequested));

        Assert.Equal(KernelJson.Serialize(requested), stored);
        Assert.Equal((Erased, "Plain.pdf", Erased), (read?.Provenance?.Reason, read?.Provenance?.Sources[0].Label, read?.Provenance?.Sources[1].Label));
    }
}
