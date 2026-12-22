using CsCheck;
using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/provenance-shared-key.md, PSK-P3 and decisions 1, 3, 6 and 8 at the keyring
/// (<c>PersonalDataKeyring.SealShared</c> and <c>OpenShared</c>, "Public surface") with the in-memory key store: old nested
/// <c>pd1:</c> texts open as today, whoever else is named; a text nested over a ciphertext never opens to what that
/// ciphertext holds; one person is <c>pd1:</c>, two or more <c>pd2:</c>; an erased or restricted person reads
/// <c>[erased]</c>, and that wins over a lost key; a lost key, a body that does not open or letters that do not match are a
/// fault with an exact list (an approval) and <c>[erased]</c> with candidates (an audit record).
/// </summary>
public sealed class PersonalDataKeyringSharedTests
{
    private const string Erased = ErasedPersonalData.Placeholder;

    private const PersonalDataKeyKind M = PersonalDataKeyKind.Master;

    private const PersonalDataKeyKind D = PersonalDataKeyKind.Document;

    private const string ReasonPath = "provenance.reason";

    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static readonly PersonalDataSubject P = new("pd-person", new Guid("00000000-0000-4000-8000-000000000d01"));

    private static readonly PersonalDataSubject Q = new("pd-person", new Guid("00000000-0000-4000-8000-000000000d02"));

