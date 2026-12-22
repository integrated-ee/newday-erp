namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Spec docs/specs/provenance-shared-key.md "Public surface" and decisions 3 and 9 at the pure functions: the new
/// <c>ProvenanceSealing.Seal</c> and <c>Open</c> hand each text over once, with its whole list (no layer per person);
/// <c>WithoutSealedForms</c> stores <c>[erased]</c> for any text that already has a sealed form; the inventory gives a
/// carrier's provenance text to the shared callback once, and its replace-only forms ask each person with the text as
/// stored (<c>[erased]</c> from anyone wins) and refuse an answer that has a sealed form; the shared reason rule refuses a
/// typed reason that has a sealed form (<c>plain-text</c>).
/// </summary>
public sealed class ProvenanceSharedSealingTests
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private const PersonalDataKeyKind M = PersonalDataKeyKind.Master;

    private const PersonalDataKeyKind D = PersonalDataKeyKind.Document;

    /// <summary>A valid <c>pd1:</c> value (PD6's pinned name of Mari).</summary>
    private const string Pd1 = "pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI";

    /// <summary>A valid <c>pd2:</c> value (PSK1 (a)).</summary>
    private const string Pd2 = PersonalDataSharedCipherTests.VectorA;

    private static readonly PersonalDataSubject P = new("pd-person", new Guid("00000000-0000-4000-8000-000000000d01"));

    private static readonly PersonalDataSubject Q = new("pd-person", new Guid("00000000-0000-4000-8000-000000000d02"));

    private static readonly PersonalDataSubject N = new("pd-person", new Guid("00000000-0000-4000-8000-000000000d03"));

    private static readonly ProvenanceSeal[] SealsPq = [new(P.ToString(), D), new(Q.ToString(), M)];

    private static readonly string LabelPath0 = ProvenanceSealing.LabelPath(0);

    private static List<string?> Labels(Provenance provenance) => [.. provenance.Sources.Select(s => s.Label)];

    private static ApprovalRequested Requested(Provenance provenance) => new(
        new Guid("00000000-0000-4000-8000-0000000a0001"),
        new Guid("00000000-0000-4000-8000-0000000a0002"),
        [],
        new Actor("agent-1", ActorKind.Agent),
        new Actor("ann", ActorKind.Person),
        null,
        provenance,
        new PolicyDecision(AutonomyLevel.ApprovalRequired, "refunds", 1, false, new Guid("00000000-0000-4000-8000-0000000a0001"), null),
        ProvenanceSealedFor: SealsPq);

    [Fact]
    public void Seal_hands_each_text_over_once_with_the_whole_list_and_skips_an_erased_one()
    {
        // [UNIT] "Public surface": once per text, not for an [erased] one; a source without a label has no text.
        var provenance = new Provenance(
            "Refund agreed with Mari and Jaan",
            [
                new SourceReference("file", "f-1", "sha256:aa", "Mari.pdf"),
                new SourceReference("file", "f-2", Label: Erased),
                new SourceReference("email", "m-3"),
            ]) { Vouched = true };
        var calls = new List<SharedPersonalText>();

        var sealedOnce = ProvenanceSealing.Seal(provenance, SealsPq, (SharedPersonalText text) =>
        {
            calls.Add(text);
            return "sealed " + text.Path;
        });

        Assert.Equal(
            [(ProvenanceSealing.ReasonPath, "Refund agreed with Mari and Jaan"), (LabelPath0, "Mari.pdf")],
            calls.Select(c => (c.Path, c.Value)));
        Assert.All(calls, c => Assert.Equal([new PersonalTextHolder(P, D), new PersonalTextHolder(Q, M)], c.People));
        Assert.Equal("sealed provenance.reason", sealedOnce.Reason);
        Assert.Equal(["sealed " + LabelPath0, Erased, null], Labels(sealedOnce));
        Assert.Equal(provenance.Sources.Select(s => (s.Kind, s.Id, s.ContentHash)), sealedOnce.Sources.Select(s => (s.Kind, s.Id, s.ContentHash)));
        Assert.True(sealedOnce.Vouched);
    }

    [Fact]
    public void Seal_without_seals_calls_nothing_and_keeps_the_texts()
    {
        // [UNIT] "Public surface": not at all without seals (a step that seals nothing of anyone keeps its texts).
        var provenance = new Provenance("Quarterly segment review", [new SourceReference("file", "f-1", Label: "review.pdf")]);

        var kept = ProvenanceSealing.Seal(provenance, [], (SharedPersonalText _) => throw new InvalidOperationException("no seal without seals"));

        Assert.Equal(("Quarterly segment review", "review.pdf"), (kept.Reason, Assert.Single(kept.Sources).Label));
    }

    [Fact]
    public void Open_hands_each_text_with_a_sealed_form_over_once_with_the_candidates_and_keeps_plain_texts()
    {
        // [UNIT] "Public surface": the candidates in the order given, keys unknown (null); plain and [erased] texts kept.
        var stored = new Provenance(
            Pd2,
            [
                new SourceReference("file", "f-1", Label: Pd1),
                new SourceReference("file", "f-2", Label: "plain.pdf"),
                new SourceReference("file", "f-3", Label: Erased),
                new SourceReference("email", "m-4"),
            ]);
        var calls = new List<SharedPersonalText>();

        var opened = ProvenanceSealing.Open(stored, [P, Q, N], (SharedPersonalText text) =>
        {
            calls.Add(text);
            return "opened " + text.Path;
        });

        Assert.Equal([(ProvenanceSealing.ReasonPath, Pd2), (LabelPath0, Pd1)], calls.Select(c => (c.Path, c.Value)));
        Assert.All(calls, c => Assert.Equal([new PersonalTextHolder(P, null), new PersonalTextHolder(Q, null), new PersonalTextHolder(N, null)], c.People));
        Assert.Equal("opened provenance.reason", opened.Reason);
        Assert.Equal(["opened " + LabelPath0, "plain.pdf", Erased, null], Labels(opened));
    }

    [Theory]
    [InlineData(Pd1)]
    [InlineData(Pd2)]
    public void Open_reads_erased_when_what_comes_out_still_has_a_sealed_form(string inner)
    {
        // [UNIT] Decision 3: what comes out is never opened again; ciphertext is never shown (PV104).
        var stored = new Provenance(Pd2, [new SourceReference("file", "f-1", Label: Pd1)]);
        var calls = 0;

        var opened = ProvenanceSealing.Open(stored, [P, Q], (SharedPersonalText _) =>
        {
            calls++;
            return inner;
        });

        Assert.Equal(2, calls);
        Assert.Equal((Erased, Erased), (opened.Reason, Assert.Single(opened.Sources).Label));
    }

    [Fact]
    public void Open_without_candidates_reads_erased_for_every_sealed_text_and_calls_nothing()
    {
        // [UNIT] "Public surface": a text that has a sealed form and no candidates is [erased]; a plain one is kept.
        var stored = new Provenance(Pd2, [new SourceReference("file", "f-1", Label: Pd1), new SourceReference("file", "f-2", Label: "plain.pdf")]);

        var opened = ProvenanceSealing.Open(stored, [], (SharedPersonalText _) => throw new InvalidOperationException("no candidates, nothing to open"));

        Assert.Equal(Erased, opened.Reason);
        Assert.Equal([Erased, "plain.pdf"], Labels(opened));
    }

    [Fact]
    public void WithoutSealedForms_stores_erased_for_each_text_with_a_sealed_form_and_keeps_every_other_value()
    {
        // [UNIT] Decision 3: one function, called where a provenance becomes a stored one. A text that only starts like a
        // form ("pd2: see the note", a pd1: prefix without a valid body) is plain text and kept.
        var provenance = new Provenance(
            Pd1,
            [
                new SourceReference("file", "f-1", "sha256:aa", Pd2),
                new SourceReference("file", "f-2", Label: "Mari.pdf"),
                new SourceReference("file", "f-3", Label: Erased),
                new SourceReference("email", "m-4"),
                new SourceReference("file", "f-5", Label: "pd2: see the note"),
                new SourceReference("file", "f-6", Label: "pd1:m:not base64!"),
            ]) { Vouched = true };

        var stored = ProvenanceSealing.WithoutSealedForms(provenance);

        Assert.Equal(Erased, stored.Reason);
        Assert.Equal([Erased, "Mari.pdf", Erased, null, "pd2: see the note", "pd1:m:not base64!"], Labels(stored));
        Assert.Equal(provenance.Sources.Select(s => (s.Kind, s.Id, s.ContentHash)), stored.Sources.Select(s => (s.Kind, s.Id, s.ContentHash)));
        Assert.True(stored.Vouched);

        var plain = new Provenance("Refund agreed with Mari", [new SourceReference("file", "f-1", Label: "Mari.pdf")]);
        var kept = ProvenanceSealing.WithoutSealedForms(plain);
        Assert.Equal(("Refund agreed with Mari", "Mari.pdf"), (kept.Reason, Assert.Single(kept.Sources).Label));
        Assert.Null(ProvenanceSealing.WithoutSealedForms(new Provenance(null)).Reason);
    }

    [Fact]
    public void The_inventory_gives_a_carriers_provenance_text_to_the_shared_callback_once_with_its_exact_list()
    {
        // [UNIT] Decision 9 and "Public surface": once per text with the whole list, instead of once per person.
        var requested = Requested(new Provenance("Refund agreed with Mari and Jaan", [new SourceReference("file", "f-1", Label: "Mari.pdf")]));
        var shared = new List<SharedPersonalText>();
        var other = new List<PersonalText>();

        var walked = PersonalDataInventory.Transform(
            requested,
            text =>
            {
                other.Add(text);
                return null;
            },
            text =>
            {
                shared.Add(text);
                return "S:" + text.Value;
            });

        Assert.Empty(other);
        Assert.Equal(
            [(ProvenanceSealing.ReasonPath, "Refund agreed with Mari and Jaan"), (LabelPath0, "Mari.pdf")],
            shared.Select(s => (s.Path, s.Value)));
        Assert.All(shared, s => Assert.Equal([new PersonalTextHolder(P, D), new PersonalTextHolder(Q, M)], s.People));
        Assert.Equal(("S:Refund agreed with Mari and Jaan", "S:Mari.pdf"), (walked.Provenance?.Reason, walked.Provenance?.Sources.Single().Label));
    }

    [Fact]
    public void The_replace_only_form_asks_each_person_with_the_text_as_stored_and_erased_from_anyone_wins()
    {
        // [UNIT] "Public surface": today the second person is asked with the first one's answer (a chain); now each is asked
        // with the stored text, so hiding and masking never see a half-sealed text.
        var requested = Requested(new Provenance("Refund agreed with Mari and Jaan", [new SourceReference("file", "f-1", Label: "Mari.pdf")]));
        var asked = new List<PersonalText>();

        var masked = PersonalDataInventory.Transform(requested, text =>
        {
            asked.Add(text);
            return PersonalDataViews.Mask;
        });
        var hiddenByQ = PersonalDataInventory.Transform(requested, text => text.Subject == Q ? Erased : null);
        var hiddenByP = PersonalDataInventory.Transform(requested, text => text.Subject == P ? Erased : PersonalDataViews.Mask);

        Assert.Equal(
            [
                (P, D, ProvenanceSealing.ReasonPath, "Refund agreed with Mari and Jaan"),
                (Q, M, ProvenanceSealing.ReasonPath, "Refund agreed with Mari and Jaan"),
                (P, D, LabelPath0, "Mari.pdf"),
                (Q, M, LabelPath0, "Mari.pdf"),
            ],
            asked.Select(a => (a.Subject, a.Key, a.Path, a.Value)).OrderBy(a => a.Path, StringComparer.Ordinal).ThenBy(a => a.Subject.ToString(), StringComparer.Ordinal));
        Assert.Equal((PersonalDataViews.Mask, PersonalDataViews.Mask), (masked.Provenance?.Reason, masked.Provenance?.Sources.Single().Label));
        Assert.Equal((Erased, Erased), (hiddenByQ.Provenance?.Reason, hiddenByQ.Provenance?.Sources.Single().Label));
        Assert.Equal((Erased, Erased), (hiddenByP.Provenance?.Reason, hiddenByP.Provenance?.Sources.Single().Label));
    }

    [Theory]
    [InlineData(Pd1)]
    [InlineData(Pd2)]
    public void The_replace_only_form_refuses_an_answer_that_has_a_sealed_form(string answer)
    {
        // [UNIT] "Public surface": these forms cannot seal.
        var requested = Requested(new Provenance("Refund agreed with Mari and Jaan"));

        Assert.Throws<InvalidOperationException>(() => PersonalDataInventory.Transform(requested, _ => answer));
    }

    [Theory]
    [InlineData(Pd1)]
    [InlineData("pd1:d:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI")]
    [InlineData(Pd2)]
    [InlineData(PersonalDataSharedCipherTests.VectorC)]
    public void The_shared_reason_rule_refuses_a_reason_that_has_a_sealed_form_as_not_plain_text(string reason)
    {
        // [UNIT] Decision 3 (PSK27 at the rule REST, MCP, uploads, reason members and schedules share).
        var problem = ReasonRules.TextProblem(reason);

        Assert.NotNull(problem);
        Assert.Equal("plain-text", problem.Value.Rule);
    }

    [Theory]
    [InlineData("pd2: see the note")]
    [InlineData("pd1: see the note")]
    [InlineData("Refund agreed with Mari and Jaan")]
    public void The_shared_reason_rule_keeps_a_text_that_only_starts_like_a_form(string reason) =>
        Assert.Null(ReasonRules.TextProblem(reason));
}