    private static readonly PersonalDataSubject N = new("pd-person", new Guid("00000000-0000-4000-8000-000000000d03"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PersonalDataKeyring Keyring(IPersonalDataKeyStore store) => new(store, () => Tenant, _ => ValueTask.FromResult(Tenant));

    private static async Task<byte[]> KeyAsync(IPersonalDataKeyStore store, PersonalDataSubject subject, PersonalDataKeyKind kind) =>
        (await store.GetOrCreateAsync(Tenant, subject, kind, Ct) ?? throw new InvalidOperationException($"no {kind} key for {subject}")).Material.ToArray();

    /// <summary>The old form: the text sealed for each person in turn with <c>PersonalDataCipher.Seal</c>, as today's code writes it.</summary>
    private static string Nested(string path, string text, IEnumerable<(PersonalDataSubject Subject, PersonalDataKeyKind Kind, byte[] Key)> people) =>
        people.Aggregate(text, (value, p) => PersonalDataCipher.Seal(p.Key, p.Kind, p.Subject, path, value));

    private static SharedPersonalText Exact(string value, params (PersonalDataSubject Subject, PersonalDataKeyKind Kind)[] people) =>
        new(ReasonPath, value, [.. people.Select(p => new PersonalTextHolder(p.Subject, p.Kind))]);

    private static SharedPersonalText Candidates(string value, params PersonalDataSubject[] people) =>
        new(ReasonPath, value, [.. people.Select(p => new PersonalTextHolder(p, null))]);

    /// <summary>A store where P has a document key, Q and N master keys (N a document key too).</summary>
    private static async Task<InMemoryPersonalDataKeyStore> StoreAsync()
    {
        var store = new InMemoryPersonalDataKeyStore();
        foreach (var (subject, kind) in new[] { (P, M), (P, D), (Q, M), (N, M), (N, D) })
        {
            await store.GetOrCreateAsync(Tenant, subject, kind, Ct);
        }

        return store;
    }

    [Fact]
    public async Task Decision_1_one_person_is_the_old_form_and_two_or_more_the_new_form_both_opening_with_the_exact_list_and_with_candidates()
    {
        // [UNIT] Decision 1 and 6: the kinds are written in sealing order; the candidates of an audit record may hold a
        // person between those it was sealed for (Q here), who is passed over.
        var store = await StoreAsync();
        var keyring = Keyring(store);
        const string text = "Refund agreed with Mari and Jaan";

        var one = keyring.SealShared(Exact(text, (P, D)));
        var two = keyring.SealShared(Exact(text, (P, D), (Q, M)));
        var three = keyring.SealShared(Exact(text, (P, D), (Q, M), (N, D)));

        Assert.Equal(D, PersonalDataCipher.SealedWith(one));
        Assert.Equal(text, PersonalDataCipher.TryOpen(await KeyAsync(store, P, D), P, ReasonPath, one, out var direct) ? direct : null);
        Assert.Equal(new[] { D, M }, PersonalDataSharedCipher.SealedWith(two));
        Assert.Equal(new[] { D, M, D }, PersonalDataSharedCipher.SealedWith(three));
        Assert.StartsWith("pd2:dm:", two, StringComparison.Ordinal);
        Assert.StartsWith("pd2:dmd:", three, StringComparison.Ordinal);

        var fresh = Keyring(store);
        Assert.Equal(text, fresh.OpenShared(Exact(one, (P, D))));
        Assert.Equal(text, fresh.OpenShared(Exact(two, (P, D), (Q, M))));
        Assert.Equal(text, fresh.OpenShared(Exact(three, (P, D), (Q, M), (N, D))));
        Assert.Equal(text, fresh.OpenShared(Candidates(one, P, Q, N)));
        Assert.Equal(text, fresh.OpenShared(Candidates(two, P, Q, N)));
        Assert.Equal(text, fresh.OpenShared(Candidates(three, P, Q, N)));
        Assert.Equal(text, Keyring(store).OpenShared(Candidates(keyring.SealShared(Exact(text, (P, D), (N, D))), P, Q, N)));
    }

    [Fact]
    public async Task Decision_8_an_erased_person_reads_erased_and_a_person_erased_during_retention_too_for_every_list()
    {
        // [UNIT] Decision 8: everyone's share must open and nobody may be erased or restricted. P's document key is
        // kept during retention while the master key is gone (restricted); Q's master key is shredded (erased).
        var store = await StoreAsync();
        var sealedPq = Keyring(store).SealShared(Exact("Refund agreed with Mari and Jaan", (P, D), (Q, M)));
        var restricted = store.Snapshot();
        await restricted.EraseAsync(Tenant, P, M, Ct);
        var erased = store.Snapshot();
        await erased.EraseAsync(Tenant, Q, M, Ct);

        Assert.Equal(Erased, Keyring(restricted).OpenShared(Exact(sealedPq, (P, D), (Q, M))));
        Assert.Equal(Erased, Keyring(restricted).OpenShared(Candidates(sealedPq, P, Q)));
        Assert.Equal(Erased, Keyring(erased).OpenShared(Exact(sealedPq, (P, D), (Q, M))));
        Assert.Equal(Erased, Keyring(erased).OpenShared(Candidates(sealedPq, P, Q, N)));
        Assert.Equal("Refund agreed with Mari and Jaan", Keyring(store).OpenShared(Candidates(sealedPq, P, Q, N)));
    }

    [Fact]
    public async Task Decision_8_sealing_for_a_person_whose_key_is_erased_stores_the_placeholder()
    {
        // [UNIT] Decision 8: "a commit that finds a person's key erased ... stores [erased] instead of the text".
        var store = await StoreAsync();
        await store.EraseAsync(Tenant, Q, M, Ct);

        Assert.Equal(Erased, Keyring(store).SealShared(Exact("Refund agreed with Mari and Jaan", (P, D), (Q, M))));
        Assert.Equal(Erased, Keyring(store).SealShared(Exact("Refund agreed with Jaan", (Q, M))));
    }

    [Fact]
    public async Task Decision_6_a_lost_key_is_a_fault_with_the_exact_list_and_erased_with_candidates_and_erased_wins_over_lost()
    {
        // [UNIT] Decision 6, "Order of the answers": both of P's keys lost (neither present nor erased).
        var store = await StoreAsync();
        var sealedPq = Keyring(store).SealShared(Exact("Refund agreed with Mari and Jaan", (P, D), (Q, M)));
        var lost = store.Snapshot();
        lost.Lose(Tenant, P, M);
        lost.Lose(Tenant, P, D);

        Assert.Throws<PersonalDataKeyMissingException>(() => Keyring(lost).OpenShared(Exact(sealedPq, (P, D), (Q, M))));
        Assert.Equal(Erased, Keyring(lost).OpenShared(Candidates(sealedPq, P, Q)));

        await lost.EraseAsync(Tenant, Q, M, Ct);
        Assert.Equal(Erased, Keyring(lost).OpenShared(Exact(sealedPq, (P, D), (Q, M))));
        Assert.Equal(Erased, Keyring(lost).OpenShared(Candidates(sealedPq, P, Q)));
    }

    [Fact]
    public async Task Decision_6_a_body_that_does_not_open_or_letters_that_do_not_match_the_list_are_a_fault_with_the_exact_list_and_erased_with_candidates()
    {
        // [UNIT] Decision 6 (PSK32 at the keyring): one changed body character; the letters dd where the list says d, m;
        // a valid text of three people against a list of two. (Three letters written over two shares is not the pd2 form,
        // so it is plain text under decision 3: see PersonalDataSharedCipherTests.NotTheForm.)
        var store = await StoreAsync();
        var sealedPq = Keyring(store).SealShared(Exact("Refund agreed with Mari and Jaan", (P, D), (Q, M)));
        var parts = sealedPq.Split(':');
        var body = parts[2];
        var changedBody = $"pd2:dm:{body[..5]}{(body[5] == 'A' ? 'B' : 'A')}{body[6..]}:{parts[3]}";
        var wrongLetters = $"pd2:dd:{body}:{parts[3]}";

        foreach (var value in new[] { changedBody, wrongLetters })
        {
            Assert.Throws<PersonalDataKeyMissingException>(() => Keyring(store).OpenShared(Exact(value, (P, D), (Q, M))));
            Assert.Equal(Erased, Keyring(store).OpenShared(Candidates(value, P, Q, N)));
        }

        var threePeople = Keyring(store).SealShared(Exact("A text of three people", (P, D), (Q, M), (N, D)));
        Assert.Throws<PersonalDataKeyMissingException>(() => Keyring(store).OpenShared(Exact(threePeople, (P, D), (Q, M))));
        Assert.Equal(Erased, Keyring(store).OpenShared(Candidates(threePeople, P, Q)));
        Assert.Equal("A text of three people", Keyring(store).OpenShared(Candidates(threePeople, P, Q, N)));
    }

    [Fact]
    public async Task Decision_3_an_opened_text_that_still_has_a_sealed_form_reads_erased_and_is_never_opened_again()
    {
        // [UNIT] Decision 3: the new form is opened once. Here its text is P's own pd1: ciphertext of a secret.
        var store = await StoreAsync();
        var inner = PersonalDataCipher.Seal(await KeyAsync(store, P, D), D, P, ReasonPath, "the secret behind it");
        var outer = PersonalDataSharedCipher.Seal(ReasonPath, inner, [new SharedKeyHolder(P, D, await KeyAsync(store, P, D)), new SharedKeyHolder(Q, M, await KeyAsync(store, Q, M))]);

        Assert.Equal(Erased, Keyring(store).OpenShared(Exact(outer, (P, D), (Q, M))));
        Assert.Equal(Erased, Keyring(store).OpenShared(Candidates(outer, P, Q)));
    }

    // --- PSK-P3 -------------------------------------------------------------------------------------------------------

    private static readonly string[] Kinds = ["contact", "customer", "pd-person", "vendor"];

    /// <summary>A person: a subject kind and id (never empty), in no particular order.</summary>
    private static readonly Gen<PersonalDataSubject> Person = Gen.Select(
        Gen.Int[0, Kinds.Length - 1],
        Gen.Int[1, 1_000_000],
        (kind, id) => new PersonalDataSubject(Kinds[kind], new Guid($"00000000-0000-4000-8000-{id:x12}")));

    /// <summary>Sealing order (kind, then id, ordinal): the order of an audit record's candidates and of the nesting.</summary>
    private static PersonalDataSubject[] InSealingOrder(IEnumerable<PersonalDataSubject> subjects) =>
        [.. subjects.Distinct().OrderBy(s => s.ToString(), StringComparer.Ordinal)];

    /// <summary>1 to 6 people the text is sealed for, each with a key kind, and 0 to 4 people named besides them.</summary>
    private static readonly Gen<((PersonalDataSubject Subject, PersonalDataKeyKind Kind)[] Sealed, PersonalDataSubject[] Besides)> NestedCase =
        Gen.Select(Person.Array[1, 6], Gen.Bool.Array[6], Person.Array[0, 4])
            .Where(t => t.Item1.Distinct().Count() == t.Item1.Length && !t.Item3.Intersect(t.Item1).Any())
            .Select(t => (
                InSealingOrder(t.Item1).Select((s, i) => (s, t.Item2[i] ? M : D)).ToArray(),
                InSealingOrder(t.Item3)));

    [Fact]
    public Task PSK_P3_old_nested_texts_of_1_to_6_people_open_as_today_with_the_exact_list_and_with_anybody_named_besides_them() =>
        Check.SampleAsync(Gen.Select(Gen.String, NestedCase, Gen.Bool.Array[4]), async (text, nested, besidesHaveDocumentKeys) =>
        {
            // [PROPERTY] PSK-P3, first half: the candidates are everyone the step named, in sealing order, each holding a
            // master key (and some a document key), as people a step reads do.
            var (people, besides) = nested;
            var store = new InMemoryPersonalDataKeyStore();
            var layers = new List<(PersonalDataSubject, PersonalDataKeyKind, byte[])>();
            foreach (var (subject, kind) in people)
            {
                await store.GetOrCreateAsync(Tenant, subject, M, Ct);
                layers.Add((subject, kind, await KeyAsync(store, subject, kind)));
            }

            for (var i = 0; i < besides.Length; i++)
            {
                await store.GetOrCreateAsync(Tenant, besides[i], M, Ct);
                if (besidesHaveDocumentKeys[i])
                {
                    await store.GetOrCreateAsync(Tenant, besides[i], D, Ct);
                }
            }

            var stored = Nested(ReasonPath, text, layers);
            var candidates = InSealingOrder(people.Select(p => p.Subject).Concat(besides));

            Assert.Equal(text, Keyring(store).OpenShared(new SharedPersonalText(ReasonPath, stored, [.. people.Select(p => new PersonalTextHolder(p.Subject, p.Kind))])));
            Assert.Equal(text, Keyring(store).OpenShared(new SharedPersonalText(ReasonPath, stored, [.. candidates.Select(c => new PersonalTextHolder(c, null))])));
        });

    /// <summary>What the ciphertext under the nesting is: a pd1: text of one of the people, of somebody else, or a pd2: text of two of them.</summary>
    private enum Inner
    {
        OneOfThem,
        Outsider,
        SharedByTwoOfThem,
    }

    [Fact]
    public Task PSK_P3_a_text_nested_over_any_ciphertext_never_opens_to_what_that_ciphertext_holds_when_the_list_is_exact() =>
        Check.SampleAsync(Gen.Select(Gen.String, NestedCase, Gen.Int[0, 2], Gen.Int[0, 5], Gen.Bool), async (secret, nested, innerKind, pick, innerMaster) =>
        {
            // [PROPERTY] PSK-P3, second half: today's loop opens one layer more than there are people and lets any person
            // open any layer, so a planted ciphertext of one of the people opens; each person now opens at most one layer.
            var (people, _) = nested;
            var store = new InMemoryPersonalDataKeyStore();
            var layers = new List<(PersonalDataSubject, PersonalDataKeyKind, byte[])>();
            foreach (var (subject, kind) in people)
            {
                layers.Add((subject, kind, await KeyAsync(store, subject, kind)));
            }

            var form = (Inner)(people.Length < 2 && innerKind == 2 ? 0 : innerKind);
            var a = people[pick % people.Length];
            var b = people[(pick + 1) % people.Length];
            var outsider = new PersonalDataSubject("zz-outsider", new Guid("00000000-0000-4000-8000-0000000000ff"));
            var innerKey = innerMaster ? M : D;
            var ciphertext = form switch
            {
                Inner.OneOfThem => PersonalDataCipher.Seal(await KeyAsync(store, a.Subject, innerKey), innerKey, a.Subject, ReasonPath, secret),
                Inner.Outsider => PersonalDataCipher.Seal(await KeyAsync(store, outsider, innerKey), innerKey, outsider, ReasonPath, secret),
                _ => PersonalDataSharedCipher.Seal(
                    ReasonPath,
                    secret,
                    [.. InSealingOrder([a.Subject, b.Subject]).Select(s => new SharedKeyHolder(s, s == a.Subject ? a.Kind : b.Kind, layers.Single(l => l.Item1 == s).Item3))]),
            };

            var stored = Nested(ReasonPath, ciphertext, layers);
            var opened = Keyring(store).OpenShared(new SharedPersonalText(ReasonPath, stored, [.. people.Select(p => new PersonalTextHolder(p.Subject, p.Kind))]));

            Assert.Equal(Erased, opened);
        });
}
