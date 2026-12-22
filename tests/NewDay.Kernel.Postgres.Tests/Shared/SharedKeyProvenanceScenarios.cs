using System.Diagnostics;
using System.Text;
using CsCheck;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.SharedKeyData;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/provenance-shared-key.md (#811) on both kernels: a reason or label of two or more people is stored once
/// in the shared form (<c>pd2:</c>, PostgreSQL), reads as written, and reads <c>[erased]</c> as soon as any of its people
/// is erased or restricted, while a mere candidate is passed over (PSK7-PSK10); a waiting approval's copies, the same plan
/// sent again, a retried command and a conflict between the phases (PSK14-PSK17); a simulation creates no key and writes
/// nothing (PSK19); the plan footprint bounds the people of a text (PSK22); a person's export of an approval's text
/// (PSK25, PSK26); a copied ciphertext is stored and read as <c>[erased]</c> (PSK30); the invariants PSK-P4 and PSK-P5.
/// </summary>
public abstract class SharedKeyProvenanceScenarios(ISharedKeyKernelFactory factory)
{
    private const string Reason7 = "Refund agreed with Mari and Jaan";
    private const string Label7a = "Mari Maasikas <mari@example.test>";
    private const string Label7b = "Jaan Tamm refund form.pdf";
    private const string ReasonP = "Refund to Mari alone";
    private const string LabelP = "Mari receipt.pdf";
    private const string NoteReason = "Quarterly segment review";
    private const string Reason10 = "Refund agreed with Mari and Õie";
    private const string Label10 = "Õie Õunapuu.pdf";
    private const string Reason14 = "Mari and Jaan agreed to the refund by phone";
    private const string Label14 = "Call notes Mari Maasikas.txt";
    private const string ReasonOld = "Mari and Jaan asked before the release";
    private const string LabelOld = "Old call notes.txt";

    private readonly PdClock _clock = new();

    /// <summary>How many random scenarios PSK-P4 and PSK-P5 try.</summary>
    protected virtual long Iterations => 20;

    private Task<SharedKeyKernel> StartAsync(int? footprint = null, KernelTestHooks? hooks = null)
    {
        _clock.Now = PdData.Nov5;
        return factory.StartAsync(_clock, footprint, hooks);
    }

    private static bool IsSealed(string? value) =>
        value is not null && (value.StartsWith("pd1:", StringComparison.Ordinal) || value.StartsWith("pd2:", StringComparison.Ordinal));

    /// <summary>Everything committed: the log, every stream, the journal, the activity log and, on PostgreSQL, every table.</summary>
    private static async Task<string> WrittenAsync(SharedKeyKernel kernel)
    {
        var activity = await kernel.Under.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, ActivityQuery.MaxLimit, null, Ct);
        var text = string.Join(
            "\n",
            Canon.Log(await kernel.Under.LogAsync()),
            Canon.Streams(await kernel.Under.StreamsAsync()),
            Canon.Json((await kernel.Under.JournalAsync()).Select(j => new { j.CommandId, j.Entry })),
            Canon.Json(activity.Entries.Select(e => e.Audit.CommandId)));
        if (kernel.Under is PostgresUnderTest postgres)
        {
            await postgres.Inner.ReadModels.CatchUpAsync(Ct);
            text += "\n" + await SharedKeyDb.TablesAsync(postgres.ConnectionString);
        }

        return text;
    }

    private sealed record Psk7(SharedKeyKernel Kernel, PostGroup Shared, PostGroup One, NoteSegment Note) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kernel.DisposeAsync();
    }

    /// <summary>PSK7's givens and commands: P, Q, N registered; billed [P], noted [Q] with the reason and two labels; billed [P] only; a segment note.</summary>
    private async Task<Psk7> GivenPsk7Async()
    {
        var kernel = await StartAsync();
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ(), PdData.RegisterN());
        var shared = new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]);
        var one = new PostGroup(PdData.Id(), [PdData.P], []);
        var note = new NoteSegment(PdData.Id(), "SEGMENT-811");
        await kernel.Under.GivenAsync(Person(Reason7, Label7a, Label7b), shared);
        await kernel.Under.GivenAsync(Person(ReasonP, LabelP), one);
        await kernel.Under.GivenAsync(Person(NoteReason), note);
        return new Psk7(kernel, shared, one, note);
    }

    /// <summary>
    /// On PostgreSQL, the rest of PSK7's given for the scenarios built on it: the first command's reason is stored once in
    /// the shared form, so what they read and erase is a <c>pd2:</c> text (PSK7 checks the form in detail).
    /// </summary>
    private static async Task RequireSharedGivenAsync(Psk7 given)
    {
        if (given.Kernel.ConnectionString is { } cs)
        {
            var stored = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(given.Shared.CommandId), TextAt.Reason) ?? "";
            Assert.True(stored.StartsWith("pd2:dm:", StringComparison.Ordinal), $"Given PSK7: the first command's reason is stored as pd2:dm:…, stored: {stored[..Math.Min(stored.Length, 12)]}…");
        }
    }

    // ---- PSK7-PSK10: sealing, reading, erasing ------------------------------------------------------------------------

    [Fact]
    public async Task PSK7_a_text_of_two_people_is_stored_once_in_the_shared_form_and_reads_as_written()
    {
        // [SCENARIO] PSK7: all read as written. Stored: the first pd2:dm: (P before Q) for the reason and each label, each
        // with other shares; the second pd1:d:; the third as written. No table holds the first two reasons in plain text.
        await using var given = await GivenPsk7Async();
        var kernel = given.Kernel;

        Assert.Equal(Show(Reason7, Label7a, Label7b), await AuditAsync(kernel, given.Shared.CommandId));
        Assert.Equal(Show(ReasonP, LabelP), await AuditAsync(kernel, given.One.CommandId));
        Assert.Equal(Show(NoteReason), await AuditAsync(kernel, given.Note.CommandId));
        var page = await ActivityAsync(kernel);
        Assert.Equal(Show(Reason7, Label7a, Label7b), page[given.Shared.CommandId]);
        Assert.Equal(Show(ReasonP, LabelP), page[given.One.CommandId]);
        Assert.Equal(Show(NoteReason), page[given.Note.CommandId]);

        if (kernel.ConnectionString is not { } cs)
        {
            return;
        }

        var shares = new List<string>();
        foreach (var (text, plain) in new[] { (TextAt.Reason, Reason7), (TextAt.Label(0), Label7a), (TextAt.Label(1), Label7b) })
        {
            var stored = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(given.Shared.CommandId), text) ?? "";
            Assert.True(stored.StartsWith("pd2:dm:", StringComparison.Ordinal), $"{text.MemberPath} of a text of P (document key) and Q (master key) must be pd2:dm:…, stored: {stored[..Math.Min(stored.Length, 12)]}…");
            Assert.Equal(ExpectedLength(2, Encoding.UTF8.GetByteCount(plain)), stored.Length);
            Assert.Equal(new[] { Document, Master }, PersonalDataSharedCipher.SealedWith(stored)?.ToArray());
            shares.AddRange(SharesOf(stored));
        }

        Assert.Equal(6, shares.Distinct(StringComparer.Ordinal).Count());
        foreach (var text in new[] { TextAt.Reason, TextAt.Label(0) })
        {
            var stored = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(given.One.CommandId), text) ?? "";
            Assert.True(stored.StartsWith("pd1:d:", StringComparison.Ordinal), $"{text.MemberPath} of a text of P alone stays pd1:d:…, stored: {stored[..Math.Min(stored.Length, 12)]}…");
        }

        Assert.Equal(NoteReason, await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(given.Note.CommandId), TextAt.Reason));
        var hits = await SharedKeyDb.PlainTextHitsAsync(cs, [Reason7, ReasonP, Label7a, Label7b, LabelP]);
        Assert.True(hits.Count == 0, "Plaintext at rest:\n" + string.Join("\n", hits));
    }

    [Theory]
    [InlineData("P")]
    [InlineData("Q")]
    [InlineData("N")]
    public async Task PSK8_erasing_either_person_hides_the_shared_text_and_erasing_anybody_else_does_not(string who)
    {
        // [SCENARIO] PSK8: on fresh copies of PSK7, P erased after retention, or Q, or N: [erased] for the first command's
        // reason and labels after P's and after Q's erasure; after N's all read as written; hasReason stays true.
        await using var given = await GivenPsk7Async();
        await RequireSharedGivenAsync(given);
        var kernel = given.Kernel;
        var person = who switch { "P" => PdData.P, "Q" => PdData.Q, _ => PdData.N };

        await EraseAsync(kernel, _clock, PdData.ErasureDay, person);

        var shared = who == "N" ? Show(Reason7, Label7a, Label7b) : Show(Erased, Erased, Erased);
        var one = who == "P" ? Show(Erased, Erased) : Show(ReasonP, LabelP);
        Assert.Equal(shared, await AuditAsync(kernel, given.Shared.CommandId));
        Assert.Equal(one, await AuditAsync(kernel, given.One.CommandId));
        Assert.Equal(Show(NoteReason), await AuditAsync(kernel, given.Note.CommandId));
        var page = await ActivityAsync(kernel);
        Assert.Equal(shared, page[given.Shared.CommandId]);
        Assert.Equal(one, page[given.One.CommandId]);
        var withReason = await kernel.Under.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, new ActivityQuery { HasReason = true }, 50, null, Ct);
        Assert.Contains(given.Shared.CommandId, withReason.Entries.Select(e => e.Audit.CommandId));
    }

    [Fact]
    public async Task PSK9_a_person_erased_during_retention_hides_the_shared_text_before_and_after_the_document_key_is_shredded()
    {
        // [SCENARIO] PSK9: PSK7; P erased during retention: [erased]; maintenance shreds P's document key: [erased] (PV82
        // with two people).
        await using var given = await GivenPsk7Async();
        await RequireSharedGivenAsync(given);
        var kernel = given.Kernel;

        await EraseAsync(kernel, _clock, PdData.InRetention, PdData.P);

        // The in-memory kernel seals nothing, so it never needed P's document key for these texts.
        var postgres = kernel.ConnectionString is not null;
        Assert.Equal(PersonalDataKeyStatus.Erased, await kernel.Pd.KeyStatusAsync(PdData.P, Master));
        if (postgres)
        {
            Assert.Equal(PersonalDataKeyStatus.Active, await kernel.Pd.KeyStatusAsync(PdData.P, Document));
        }

        Assert.Equal(Show(Erased, Erased, Erased), await AuditAsync(kernel, given.Shared.CommandId));
        Assert.Equal(Show(Erased, Erased), await AuditAsync(kernel, given.One.CommandId));
        Assert.Equal(Show(NoteReason), await AuditAsync(kernel, given.Note.CommandId));

        _clock.Now = PdData.ErasureDay;
        await kernel.Pd.Maintenance.RunPersonalDataMaintenanceAsync(Ct);

        if (postgres)
        {
            Assert.Equal(PersonalDataKeyStatus.Erased, await kernel.Pd.KeyStatusAsync(PdData.P, Document));
        }

        Assert.Equal(Show(Erased, Erased, Erased), await AuditAsync(kernel, given.Shared.CommandId));
        Assert.Equal(Show(Erased, Erased), await AuditAsync(kernel, given.One.CommandId));
    }

    [Fact]
    public async Task PSK10_a_candidate_the_text_is_not_sealed_for_is_passed_over_and_its_erasure_hides_nothing()
    {
        // [SCENARIO] PSK10: a toy command that seals for P and N and also reads Q's subject stream: as written; after Q's
        // erasure as written again. (Control beyond the row: N is one of the text's people, so N's erasure hides it.)
        await using var kernel = await StartAsync();
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ(), PdData.RegisterN());
        var watching = new PostGroupWatching(PdData.Id(), [PdData.P], [PdData.N], [PdData.Q]);

        var result = await kernel.Kernel.ExecuteAsync(Person(Reason10, Label10), CommandPlan.Of(watching), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Contains(PdModule.Subject(PdData.Q).Stream, result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream));
        Assert.Equal(Show(Reason10, Label10), await AuditAsync(kernel, watching.CommandId));
        if (kernel.ConnectionString is { } cs)
        {
            var stored = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(watching.CommandId), TextAt.Reason) ?? "";
            Assert.True(stored.StartsWith("pd2:dm:", StringComparison.Ordinal), $"Sealed for P (document) and N (master) only, stored: {stored[..Math.Min(stored.Length, 12)]}…");
            Assert.Equal(ExpectedLength(2, Encoding.UTF8.GetByteCount(Reason10)), stored.Length);
        }

        await EraseAsync(kernel, _clock, PdData.ErasureDay, PdData.Q);

        Assert.Equal(Show(Reason10, Label10), await AuditAsync(kernel, watching.CommandId));

        await EraseAsync(kernel, _clock, PdData.ErasureDay, PdData.N);

        Assert.Equal(Show(Erased, Erased), await AuditAsync(kernel, watching.CommandId));
    }

    // ---- PSK14-PSK17, PSK19: approvals, retries, simulation ---------------------------------------------------------

    private async Task<(SharedKeyKernel Kernel, PostGroup Group)> GivenRuleAsync()
    {
        var kernel = await StartAsync();
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        return (kernel, new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]));
    }

    [Fact]
    public async Task PSK14_a_waiting_approval_of_two_people_reads_as_written_commits_with_its_reason_and_hides_it_after_an_erasure()
    {
        // [SCENARIO] PSK14: while waiting every read is as written; on PostgreSQL the five stored copies are pd2:, all
        // different, and no table holds the text. The command commits with the stored reason. After Q's erasure the state,
        // event and both audit records read [erased].
        var (kernel, group) = await GivenRuleAsync();
        await using var _ = kernel;

        var (approvalId, requestId) = await ProposeAsync(kernel, group, Reason14, Label14);

        Assert.Equal(Approval(Show(Reason14, Label14)), await ApprovalAsync(kernel, approvalId, requestId));
        if (kernel.ConnectionString is { } cs)
        {
            var copies = StoredCopy.OfApproval(requestId, Approvals.Stream(Ctx.Company, approvalId));
            foreach (var text in new[] { TextAt.Reason, TextAt.Label(0) })
            {
                var stored = new List<string>();
                foreach (var copy in copies)
                {
                    var value = await SharedKeyDb.ReadAsync(cs, copy, text) ?? "";
                    Assert.True(value.StartsWith("pd2:dm:", StringComparison.Ordinal), $"{copy.Name} {text.MemberPath}: {value[..Math.Min(value.Length, 12)]}…");
                    stored.Add(value);
                }

                Assert.True(stored.Distinct(StringComparer.Ordinal).Count() == copies.Length, $"The five copies of {text.MemberPath} are sealed one by one and differ.");
            }

            var hits = await SharedKeyDb.PlainTextHitsAsync(cs, [Reason14, Label14]);
            Assert.True(hits.Count == 0, "Plaintext at rest while the approval waits:\n" + string.Join("\n", hits));
        }

        await ApproveAsync(kernel, _clock, approvalId);

        Assert.Equal(Show(Reason14, Label14), await AuditAsync(kernel, group.CommandId));
        Assert.Equal(ApprovalStatus.Approved, (await kernel.Under.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId)))?.Status);
        if (kernel.ConnectionString is { } connectionString)
        {
            var stored = await SharedKeyDb.ReadAsync(connectionString, StoredCopy.Audit(group.CommandId), TextAt.Reason) ?? "";
            Assert.True(stored.StartsWith("pd2:dm:", StringComparison.Ordinal), $"The approved command's audit record is sealed for its own people: {stored[..Math.Min(stored.Length, 12)]}…");
        }

        await EraseAsync(kernel, _clock, PdData.ErasureDay, PdData.Q);

        Assert.Equal(Approval(Show(Erased, Erased)), await ApprovalAsync(kernel, approvalId, requestId));
        Assert.Equal(Show(Erased, Erased), await AuditAsync(kernel, group.CommandId));
    }

    [Fact]
    public async Task PSK15_the_same_plan_sent_again_while_waiting_gets_the_same_approval()
    {
        // [SCENARIO] PSK15 (both kernels): the same approval, as PD79: simulated and executed, not committed, not a
        // duplicate, the same approval id and level, the same error codes, never command-id-reused or
        // command-already-pending; still one approval.requested; the approval pending with its texts as written.
        var (kernel, group) = await GivenRuleAsync();
        await using var _ = kernel;
        var first = await kernel.Kernel.ExecuteAsync(Bot(Reason14, Label14), CommandPlan.Of(group), Ct);
        Assert.Equal(AutonomyLevel.ApprovalRequired, first.Policy?.Level);
        var approvalId = first.Policy!.ApprovalId;
        Assert.NotNull(approvalId);
        var copies = StoredCopy.OfApproval(Approvals.RequestId(Ctx.Tenant, Ctx.Company, group.CommandId), Approvals.Stream(Ctx.Company, approvalId.Value));
        var before = new List<string?>();
        if (kernel.ConnectionString is { } cs)
        {
            foreach (var copy in copies)
            {
                before.Add(await SharedKeyDb.ReadAsync(cs, copy, TextAt.Reason));
                before.Add(await SharedKeyDb.ReadAsync(cs, copy, TextAt.Label(0)));
            }

            Assert.True(before.All(v => v?.StartsWith("pd2:dm:", StringComparison.Ordinal) == true), "Given PSK14: the waiting approval's texts are stored as pd2:dm:…, stored: " + string.Join(", ", before.Select(v => v?[..Math.Min(v.Length, 12)])));
        }

        var simulated = await kernel.Kernel.SimulateAsync(Bot(Reason14, Label14), CommandPlan.Of(group), Ct);
        var retried = await kernel.Kernel.ExecuteAsync(Bot(Reason14, Label14), CommandPlan.Of(group), Ct);

        foreach (var (what, result) in new[] { ("simulated", simulated), ("executed", retried) })
        {
            Assert.DoesNotContain(result.Errors, e => e.Code == KernelErrorCodes.CommandIdReused || e.Code == ApprovalErrorCodes.CommandAlreadyPending);
            Assert.False(result.Committed, $"The {what} retry of a waiting plan must not commit.");
            Assert.False(result.Duplicate, $"The {what} retry of a waiting plan is not a duplicate of a committed command.");
            Assert.Equal((AutonomyLevel.ApprovalRequired, approvalId), (result.Policy?.Level, result.Policy?.ApprovalId));
            Assert.Equal(first.Errors.Select(e => e.Code), result.Errors.Select(e => e.Code));
        }

        var log = await kernel.Under.LogAsync();
        Assert.Single(log, e => e.Event is ApprovalRequested);
        Assert.DoesNotContain(log, e => e.Event is GroupPosted);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.Under.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId.Value)))?.Status);
        Assert.Equal(Approval(Show(Reason14, Label14)), await ApprovalAsync(kernel, approvalId.Value, Approvals.RequestId(Ctx.Tenant, Ctx.Company, group.CommandId)));
        if (kernel.ConnectionString is { } connectionString)
        {
            // The retries seal nothing again: the stored copies keep their bytes (their shares were drawn once, in the commit).
            var after = new List<string?>();
            foreach (var copy in copies)
            {
                after.Add(await SharedKeyDb.ReadAsync(connectionString, copy, TextAt.Reason));
                after.Add(await SharedKeyDb.ReadAsync(connectionString, copy, TextAt.Label(0)));
            }

            Assert.Equal(before, after);
        }
    }

    [Fact]
    public async Task PSK16_a_retry_with_another_reason_is_a_duplicate_and_the_stored_text_keeps_its_bytes()
    {
        // [SCENARIO] PSK16: PSK7 committed; the first command again with the same id and another reason: Duplicate; the
        // stored reason's bytes are unchanged.
        await using var given = await GivenPsk7Async();
        var kernel = given.Kernel;
        var texts = new[] { TextAt.Reason, TextAt.Label(0), TextAt.Label(1) };
        var before = new List<string?>();
        if (kernel.ConnectionString is { } cs)
        {
            foreach (var text in texts)
            {
                before.Add(await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(given.Shared.CommandId), text));
            }

            Assert.True(before[0]?.StartsWith("pd2:", StringComparison.Ordinal) == true, $"Given: the reason is stored in the shared form, stored: {before[0]?[..Math.Min(before[0]!.Length, 12)]}…");
        }

        var retry = await kernel.Kernel.ExecuteAsync(Person("Another reason for the same refund", "Another label.pdf"), CommandPlan.Of(given.Shared), Ct);

        Assert.True(retry.Duplicate, $"A retry of a committed command is a duplicate: {Canon.Json(retry.Errors)}");
        Assert.Equal(Show(Reason7, Label7a, Label7b), await AuditAsync(kernel, given.Shared.CommandId));
        if (kernel.ConnectionString is { } connectionString)
        {
            var after = new List<string?>();
            foreach (var text in texts)
            {
                after.Add(await SharedKeyDb.ReadAsync(connectionString, StoredCopy.Audit(given.Shared.CommandId), text));
            }

            Assert.Equal(before, after);
        }
    }

    [Fact]
    public async Task PSK17_a_conflict_between_the_phases_leaves_one_audit_record_whose_reason_opens()
    {
        // [SCENARIO] PSK17: another app server notes Q between the phases of PSK7's first command (test hook), so it is
        // decided again and draws new shares: one audit record, its reason opens. The in-memory kernel has no phases: there
        // the command runs once and the same holds.
        var interference = new Interference();
        await using var kernel = await StartAsync(hooks: interference.Hooks);
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        var shared = new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]);
        await using var other = kernel.ConnectionString is null ? null : await kernel.RestartAsync();
        if (other is not null)
        {
            interference.Target = shared.CommandId;
            interference.Action = async ct =>
            {
                var noted = await other.Kernel.ExecuteAsync(Ctx, CommandPlan.Of(new PostGroup(PdData.Id(), [], [PdData.Q])), ct);
                Assert.True(noted.Committed, Canon.Json(noted.Errors));
            };
        }

        var reruns = (kernel.Under as PostgresUnderTest)?.Inner.Reruns;

        var result = await kernel.Kernel.ExecuteAsync(Person(Reason7, Label7a, Label7b), CommandPlan.Of(shared), Ct);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Show(Reason7, Label7a, Label7b), await AuditAsync(kernel, shared.CommandId));
        if (other is not null && kernel.Under is PostgresUnderTest postgres && postgres.ConnectionString is var cs)
        {
            Assert.Contains(0, interference.Attempts);
            Assert.True(postgres.Inner.Reruns > reruns, "The commit between the phases must make the plan be decided again.");
            Assert.Equal(1L, await SharedKeyDb.ScalarAsync(cs, "SELECT count(*) FROM audit_record WHERE command_id = @id", ("id", shared.CommandId)));
            var stored = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(shared.CommandId), TextAt.Reason) ?? "";
            Assert.True(stored.StartsWith("pd2:dm:", StringComparison.Ordinal), $"stored: {stored[..Math.Min(stored.Length, 12)]}…");
            Assert.Equal(2, (await kernel.Under.StateAsync<PdGroupNote>(PdGroupModule.Note(PdData.Q)))?.Count);
        }
    }

    [Fact]
    public async Task PSK19_simulating_a_text_of_two_people_creates_no_key_writes_nothing_and_decides_as_executing()
    {
        // [SCENARIO] PSK19: P registered, no document key yet; simulate PSK7's first command: as executed (steps, entries,
        // errors); no key created, nothing written.
        await using var kernel = await StartAsync();
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ(), PdData.RegisterN());
        Assert.Equal(PersonalDataKeyStatus.None, await kernel.Pd.KeyStatusAsync(PdData.P, Document));
        var shared = new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]);
        var before = await WrittenAsync(kernel);

        var simulated = await kernel.Kernel.SimulateAsync(Person(Reason7, Label7a, Label7b), CommandPlan.Of(shared), Ct);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.False(simulated.Committed);
        Assert.Equal(PersonalDataKeyStatus.None, await kernel.Pd.KeyStatusAsync(PdData.P, Document));
        Assert.Equal(before, await WrittenAsync(kernel));

        var executed = await kernel.Kernel.ExecuteAsync(Person(Reason7, Label7a, Label7b), CommandPlan.Of(shared), Ct);

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
        Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
        if (kernel.ConnectionString is not null)
        {
            Assert.Equal(PersonalDataKeyStatus.Active, await kernel.Pd.KeyStatusAsync(PdData.P, Document));
        }
    }

    // ---- PSK22: the footprint is the bound ----------------------------------------------------------------------------

    [Fact]
    public async Task PSK22_the_footprint_bounds_the_people_of_a_text_and_one_more_is_refused_before_anything_is_sealed()
    {
        // [SCENARIO] PSK22: footprint limit 60, reason given: post-group with as many people as fit commits; with one more
        // it is refused kernel.plan-too-large, the same in both modes (and on both kernels: each asserts the same error),
        // with no key created and nothing written. The kernel's own names are measured on one person, as PC70 does; each
        // person adds only their subject stream, so the text's sealing adds no name.
        const int Limit = 60;
        const string Reason = "Refund agreed with everybody in the group";
        await using var kernel = await StartAsync(footprint: Limit);
        var people = Enumerable.Range(1, Limit).Select(Person).ToArray();
        Guid[] check = [Person(1001), Person(1002)];
        await RegisterAsync(kernel, people.Concat(check), perPlan: 10);

        var probe = await kernel.Kernel.SimulateAsync(Person(Reason), CommandPlan.Of(new PostGroup(PdData.Id(), [people[0]], [])), Ct);
        Assert.True(probe.Succeeded, Canon.Json(probe.Errors));
        var own = PlanFootprintScenarios.Names(probe).Count - 1;
        var fit = Limit - own;
        Assert.True(fit >= 2 && fit < people.Length, $"{fit} people fit in {Limit} names beside the kernel's own {own}.");

        var over = new PostGroup(PdData.Id(), people[..(fit + 1)], []);
        var before = await WrittenAsync(kernel);
        var simulatedOver = await kernel.Kernel.SimulateAsync(Person(Reason), CommandPlan.Of(over), Ct);
        var refused = await kernel.Kernel.ExecuteAsync(Person(Reason), CommandPlan.Of(over), Ct);

        PlanFootprintScenarios.AssertTooLarge(simulatedOver, Limit, "pd-test.post-group");
        PlanFootprintScenarios.AssertTooLarge(refused, Limit, "pd-test.post-group");
        Assert.Equal(Canon.Json(refused.Errors), Canon.Json(simulatedOver.Errors));
        Assert.Equal(before, await WrittenAsync(kernel));
        foreach (var person in over.Billed)
        {
            Assert.Equal(PersonalDataKeyStatus.None, await kernel.Pd.KeyStatusAsync(person, Document));
        }

        await RequireSharedFormAsync(kernel, check[0], check[1]);
        var fits = new PostGroup(PdData.Id(), people[..fit], []);
        var simulatedFit = await kernel.Kernel.SimulateAsync(Person(Reason), CommandPlan.Of(fits), Ct);
        var committed = await kernel.Kernel.ExecuteAsync(Person(Reason), CommandPlan.Of(fits), Ct);

        Assert.True(simulatedFit.Succeeded, Canon.Json(simulatedFit.Errors));
        Assert.True(committed.Committed, Canon.Json(committed.Errors));
        Assert.Equal(Limit, PlanFootprintScenarios.Names(committed).Count);
        Assert.Equal(Canon.Steps(committed), Canon.Steps(simulatedFit));
        Assert.Equal(Show(Reason), await AuditAsync(kernel, fits.CommandId));
        if (kernel.ConnectionString is { } cs)
        {
            var stored = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(fits.CommandId), TextAt.Reason) ?? "";
            Assert.True(stored.StartsWith("pd2:" + new string('d', fit) + ":", StringComparison.Ordinal), $"stored: {stored[..Math.Min(stored.Length, 12)]}…");
            Assert.Equal(ExpectedLength(fit, Encoding.UTF8.GetByteCount(Reason)), stored.Length);
        }
    }

    // ---- PSK25, PSK26: export -----------------------------------------------------------------------------------------

    /// <summary>A waiting approval of the export scenarios and the export lines its reason and label give a person.</summary>
    private sealed record Proposal(Guid ApprovalId, Guid RequestId, string Reason, string Label)
    {
        public IEnumerable<string> Items(Guid person, bool restricted)
        {
            var subject = PdModule.Subject(person);
            var request = RequestId.ToString("D");
            var stream = Approvals.Stream(Ctx.Company, ApprovalId).ToString();
            return
            [
                ExportLine(subject, PersonalDataSources.Command, request, "approval.request", TextAt.Reason.MemberPath, Reason, restricted),
                ExportLine(subject, PersonalDataSources.Command, request, "approval.request", TextAt.Label(0).MemberPath, Label, restricted),
                ExportLine(subject, PersonalDataSources.Event, stream, "approval.requested", TextAt.Reason.MemberPath, Reason, restricted),
                ExportLine(subject, PersonalDataSources.Event, stream, "approval.requested", TextAt.Label(0).MemberPath, Label, restricted),
            ];
        }
    }

    /// <summary>
    /// PSK14's waiting approval (billed [P], noted [Q]) and a second one of the same people that, on PostgreSQL, holds all
    /// five copies in the old nested form (P's document key, then Q's master key), as a server before #811 stored it.
    /// </summary>
    private async Task<(Proposal New, Proposal Old)> GivenTwoApprovalsAsync(SharedKeyKernel kernel)
    {
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var (newId, newRequest) = await ProposeAsync(kernel, new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]), Reason14, Label14);
        var (oldId, oldRequest) = await ProposeAsync(kernel, new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]), ReasonOld, LabelOld);
        if (kernel.ConnectionString is { } cs)
        {
            await SharedKeyDb.WriteOldNestedAsync(
                cs,
                kernel.Keys,
                StoredCopy.OfApproval(oldRequest, Approvals.Stream(Ctx.Company, oldId)),
                [(TextAt.Reason, ReasonOld), (TextAt.Label(0), LabelOld)],
                (PdData.P, Document),
                (PdData.Q, Master));
        }

        return (new Proposal(newId, newRequest, Reason14, Label14), new Proposal(oldId, oldRequest, ReasonOld, LabelOld));
    }

    private static Task<PersonalDataExportDocument> ExportAsync(SharedKeyKernel kernel, bool includeRestricted, params Guid[] people) =>
        kernel.Pd.Export.ExportPersonalDataAsync(Ctx.Tenant, [.. people.Select(PdModule.Subject)], includeRestricted, Ct);

    [Fact]
    public async Task PSK25_a_persons_export_lists_a_shared_approval_text_in_full_once_per_exported_person()
    {
        // [SCENARIO] PSK25: PSK14 waiting, and an approval in the old nested form (on PostgreSQL). Export [P]; [Q]; [P, Q]:
        // the reason and label in full from the event and the command, once per exported person; no ciphertext, no
        // exception.
        await using var kernel = await StartAsync();
        var (newForm, oldForm) = await GivenTwoApprovalsAsync(kernel);

        foreach (var exported in new[] { new[] { PdData.P }, new[] { PdData.Q }, new[] { PdData.P, PdData.Q } })
        {
            var document = await ExportAsync(kernel, false, exported);

            Assert.DoesNotContain(document.Items, i => IsSealed(i.Value));
            var expected = exported.SelectMany(person => newForm.Items(person, false).Concat(oldForm.Items(person, false))).Order(StringComparer.Ordinal);
            Assert.Equal(expected, ApprovalItems(document));
        }
    }

    [Fact]
    public async Task PSK26_after_a_restriction_a_shared_approval_text_is_exported_only_with_restricted_data_and_all_its_people()
    {
        // [SCENARIO] PSK26: PSK25; P billed and Q billed; P erased during retention. Export [Q]: not listed; [Q] with
        // restricted data: not listed; [P, Q] with restricted data: listed for both, marked restricted.
        await using var kernel = await StartAsync();
        var (newForm, oldForm) = await GivenTwoApprovalsAsync(kernel);
        await kernel.Under.GivenAsync(new PostGroup(PdData.Id(), [PdData.P], []), new PostGroup(PdData.Id(), [PdData.Q], []));
        await EraseAsync(kernel, _clock, PdData.InRetention, PdData.P);
        Assert.Equal(PersonalDataKeyStatus.Erased, await kernel.Pd.KeyStatusAsync(PdData.P, Master));
        if (kernel.ConnectionString is not null)
        {
            Assert.Equal(PersonalDataKeyStatus.Active, await kernel.Pd.KeyStatusAsync(PdData.P, Document));
        }

        var q = await ExportAsync(kernel, false, PdData.Q);
        var qRestricted = await ExportAsync(kernel, true, PdData.Q);
        var both = await ExportAsync(kernel, true, PdData.P, PdData.Q);

        Assert.Empty(ApprovalItems(q));
        Assert.Empty(ApprovalItems(qRestricted));
        var expected = new[] { PdData.P, PdData.Q }.SelectMany(person => newForm.Items(person, true).Concat(oldForm.Items(person, true))).Order(StringComparer.Ordinal);
        Assert.Equal(expected, ApprovalItems(both));
        Assert.DoesNotContain(q.Items.Concat(qRestricted.Items).Concat(both.Items), i => IsSealed(i.Value));
    }

    // ---- PSK30: copied ciphertext -------------------------------------------------------------------------------------

    /// <summary>
    /// X: the stored text of an earlier command naming the people, as PostgreSQL stores it (on the in-memory kernel, which
    /// keeps texts plain, sealed the same way with the key store's keys).
    /// </summary>
    private static async Task<string> CopiedAsync(SharedKeyKernel kernel, TextAt text, string plain, params (Guid Person, PersonalDataKeyKind Kind)[] people)
    {
        var earlier = new PostGroup(
            PdData.Id(),
            [.. people.Where(p => p.Kind == Document).Select(p => p.Person)],
            [.. people.Where(p => p.Kind == Master).Select(p => p.Person)]);
        var provenance = text == TextAt.Reason ? Person(plain, "Earlier label.pdf") : Person("Earlier reason", plain);
        await kernel.Under.GivenAsync(provenance, earlier);
        if (kernel.ConnectionString is { } cs)
        {
            var stored = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(earlier.CommandId), text) ?? "";
            var form = people.Length == 1 ? "pd1:" : "pd2:";
            Assert.True(stored.StartsWith(form, StringComparison.Ordinal), $"Given: X is a stored {form} text, stored: {stored[..Math.Min(stored.Length, 12)]}…");
            return stored;
        }

        if (people.Length == 1)
        {
            var (person, kind) = people[0];
            return PersonalDataCipher.Seal(await KeyAsync(kernel.Keys, person, kind), kind, PdModule.Subject(person), text.MemberPath, plain);
        }

        return await SharedFormAsync(kernel.Keys, text.MemberPath, plain, people);
    }

    /// <summary>
    /// PSK30's three uses of a copied text: (a) a command naming the people; (b) a toy command that only reads their
    /// subject streams; (c) a proposal naming them, approved. Every read shows the copied text as [erased] and the other
    /// text as written; on PostgreSQL [erased] is what is stored, unsealed, and the other text of (a) and (c) is sealed.
    /// </summary>
    private async Task UseCopiedAsync(SharedKeyKernel kernel, Guid[] billed, Guid[] noted, Func<char, (string Reason, string Label)> texts, TextAt copied, TextAt other, string otherForm)
    {
        string Shown(string reason, string label) => Show(IsSealed(reason) ? Erased : reason, IsSealed(label) ? Erased : label);

        var a = new PostGroup(PdData.Id(), billed, noted);
        var (reasonA, labelA) = texts('a');
        var ranA = await kernel.Kernel.ExecuteAsync(Person(reasonA, labelA), CommandPlan.Of(a), Ct);
        Assert.True(ranA.Committed, Canon.Json(ranA.Errors));

        var b = new PostGroupWatching(PdData.Id(), [], [], [.. billed, .. noted]);
        var (reasonB, labelB) = texts('b');
        var ranB = await kernel.Kernel.ExecuteAsync(Person(reasonB, labelB), CommandPlan.Of(b), Ct);
        Assert.True(ranB.Committed, Canon.Json(ranB.Errors));

        var c = new PostGroup(PdData.Id(), billed, noted);
        var (reasonC, labelC) = texts('c');
        var (approvalId, requestId) = await ProposeAsync(kernel, c, reasonC, labelC);
        await ApproveAsync(kernel, _clock, approvalId);

        Assert.Equal(Shown(reasonA, labelA), await AuditAsync(kernel, a.CommandId));
        Assert.Equal(Shown(reasonB, labelB), await AuditAsync(kernel, b.CommandId));
        Assert.Equal(Approval(Shown(reasonC, labelC)), await ApprovalAsync(kernel, approvalId, requestId));
        Assert.Equal(Shown(reasonC, labelC), await AuditAsync(kernel, c.CommandId));

        if (kernel.ConnectionString is not { } cs)
        {
            return;
        }

        var sealedCopies = new List<StoredCopy> { StoredCopy.Audit(a.CommandId), StoredCopy.Audit(c.CommandId) };
        sealedCopies.AddRange(StoredCopy.OfApproval(requestId, Approvals.Stream(Ctx.Company, approvalId)));
        foreach (var copy in sealedCopies.Append(StoredCopy.Audit(b.CommandId)))
        {
            Assert.Equal(Erased, await SharedKeyDb.ReadAsync(cs, copy, copied));
        }

        foreach (var copy in sealedCopies)
        {
            var stored = await SharedKeyDb.ReadAsync(cs, copy, other) ?? "";
            Assert.True(stored.StartsWith(otherForm, StringComparison.Ordinal), $"{copy.Name} {other.MemberPath} is sealed ({otherForm}…), stored: {stored[..Math.Min(stored.Length, 12)]}…");
        }
    }

    [Fact]
    public async Task PSK30_a_copied_ciphertext_of_one_person_given_as_a_label_is_stored_and_read_as_erased()
    {
        // [SCENARIO] PSK30: X, the stored label of an earlier command naming only P, as sources[0].label of (a) a command
        // naming only P, (b) a toy command that reads P's subject stream but seals nothing, (c) a proposal naming P that
        // waits and is approved: each commits; the label reads [erased] everywhere; on PostgreSQL [erased] is stored,
        // unsealed, and the reasons are sealed and read as written.
        await using var kernel = await StartAsync();
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var x = await CopiedAsync(kernel, TextAt.Label(0), "Mari Maasikas private.pdf", (PdData.P, Document));

        await UseCopiedAsync(kernel, [PdData.P], [], use => ($"Copied label ({use})", x), TextAt.Label(0), TextAt.Reason, "pd1:d:");
    }

    [Fact]
    public async Task PSK30_a_copied_ciphertext_of_two_people_given_as_a_label_is_stored_and_read_as_erased()
    {
        // [SCENARIO] PSK30: the same with a pd2: value for P and Q (the commands name P and Q).
        await using var kernel = await StartAsync();
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var x = await CopiedAsync(kernel, TextAt.Label(0), "Mari and Jaan private.pdf", (PdData.P, Document), (PdData.Q, Master));

        await UseCopiedAsync(kernel, [PdData.P], [PdData.Q], use => ($"Copied shared label ({use})", x), TextAt.Label(0), TextAt.Reason, "pd2:dm:");
    }

    [Fact]
    public async Task PSK30_a_copied_sealed_reason_of_an_in_process_caller_is_stored_and_read_as_erased()
    {
        // [SCENARIO] PSK30: the same with a copied sealed reason as the reason of an in-process caller (REST and MCP refuse
        // it, PSK27): each commits; the reason reads [erased] everywhere; the labels are sealed and read as written.
        await using var kernel = await StartAsync();
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var x = await CopiedAsync(kernel, TextAt.Reason, "Mari Maasikas asked for a refund", (PdData.P, Document));

        await UseCopiedAsync(kernel, [PdData.P], [], use => (x, $"Plain label ({use}).pdf"), TextAt.Reason, TextAt.Label(0), "pd1:d:");
    }

    // ---- PSK-P4, PSK-P5 -----------------------------------------------------------------------------------------------

    [Fact]
    public Task PSK_P4_a_text_reads_erased_exactly_when_one_of_its_people_is_erased_or_restricted() =>
        Check.SampleAsync(
            SharedKeyModel.Samples,
            async sample =>
            {
                // [SCENARIO] PSK-P4: random people, commands, proposals, erasures and restrictions; every read of every text
                // is [erased] exactly when one of its people is erased or restricted, else as written; no read and no
                // export returns pd1: or pd2:. (Both kernels alike: SharedKeyProvenancePostgresScenarios.)
                await using var kernel = await StartAsync();

                var observed = await SharedKeyModel.RunAsync(kernel, _clock, sample);

                Assert.Equal(SharedKeyModel.ExpectedReads(sample), observed.Reads);
                Assert.DoesNotContain(observed.ExportValues, IsSealed);
            },
            iter: Iterations,
            threads: 1);

    [Fact]
    public Task PSK_P5_simulate_equals_execute_and_a_simulation_writes_nothing_and_creates_no_key() =>
        Check.SampleAsync(
            SharedKeyModel.Samples,
            async sample =>
            {
                // [SCENARIO] PSK-P5 (design rule 3): for random group commands and proposals of random people with random
                // texts, the simulation decides as the execution (errors, level; steps when it commits), and leaves every
                // store and every key as it was.
                await using var kernel = await StartAsync();
                await SharedKeyModel.GivenPeopleAsync(kernel, _clock);
                foreach (var group in sample.Groups)
                {
                    var before = await WrittenAsync(kernel);
                    var keys = await SharedKeyModel.KeysAsync(kernel);

                    var simulated = await kernel.Kernel.SimulateAsync(group.Context, CommandPlan.Of(group.Command), Ct);

                    Assert.Equal(before, await WrittenAsync(kernel));
                    Assert.Equal(keys, await SharedKeyModel.KeysAsync(kernel));

                    var executed = await kernel.Kernel.ExecuteAsync(group.Context, CommandPlan.Of(group.Command), Ct);

                    Assert.Equal(executed.Succeeded, simulated.Succeeded);
                    Assert.Equal(Canon.Json(executed.Errors), Canon.Json(simulated.Errors));
                    Assert.Equal(executed.Policy?.Level, simulated.Policy?.Level);
                    if (!group.Proposal)
                    {
                        Assert.True(executed.Committed, Canon.Json(executed.Errors));
                        Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
                    }
                }
            },
            iter: Iterations,
            threads: 1);
}

public sealed class InMemorySharedKeyProvenanceScenarios() : SharedKeyProvenanceScenarios(new InMemorySharedKeyKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresSharedKeyProvenanceScenarios(PostgresServer server) : SharedKeyProvenanceScenarios(new PostgresSharedKeyKernelFactory(server))
{
    /// <summary>Every sample gets its own database, so the budget is small.</summary>
    protected override long Iterations => 3;
}

/// <summary>
/// The random scenarios of PSK-P4 and PSK-P5: four people; one to four group commands, each run by a person or proposed by
/// the agent (and left waiting), billing and noting random people with a random reason and maybe a label; each person
/// erased or not, during or after retention.
/// </summary>
public static class SharedKeyModel
{
    public static readonly Guid[] People = [PdData.P, PdData.Q, PdData.N, D4];

    /// <summary>One group command of a sample.</summary>
    /// <param name="CommandId">Its id: the same on both kernels.</param>
    /// <param name="Billed">Bit i: <see cref="People"/>[i] is billed (a journal party: document key).</param>
    /// <param name="Noted">Bit i: <see cref="People"/>[i] is noted (master data: master key); never also billed.</param>
    /// <param name="Proposal">True: the agent proposes it and it waits for approval.</param>
    /// <param name="Reason">The reason.</param>
    /// <param name="Label">The one source's label, or null for no source.</param>
    public sealed record Group(Guid CommandId, int Billed, int Noted, bool Proposal, string Reason, string? Label)
    {
        public PostGroup Command => new(CommandId, Pick(Billed), Pick(Noted));

        public string[] Labels => Label is null ? [] : [Label];

        public CommandContext Context => Proposal ? Bot(Reason, Labels) : Person(Reason, Labels);

        /// <summary>The indexes of the command's people.</summary>
        public IEnumerable<int> PeopleIndexes => Enumerable.Range(0, People.Length).Where(i => ((Billed | Noted) & (1 << i)) != 0);
    }

    /// <param name="Groups">The commands, in order.</param>
    /// <param name="Erasure">Per person: 0 not erased; 1 erased during retention (restricted); 2 erased after retention.</param>
    public sealed record Sample(Group[] Groups, int[] Erasure)
    {
        public override string ToString() =>
            string.Join("; ", Groups.Select(g => $"{(g.Proposal ? "proposal" : "command")} billed {g.Billed} noted {g.Noted} '{g.Reason}' '{g.Label}'"))
            + " | erasure " + string.Join(",", Erasure);
    }

    public sealed record Observation(string Reads, string ApprovalExports, IReadOnlyList<string> ExportValues);

    private static Guid[] Pick(int mask) => [.. People.Where((_, i) => (mask & (1 << i)) != 0)];

    private static string? Label(int kind, int index, int tag) => kind switch
    {
        0 => null,
        1 => $"Arve {index}-{tag}.pdf",
        _ => $"Õie Õunapuu {index}-{tag} <oie@example.test>",
    };

    public static Gen<Sample> Samples { get; } =
        Gen.Select(
                Gen.Select(Gen.Guid, Gen.Int[0, 15], Gen.Int[0, 15], Gen.Bool, Gen.Int[0, 2], Gen.Int[0, 9999]).Array[1, 4],
                Gen.Int[0, 2].Array[4])
            .Select(t => new Sample(
                [.. t.Item1.Select((g, i) => new Group(g.Item1, g.Item2, g.Item3 & ~g.Item2, g.Item4, $"Põhjus {i}: refund {g.Item6} for the group", Label(g.Item5, i, g.Item6)))],
                t.Item2));

    /// <summary>The four people registered and the approval rule set.</summary>
    public static async Task GivenPeopleAsync(SharedKeyKernel kernel, PdClock clock)
    {
        clock.Now = PdData.Nov5;
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ(), PdData.RegisterN(), RegisterD4());
        await kernel.Under.GivenAsync(PdData.Person(clock), ApprovalRule());
    }

    /// <summary>Every person's key status of both kinds.</summary>
    public static async Task<string> KeysAsync(SharedKeyKernel kernel)
    {
        var text = new StringBuilder();
        foreach (var person in People)
        {
            text.Append(person).Append(' ').Append(await kernel.Pd.KeyStatusAsync(person, Master)).Append(' ').AppendLine((await kernel.Pd.KeyStatusAsync(person, Document)).ToString());
        }

        return text.ToString();
    }

    /// <summary>Runs a sample: givens, the commands, the erasures; then reads every text and exports every person.</summary>
    public static async Task<Observation> RunAsync(SharedKeyKernel kernel, PdClock clock, Sample sample)
    {
        await GivenPeopleAsync(kernel, clock);
        var approvals = new Dictionary<Guid, (Guid ApprovalId, Guid RequestId)>();
        foreach (var group in sample.Groups)
        {
            if (group.Proposal)
            {
                approvals[group.CommandId] = await ProposeAsync(kernel, group.Command, group.Reason, group.Labels);
            }
            else
            {
                var result = await kernel.Kernel.ExecuteAsync(group.Context, CommandPlan.Of(group.Command), Ct);
                Assert.True(result.Committed, Canon.Json(result.Errors));
            }
        }

        await EraseAsync(kernel, clock, PdData.InRetention, [.. People.Where((_, i) => sample.Erasure[i] == 1)]);
        await EraseAsync(kernel, clock, PdData.ErasureDay, [.. People.Where((_, i) => sample.Erasure[i] == 2)]);

        var reads = new StringBuilder();
        for (var i = 0; i < sample.Groups.Length; i++)
        {
            var group = sample.Groups[i];
            var read = group.Proposal
                ? await ApprovalAsync(kernel, approvals[group.CommandId].ApprovalId, approvals[group.CommandId].RequestId)
                : await AuditAsync(kernel, group.CommandId);
            reads.Append(i).Append(": ").AppendLine(read);
        }

        var exports = new StringBuilder();
        var values = new List<string>();
        var asks = People.SelectMany(p => new[] { (Subjects: new[] { p }, Restricted: false), (Subjects: new[] { p }, Restricted: true) }).Append((Subjects: People, Restricted: true));
        foreach (var (subjects, restricted) in asks)
        {
            var document = await kernel.Pd.Export.ExportPersonalDataAsync(Ctx.Tenant, [.. subjects.Select(PdModule.Subject)], restricted, Ct);
            values.AddRange(document.Items.Select(i => i.Value));
            exports.Append("export ").Append(string.Join(",", subjects)).Append(restricted ? " with restricted" : "").AppendLine(":");
            foreach (var line in ApprovalItems(document))
            {
                exports.AppendLine(line);
            }
        }

        return new Observation(reads.ToString(), exports.ToString(), values);
    }

    /// <summary>What <see cref="RunAsync"/> must read: each text as written, or [erased] when one of its people is erased.</summary>
    public static string ExpectedReads(Sample sample)
    {
        var reads = new StringBuilder();
        for (var i = 0; i < sample.Groups.Length; i++)
        {
            var group = sample.Groups[i];
            var hidden = group.PeopleIndexes.Any(p => sample.Erasure[p] != 0);
            var shown = hidden ? Show(Erased, [.. group.Labels.Select(_ => Erased)]) : Show(group.Reason, group.Labels);
            reads.Append(i).Append(": ").AppendLine(group.Proposal ? Approval(shown) : shown);
        }

        return reads.ToString();
    }
}

/// <summary>
/// Spec docs/specs/provenance-shared-key.md (#811), the PostgreSQL scenarios: old nested rows beside new ones (PSK11), what
/// an old server leaves after deciding a new-form approval (PSK12), a lost key (PSK13), the fingerprints of a proposal
/// (PSK15), a rebuild (PSK18), size, key-store calls and time with many people (PSK20, PSK21, PSK23, PSK24), the schema
/// mark (PSK28), approvals waiting in the old form at the deploy (PSK29), a copied ciphertext sealed once more (PSK31),
/// damaged texts (PSK32), and both kernels reading and exporting alike (PSK-P4).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SharedKeyProvenancePostgresScenarios(PostgresServer server)
{
    private const string Reason7 = "Refund agreed with Mari and Jaan";
    private const string Label7a = "Mari Maasikas <mari@example.test>";
    private const string Label7b = "Jaan Tamm refund form.pdf";
    private const string Reason14 = "Mari and Jaan agreed to the refund by phone";
    private const string Label14 = "Call notes Mari Maasikas.txt";

    private readonly PdClock _clock = new();

    private Task<SharedKeyKernel> StartAsync()
    {
        _clock.Now = PdData.Nov5;
        return new PostgresSharedKeyKernelFactory(server).StartAsync(_clock);
    }

    private static string Cs(SharedKeyKernel kernel) => kernel.ConnectionString ?? throw new InvalidOperationException("A PostgreSQL kernel.");

    private static string Start(string? stored) => stored is null ? "(null)" : stored[..Math.Min(stored.Length, 12)] + "…";

    private static string Messages(Exception exception)
    {
        var text = new StringBuilder();
        for (Exception? e = exception; e is not null; e = e.InnerException)
        {
            text.AppendLine(e.Message);
        }

        return text.ToString();
    }

    [Fact]
    public async Task PSK11_old_nested_rows_read_as_written_beside_new_ones_and_hide_exactly_where_the_erased_person_is_one_of_their_people()
    {
        // [SCENARIO] PSK11: audit rows holding old nested texts for two and three people (as the code before #811 wrote
        // them), beside a pd2: and a one-person row. Read the page: all as written. Erase P, one of the three: read: [erased]
        // exactly where P is one of the text's people.
        await using var kernel = await StartAsync();
        var cs = Cs(kernel);
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ(), PdData.RegisterN());
        var two = (Command: new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]), Reason: "Old reason of Mari and Jaan", Label: "Old two.pdf");
        var three = (Command: new PostGroup(PdData.Id(), [PdData.P], [PdData.Q, PdData.N]), Reason: "Old reason of Mari, Jaan and Õie", Label: "Old three.pdf");
        var shared = (Command: new PostGroup(PdData.Id(), [PdData.Q], [PdData.N]), Reason: "New reason of Jaan and Õie", Label: "New two.pdf");
        var one = (Command: new PostGroup(PdData.Id(), [PdData.N], []), Reason: "Reason of Õie alone", Label: "One.pdf");
        foreach (var row in new[] { two, three, shared, one })
        {
            await kernel.Under.GivenAsync(Person(row.Reason, row.Label), row.Command);
        }

        await SharedKeyDb.WriteOldNestedAsync(cs, kernel.Keys, [StoredCopy.Audit(two.Command.CommandId)], [(TextAt.Reason, two.Reason), (TextAt.Label(0), two.Label)], (PdData.P, Document), (PdData.Q, Master));
        await SharedKeyDb.WriteOldNestedAsync(cs, kernel.Keys, [StoredCopy.Audit(three.Command.CommandId)], [(TextAt.Reason, three.Reason), (TextAt.Label(0), three.Label)], (PdData.P, Document), (PdData.Q, Master), (PdData.N, Master));
        var newRow = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(shared.Command.CommandId), TextAt.Reason);
        Assert.True(newRow?.StartsWith("pd2:dm:", StringComparison.Ordinal) == true, $"Given: a pd2: row, stored: {Start(newRow)}");
        Assert.StartsWith("pd1:d:", await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(one.Command.CommandId), TextAt.Reason) ?? "", StringComparison.Ordinal);

        await using var fresh = await kernel.RestartAsync();
        var page = await ActivityAsync(fresh);
        foreach (var row in new[] { two, three, shared, one })
        {
            Assert.Equal(Show(row.Reason, row.Label), page[row.Command.CommandId]);
        }

        await EraseAsync(fresh, _clock, PdData.ErasureDay, PdData.P);

        var after = await ActivityAsync(fresh);
        Assert.Equal(Show(Erased, Erased), after[two.Command.CommandId]);
        Assert.Equal(Show(Erased, Erased), after[three.Command.CommandId]);
        Assert.Equal(Show(shared.Reason, shared.Label), after[shared.Command.CommandId]);
        Assert.Equal(Show(one.Reason, one.Label), after[one.Command.CommandId]);
    }

    [Fact]
    public async Task PSK12_what_an_old_server_leaves_after_deciding_a_new_form_approval_reads_erased_never_ciphertext()
    {
        // [SCENARIO] PSK12 (decision 14): an old server decided a new-form approval of P and Q: the approval's state and the
        // audit row of the command it ran each hold the pd2: text sealed again in pd1: for P, then Q; the event as it was.
        // Read: [erased], [erased], as written; never a text starting pd1: or pd2:.
        await using var kernel = await StartAsync();
        var cs = Cs(kernel);
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var group = new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]);
        var (approvalId, requestId) = await ProposeAsync(kernel, group, Reason14, Label14);
        await ApproveAsync(kernel, _clock, approvalId);
        var stream = Approvals.Stream(Ctx.Company, approvalId);

        foreach (var copy in new[] { StoredCopy.State(stream), StoredCopy.Audit(group.CommandId) })
        {
            foreach (var text in new[] { TextAt.Reason, TextAt.Label(0) })
            {
                var stored = await SharedKeyDb.ReadAsync(cs, copy, text);
                Assert.True(stored?.StartsWith("pd2:", StringComparison.Ordinal) == true, $"Given: the new server stored {copy.Name} {text.MemberPath} as pd2:, stored: {Start(stored)}");
                await SharedKeyDb.WriteAsync(cs, copy, text, await OldNestedAsync(kernel.Keys, text.MemberPath, stored!, (PdData.P, Document), (PdData.Q, Master)));
            }
        }

        await using var fresh = await kernel.RestartAsync();
        Assert.Equal(Show(Erased, Erased), Show((await fresh.Under.StateAsync<ApprovalState>(stream))?.Provenance));
        Assert.Equal(Show(Erased, Erased), await AuditAsync(fresh, group.CommandId));
        var requested = (await fresh.Under.LogAsync()).Select(e => e.Event).OfType<ApprovalRequested>().Single(e => e.ApprovalId == approvalId);
        Assert.Equal(Show(Reason14, Label14), Show(requested.Provenance));
        Assert.Equal(Show(Reason14, Label14), await AuditAsync(fresh, requestId));
    }

    [Fact]
    public async Task PSK13_a_lost_key_reads_erased_in_an_audit_record_and_is_a_fault_in_an_approval_until_an_erasure_wins()
    {
        // [SCENARIO] PSK13: PSK7's first command and a waiting approval naming P and Q; both key rows of P deleted from the
        // key database, not erased. Read the audit record: [erased]; the approval: PersonalDataKeyMissingException. Then
        // erase Q: [erased] for both: erased wins over lost.
        await using var kernel = await StartAsync();
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var shared = new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]);
        await kernel.Under.GivenAsync(Person(Reason7, Label7a, Label7b), shared);
        var (approvalId, _) = await ProposeAsync(kernel, new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]), Reason14, Label14);
        var stream = Approvals.Stream(Ctx.Company, approvalId);
        var auditReason = await SharedKeyDb.ReadAsync(Cs(kernel), StoredCopy.Audit(shared.CommandId), TextAt.Reason) ?? "";
        var stateReason = await SharedKeyDb.ReadAsync(Cs(kernel), StoredCopy.State(stream), TextAt.Reason) ?? "";
        Assert.True(auditReason.StartsWith("pd2:dm:", StringComparison.Ordinal) && stateReason.StartsWith("pd2:dm:", StringComparison.Ordinal), $"Given PSK7: both stored as pd2:dm:…, stored: {Start(auditReason)} and {Start(stateReason)}");

        Assert.True(await SharedKeyDb.DeleteKeyRowsAsync(kernel.KeysConnectionString!, PdData.P) > 0, "The test must delete P's key rows.");
        Assert.Equal((PersonalDataKeyStatus.None, PersonalDataKeyStatus.None), (await kernel.Pd.KeyStatusAsync(PdData.P, Master), await kernel.Pd.KeyStatusAsync(PdData.P, Document)));

        await using var fresh = await kernel.RestartAsync();
        Assert.Equal(Show(Erased, Erased, Erased), await AuditAsync(fresh, shared.CommandId));
        await Assert.ThrowsAsync<PersonalDataKeyMissingException>(() => fresh.Under.StateAsync<ApprovalState>(stream));

        await EraseAsync(fresh, _clock, PdData.ErasureDay, PdData.Q);

        Assert.Equal(Show(Erased, Erased, Erased), await AuditAsync(fresh, shared.CommandId));
        Assert.Equal(Show(Erased, Erased), Show((await fresh.Under.StateAsync<ApprovalState>(stream))?.Provenance));
    }

    [Fact]
    public async Task PSK15_the_fingerprints_of_a_proposal_hold_no_randomness_and_no_hash_of_its_texts()
    {
        // [SCENARIO] PSK15: on two fresh databases sharing one key store, with the same ids, the fingerprint of
        // approval.request in command_log and of its plan in plan_log are equal, though the stored texts differ. (Decision
        // 7, "no hash of a person's text": a third database with another reason and label stores the same fingerprints.)
        Guid registerP = PdData.Id(), registerQ = PdData.Id(), rule = PdData.Id(), groupId = PdData.Id();
        _clock.Now = PdData.Nov5;
        await using var a = await PostgresSharedKeyKernelFactory.StartOnAsync(await server.CreateDatabaseAsync(), _clock, new InMemoryPersonalDataErasureLog());
        var shared = (a.Keys, a.KeysConnectionString!);
        await using var b = await PostgresSharedKeyKernelFactory.StartOnAsync(await server.CreateDatabaseAsync(), _clock, new InMemoryPersonalDataErasureLog(), keys: shared);
        await using var c = await PostgresSharedKeyKernelFactory.StartOnAsync(await server.CreateDatabaseAsync(), _clock, new InMemoryPersonalDataErasureLog(), keys: shared);
        var stored = new List<(string Command, string Plan, string Reason, string Label)>();
        foreach (var (kernel, reason, label) in new[] { (a, Reason14, Label14), (b, Reason14, Label14), (c, "Another reason altogether", "Another label.txt") })
        {
            await kernel.Under.GivenAsync(PdData.RegisterP(registerP), PdData.RegisterQ(registerQ));
            await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule(rule));
            await ProposeAsync(kernel, new PostGroup(groupId, [PdData.P], [PdData.Q]), reason, label);
            stored.Add(await FingerprintsAsync(Cs(kernel)));
        }

        Assert.Equal(stored[0].Command, stored[1].Command);
        Assert.Equal(stored[0].Plan, stored[1].Plan);
        Assert.True(stored[0].Reason.StartsWith("pd2:dm:", StringComparison.Ordinal), $"stored: {Start(stored[0].Reason)}");
        Assert.True(stored[1].Reason.StartsWith("pd2:dm:", StringComparison.Ordinal), $"stored: {Start(stored[1].Reason)}");
        Assert.NotEqual(stored[0].Reason, stored[1].Reason);
        Assert.NotEqual(stored[0].Label, stored[1].Label);
        Assert.Equal(stored[0].Command, stored[2].Command);
        Assert.Equal(stored[0].Plan, stored[2].Plan);
    }

    /// <summary>The fingerprints of the database's only approval.request (command_log and its plan's plan_log row) and its stored texts.</summary>
    private static async Task<(string Command, string Plan, string Reason, string Label)> FingerprintsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT c.fingerprint, p.fingerprint, c.command #>> '{provenance,reason}', c.command #>> '{provenance,sources,0,label}' "
            + "FROM command_log c JOIN plan_log p ON p.plan_id = c.plan_id WHERE c.contract_name = 'approval.request'",
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct), "One approval.request in command_log, with its plan in plan_log.");
        var row = (Text(reader.GetValue(0)), Text(reader.GetValue(1)), reader.GetString(2), reader.GetString(3));
        Assert.False(await reader.ReadAsync(Ct), "Only one approval.request.");
        return row;

        static string Text(object value) => value is byte[] bytes ? Convert.ToHexString(bytes) : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!;
    }

    [Fact]
    public async Task PSK18_a_rebuild_keeps_the_log_and_audit_bytes_and_rebuilds_a_waiting_approval_to_the_same_values()
    {
        // [SCENARIO] PSK18: PSK14 waiting; RebuildProjectionsAsync; then the same after Q's erasure: event, audit_record and
        // command_log bytes unchanged; the state equals the one before on opened values, then reads [erased].
        await using var kernel = await StartAsync();
        var cs = Cs(kernel);
        var rebuild = ((PostgresUnderTest)kernel.Under).Inner;
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var (approvalId, _) = await ProposeAsync(kernel, new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]), Reason14, Label14);
        var stream = Approvals.Stream(Ctx.Company, approvalId);
        var state = Canon.Json(await kernel.Under.StateAsync<ApprovalState>(stream));
        var kept = await SharedKeyDb.TablesAsync(cs, "event", "audit_record", "command_log");

        await rebuild.RebuildProjectionsAsync(Ct);

        Assert.Equal(kept, await SharedKeyDb.TablesAsync(cs, "event", "audit_record", "command_log"));
        Assert.Equal(state, Canon.Json(await kernel.Under.StateAsync<ApprovalState>(stream)));
        Assert.Equal(Show(Reason14, Label14), Show((await kernel.Under.StateAsync<ApprovalState>(stream))?.Provenance));
        var rebuilt = await SharedKeyDb.ReadAsync(cs, StoredCopy.State(stream), TextAt.Reason);
        Assert.True(rebuilt?.StartsWith("pd2:dm:", StringComparison.Ordinal) == true, $"The rebuilt state is sealed again: {Start(rebuilt)}");

        await EraseAsync(kernel, _clock, PdData.ErasureDay, PdData.Q);
        kept = await SharedKeyDb.TablesAsync(cs, "event", "audit_record", "command_log");

        await rebuild.RebuildProjectionsAsync(Ct);

        Assert.Equal(kept, await SharedKeyDb.TablesAsync(cs, "event", "audit_record", "command_log"));
        Assert.Equal(Show(Erased, Erased), Show((await kernel.Under.StateAsync<ApprovalState>(stream))?.Provenance));
    }

    [Fact]
    public async Task PSK20_a_reason_of_a_thousand_people_has_its_size_two_key_store_calls_and_hides_after_one_erasure()
    {
        // [SCENARIO] PSK20: 1,000 registered people; simulate, then execute post-group billing all with R100; a fresh kernel
        // reads its audit record; one person is erased; read. Both succeed alike; the stored reason has exactly 65,177
        // characters; execute sends at most 2 commands to the key database, the read at most 2; each takes under 20
        // seconds; the reason reads as written, then [erased].
        await using var kernel = await StartAsync();
        var cs = Cs(kernel);
        var people = Enumerable.Range(1, 1000).Select(Person).ToArray();
        Guid[] check = [Person(2001), Person(2002)];
        await RegisterAsync(kernel, people.Concat(check));
        await RequireSharedFormAsync(kernel, check[0], check[1]);
        var group = new PostGroup(PdData.Id(), people, []);

        var simulated = await kernel.Kernel.SimulateAsync(Person(R100), CommandPlan.Of(group), Ct);
        using var counter = new DatabaseCommandCounter(kernel.KeysConnectionString!);
        var timer = Stopwatch.StartNew();
        var executed = await kernel.Kernel.ExecuteAsync(Person(R100), CommandPlan.Of(group), Ct);
        var (executeTime, executeTrips) = (timer.Elapsed, counter.Count);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
        var stored = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(group.CommandId), TextAt.Reason) ?? "";
        Assert.Equal(65_177, stored.Length);
        Assert.StartsWith("pd2:" + new string('d', 1000) + ":", stored, StringComparison.Ordinal);
        Assert.True(executeTrips <= 2, $"Executing a text of 1,000 people sent {executeTrips} commands to the key database.");
        Assert.True(executeTime < TimeSpan.FromSeconds(20), $"Executing took {executeTime}.");

        await using var fresh = await kernel.RestartAsync();
        counter.Reset();
        timer.Restart();
        var read = await AuditAsync(fresh, group.CommandId);
        var (readTime, readTrips) = (timer.Elapsed, counter.Count);

        Assert.Equal(Show(R100), read);
        Assert.True(readTrips <= 2, $"Reading the audit record sent {readTrips} commands to the key database.");
        Assert.True(readTime < TimeSpan.FromSeconds(20), $"Reading took {readTime}.");

        await EraseAsync(fresh, _clock, PdData.ErasureDay, people[500]);

        Assert.Equal(Show(Erased), await AuditAsync(fresh, group.CommandId));
    }

    [Fact]
    public async Task PSK21_an_approval_of_three_hundred_people_is_proposed_read_and_approved_with_two_key_store_calls_each()
    {
        // [SCENARIO] PSK21: 300 people; post-group billing all with R100, held for approval. Propose; then, each on a
        // freshly started kernel: read the approval's state; read its event; approve. Each of the five copies has 19,677
        // characters; at most 2 commands to the key database for proposing, for each read and for approving; it commits.
        await using var kernel = await StartAsync();
        var cs = Cs(kernel);
        var people = Enumerable.Range(1, 300).Select(Person).ToArray();
        Guid[] check = [Person(2001), Person(2002)];
        await RegisterAsync(kernel, people.Concat(check));
        await RequireSharedFormAsync(kernel, check[0], check[1]);
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var group = new PostGroup(PdData.Id(), people, []);
        using var counter = new DatabaseCommandCounter(kernel.KeysConnectionString!);

        var (approvalId, requestId) = await ProposeAsync(kernel, group, R100);
        var proposeTrips = counter.Count;

        var stream = Approvals.Stream(Ctx.Company, approvalId);
        foreach (var copy in StoredCopy.OfApproval(requestId, stream))
        {
            var stored = await SharedKeyDb.ReadAsync(cs, copy, TextAt.Reason);
            Assert.True(stored?.Length == 19_677, $"{copy.Name}: {stored?.Length} characters, starting {Start(stored)}");
        }

        int stateTrips, eventTrips, approveTrips;
        await using (var fresh = await kernel.RestartAsync())
        {
            counter.Reset();
            var state = await fresh.Under.StateAsync<ApprovalState>(stream);
            stateTrips = counter.Count;
            Assert.Equal(Show(R100), Show(state?.Provenance));
        }

        await using (var fresh = await kernel.RestartAsync())
        {
            counter.Reset();
            var events = await ((PostgresUnderTest)fresh.Under).Inner.ReadStreamAsync(Ctx.Tenant, stream, Ct);
            eventTrips = counter.Count;
            Assert.Equal(Show(R100), Show(events.Select(e => e.Event).OfType<ApprovalRequested>().Single().Provenance));
        }

        await using (var fresh = await kernel.RestartAsync())
        {
            counter.Reset();
            var approved = await fresh.Kernel.ExecuteAsync(Cy(_clock), CommandPlan.Of(new ApproveApproval(PdData.Id(), approvalId)), Ct);
            approveTrips = counter.Count;
            Assert.True(approved.Committed, Canon.Json(approved.Errors));
            Assert.Equal(Show(R100), await AuditAsync(fresh, group.CommandId));
        }

        Assert.True(proposeTrips <= 2, $"Proposing sent {proposeTrips} commands to the key database.");
        Assert.True(stateTrips <= 2, $"Reading the state sent {stateTrips} commands to the key database.");
        Assert.True(eventTrips <= 2, $"Reading the event sent {eventTrips} commands to the key database.");
        Assert.True(approveTrips <= 2, $"Approving sent {approveTrips} commands to the key database.");
    }

    [Fact]
    public async Task PSK23_a_fresh_kernel_reads_a_page_of_fifty_reasons_of_ten_people_each_with_two_key_store_calls()
    {
        // [SCENARIO] PSK23: 50 commands, each naming 10 people; a fresh kernel reads the activity log, limit 50: all reasons
        // as written; at most 2 commands to the key database.
        await using var kernel = await StartAsync();
        var people = Enumerable.Range(1, 500).Select(Person).ToArray();
        await RegisterAsync(kernel, people);
        var expected = new Dictionary<Guid, string>();
        for (var i = 0; i < 50; i++)
        {
            var group = new PostGroup(PdData.Id(), people[(i * 10)..((i * 10) + 10)], []);
            var reason = $"Refund {i} agreed with ten people";
            await kernel.Under.GivenAsync(Person(reason), group);
            expected[group.CommandId] = Show(reason);
        }

        await using var fresh = await kernel.RestartAsync();
        using var counter = new DatabaseCommandCounter(kernel.KeysConnectionString!);
        var page = await ActivityAsync(fresh, 50);
        var trips = counter.Count;

        Assert.Equal(expected.OrderBy(e => e.Key), page.OrderBy(e => e.Key));
        Assert.True(trips <= 2, $"A page of 50 texts of 10 people each sent {trips} commands to the key database.");
    }

    [Fact]
    public async Task PSK24_a_journal_party_gets_a_document_key_only_with_a_text_and_the_commit_creates_the_keys_in_one_call()
    {
        // [SCENARIO] PSK24: a person without a document key; post-group billing them without a reason: no document key; then
        // with one: one, created in the commit's single call. (The same for ten people at once, so "single" is not
        // trivially one: decision 13, "SealsOf of each step that has a text joins the keys created in one call".)
        await using var kernel = await StartAsync();
        var ten = Enumerable.Range(1, 10).Select(Person).ToArray();
        await kernel.Under.GivenAsync(PdData.RegisterP());
        await RegisterAsync(kernel, ten);
        using var counter = new DatabaseCommandCounter(kernel.KeysConnectionString!);

        var silent = await kernel.Kernel.ExecuteAsync(TestContexts.WithoutReason(Ctx), CommandPlan.Of(new PostGroup(PdData.Id(), [PdData.P], [])), Ct);

        Assert.True(silent.Committed, Canon.Json(silent.Errors));
        Assert.Equal(PersonalDataKeyStatus.None, await kernel.Pd.KeyStatusAsync(PdData.P, Document));

        counter.Reset();
        var withReason = await kernel.Kernel.ExecuteAsync(Person("Refund to Mari"), CommandPlan.Of(new PostGroup(PdData.Id(), [PdData.P], [])), Ct);
        var oneTrips = counter.Count;

        Assert.True(withReason.Committed, Canon.Json(withReason.Errors));
        Assert.Equal(PersonalDataKeyStatus.Active, await kernel.Pd.KeyStatusAsync(PdData.P, Document));
        Assert.True(oneTrips <= 2, $"Creating P's document key took {oneTrips} commands to the key database.");

        counter.Reset();
        var forTen = await kernel.Kernel.ExecuteAsync(Person("Refund to ten people"), CommandPlan.Of(new PostGroup(PdData.Id(), ten, [])), Ct);
        var tenTrips = counter.Count;

        Assert.True(forTen.Committed, Canon.Json(forTen.Errors));
        foreach (var person in ten)
        {
            Assert.Equal(PersonalDataKeyStatus.Active, await kernel.Pd.KeyStatusAsync(person, Document));
        }

        Assert.True(tenTrips <= 2, $"Creating ten document keys took {tenTrips} commands to the key database.");
    }

    [Fact]
    public async Task PSK28_schema_21_marks_the_database_without_changing_a_column_or_row_and_an_older_kernel_refuses_it()
    {
        // [SCENARIO] PSK28: a database at schema 20 with data; start the new kernel: schema 21, no table's columns and no
        // row changed; then, as an older kernel sees it, start on a database one version ahead of the kernel: refused
        // ("newer than this kernel"), nothing written. Schema 21 is only a mark, so a database written by this kernel with
        // the mark taken away is a database at schema 20 with data.
        const int Before = 20;
        const int Mark = 21;
        const string VersionTable = "public.kernel_schema_version ";
        var cs = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        var group = new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]);
        _clock.Now = PdData.Nov5;
        await using (var writer = await PostgresSharedKeyKernelFactory.StartOnAsync(cs, _clock, log))
        {
            await writer.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
            await writer.Under.GivenAsync(Person(Reason7, Label7a), group);
        }

        await SharedKeyDb.ExecuteAsReplicaAsync(cs, "DELETE FROM kernel_schema_version");
        await SharedKeyDb.ExecuteAsReplicaAsync(cs, "INSERT INTO kernel_schema_version (version) VALUES (@v)", ("v", Before));
        await SharedKeyDb.ExecuteAsReplicaAsync(cs, "COMMENT ON COLUMN audit_record.provenance IS NULL");
        var columns = await SharedKeyDb.ColumnsAsync(cs);
        var rows = WithoutVersion(await SharedKeyDb.TablesAsync(cs));

        await using (var dataSource = NpgsqlDataSource.Create(cs))
        {
            await KernelSchema.MigrateToAsync(dataSource, Mark, Ct);
            Assert.Equal(Mark, await KernelSchema.InstalledVersionAsync(dataSource, Ct));
        }

        Assert.Equal(columns, await SharedKeyDb.ColumnsAsync(cs));
        Assert.Equal(rows, WithoutVersion(await SharedKeyDb.TablesAsync(cs)));
        var comment = (string?)await SharedKeyDb.ScalarAsync(cs, "SELECT col_description('audit_record'::regclass, (SELECT attnum FROM pg_attribute WHERE attrelid = 'audit_record'::regclass AND attname = 'provenance'))");
        Assert.True(comment?.Contains("pd1", StringComparison.Ordinal) == true && comment.Contains("pd2", StringComparison.Ordinal), $"The mark names the two forms: '{comment}'");
        await using (var kernel = await PostgresSharedKeyKernelFactory.StartOnAsync(cs, _clock, log))
        {
            Assert.Equal(Show(Reason7, Label7a), await AuditAsync(kernel, group.CommandId));
        }

        Assert.Equal(rows, WithoutVersion(await SharedKeyDb.TablesAsync(cs)));

        await SharedKeyDb.ExecuteAsReplicaAsync(cs, "DELETE FROM kernel_schema_version");
        await SharedKeyDb.ExecuteAsReplicaAsync(cs, "INSERT INTO kernel_schema_version (version) VALUES (@v)", ("v", KernelSchema.CurrentVersion + 1));
        var ahead = await SharedKeyDb.TablesAsync(cs);

        var refused = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var older = await PostgresSharedKeyKernelFactory.StartOnAsync(cs, _clock, log);
            await older.Under.LogAsync();
        });

        Assert.Contains("newer than this kernel", Messages(refused), StringComparison.Ordinal);
        Assert.Equal(ahead, await SharedKeyDb.TablesAsync(cs));
        Assert.Equal(columns, await SharedKeyDb.ColumnsAsync(cs));

        static string WithoutVersion(string tables) => string.Join('\n', tables.Split('\n').Where(line => !line.StartsWith(VersionTable, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task PSK29_approvals_waiting_in_the_old_form_at_the_deploy_are_read_decided_and_erased_as_before()
    {
        // [SCENARIO] PSK29: two approvals waiting, each naming P (billed) and Q (noted) with a reason and a label, all copies
        // in the old nested form. Start the new kernel; read both states, events and audit records; Cy approves one and
        // rejects the other; read; erase Q; read. As written before and after the decisions; the approved command commits
        // with the stored reason in its audit record, in the new form; both states now in the new form, both events still
        // in the old; after the erasure every one of them reads [erased].
        await using var old = await StartAsync();
        var cs = Cs(old);
        await old.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ());
        await old.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var a = (Command: new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]), Reason: "Mari and Jaan asked before the release", Label: "Old call A.txt");
        var b = (Command: new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]), Reason: "Jaan asked for Mari before the release", Label: "Old call B.txt");
        var (aId, aRequest) = await ProposeAsync(old, a.Command, a.Reason, a.Label);
        var (bId, bRequest) = await ProposeAsync(old, b.Command, b.Reason, b.Label);
        foreach (var (id, request, reason, label) in new[] { (aId, aRequest, a.Reason, a.Label), (bId, bRequest, b.Reason, b.Label) })
        {
            await SharedKeyDb.WriteOldNestedAsync(cs, old.Keys, StoredCopy.OfApproval(request, Approvals.Stream(Ctx.Company, id)), [(TextAt.Reason, reason), (TextAt.Label(0), label)], (PdData.P, Document), (PdData.Q, Master));
        }

        await using var kernel = await old.RestartAsync();
        Assert.Equal(Approval(Show(a.Reason, a.Label)), await ApprovalAsync(kernel, aId, aRequest));
        Assert.Equal(Approval(Show(b.Reason, b.Label)), await ApprovalAsync(kernel, bId, bRequest));

        await ApproveAsync(kernel, _clock, aId);
        var rejected = await kernel.Kernel.ExecuteAsync(Cy(_clock), CommandPlan.Of(new RejectApproval(PdData.Id(), bId, RejectionReason.NotNeeded)), Ct);
        Assert.True(rejected.Committed, Canon.Json(rejected.Errors));

        Assert.Equal(Approval(Show(a.Reason, a.Label)), await ApprovalAsync(kernel, aId, aRequest));
        Assert.Equal(Approval(Show(b.Reason, b.Label)), await ApprovalAsync(kernel, bId, bRequest));
        Assert.Equal(ApprovalStatus.Approved, (await kernel.Under.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, aId)))?.Status);
        Assert.Equal(ApprovalStatus.Rejected, (await kernel.Under.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, bId)))?.Status);
        Assert.Equal(Show(a.Reason, a.Label), await AuditAsync(kernel, a.Command.CommandId));
        Assert.Empty(await kernel.Under.History.FindAuditAsync(Ctx.Tenant, [b.Command.CommandId], Ct));
        foreach (var text in new[] { TextAt.Reason, TextAt.Label(0) })
        {
            var ran = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(a.Command.CommandId), text);
            Assert.True(ran?.StartsWith("pd2:dm:", StringComparison.Ordinal) == true, $"The approved command's audit record {text.MemberPath} is in the new form: {Start(ran)}");
            foreach (var id in new[] { aId, bId })
            {
                var state = await SharedKeyDb.ReadAsync(cs, StoredCopy.State(Approvals.Stream(Ctx.Company, id)), text);
                Assert.True(state?.StartsWith("pd2:dm:", StringComparison.Ordinal) == true, $"The decided state's {text.MemberPath} is in the new form: {Start(state)}");
                var requested = await SharedKeyDb.ReadAsync(cs, StoredCopy.Event(Approvals.Stream(Ctx.Company, id)), text);
                Assert.True(requested?.StartsWith("pd1:", StringComparison.Ordinal) == true, $"The event's {text.MemberPath} keeps the old form: {Start(requested)}");
            }
        }

        await EraseAsync(kernel, _clock, PdData.ErasureDay, PdData.Q);

        Assert.Equal(Approval(Show(Erased, Erased)), await ApprovalAsync(kernel, aId, aRequest));
        Assert.Equal(Approval(Show(Erased, Erased)), await ApprovalAsync(kernel, bId, bRequest));
        Assert.Equal(Show(Erased, Erased), await AuditAsync(kernel, a.Command.CommandId));
    }

    [Fact]
    public async Task PSK31_a_copied_ciphertext_an_old_server_sealed_once_more_for_the_same_person_reads_erased()
    {
        // [SCENARIO] PSK31: a row an old server stored for (a) of PSK30: X sealed once more for P. Read: [erased] (before
        // #811 it read as the text behind X: each person opens at most one layer now).
        await using var kernel = await StartAsync();
        var cs = Cs(kernel);
        await kernel.Under.GivenAsync(PdData.RegisterP());
        var earlier = new PostGroup(PdData.Id(), [PdData.P], []);
        await kernel.Under.GivenAsync(Person("Earlier refund to Mari", "Mari Maasikas private.pdf"), earlier);
        var x = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(earlier.CommandId), TextAt.Label(0)) ?? "";
        Assert.StartsWith("pd1:d:", x, StringComparison.Ordinal);
        var copied = new PostGroup(PdData.Id(), [PdData.P], []);
        await kernel.Under.GivenAsync(Person("Refund with a copied label", "Placeholder.pdf"), copied);
        var once = PersonalDataCipher.Seal(await KeyAsync(kernel.Keys, PdData.P, Document), Document, PdModule.Subject(PdData.P), TextAt.Label(0).MemberPath, x);
        await SharedKeyDb.WriteAsync(cs, StoredCopy.Audit(copied.CommandId), TextAt.Label(0), once);

        await using var fresh = await kernel.RestartAsync();

        Assert.Equal(Show("Refund with a copied label", Erased), await AuditAsync(fresh, copied.CommandId));
        Assert.Equal(Show("Earlier refund to Mari", "Mari Maasikas private.pdf"), await AuditAsync(fresh, earlier.CommandId));
    }

    [Fact]
    public async Task PSK31_a_ciphertext_pasted_as_the_reason_of_an_old_approval_that_names_nobody_reads_erased()
    {
        // [SCENARIO] PSK31, with an empty list (review of #866): an approval an old server stored before decision 3 refused a
        // sealed reason. Its proposal names nobody, so its list (provenanceSealedFor) is empty and its texts were stored as
        // written, the reason being X, P's pd1: ciphertext pasted in. Read every copy: the reason [erased], never X; the
        // label as written.
        await using var kernel = await StartAsync();
        var cs = Cs(kernel);
        await kernel.Under.GivenAsync(PdData.RegisterP());
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var earlier = new PostGroup(PdData.Id(), [PdData.P], []);
        await kernel.Under.GivenAsync(Person("Earlier refund to Mari", "Mari Maasikas private.pdf"), earlier);
        var x = await SharedKeyDb.ReadAsync(cs, StoredCopy.Audit(earlier.CommandId), TextAt.Reason) ?? "";
        Assert.StartsWith("pd1:d:", x, StringComparison.Ordinal);
        var nobody = new PostGroup(PdData.Id(), [], []);
        var (approvalId, requestId) = await ProposeAsync(kernel, nobody, "Reason replaced below", "Plain label.pdf");
        foreach (var copy in StoredCopy.OfApproval(requestId, Approvals.Stream(Ctx.Company, approvalId)))
        {
            Assert.True(await SharedKeyDb.ReadAsync(cs, copy, TextAt.Reason) == "Reason replaced below", $"Given: {copy.Name} keeps the reason as written (the proposal names nobody).");
            await SharedKeyDb.WriteAsync(cs, copy, TextAt.Reason, x);
        }

        await using var fresh = await kernel.RestartAsync();

        Assert.Equal(Approval(Show(Erased, "Plain label.pdf")), await ApprovalAsync(fresh, approvalId, requestId));
        Assert.Equal(Show("Earlier refund to Mari", "Mari Maasikas private.pdf"), await AuditAsync(fresh, earlier.CommandId));
    }

    [Fact]
    public async Task PSK32_a_damaged_shared_text_reads_erased_in_an_audit_record_and_is_a_fault_in_a_waiting_approval()
    {
        // [SCENARIO] PSK32: a pd2: text of P and Q with one changed character in the body; one whose letters are dd where
        // the list says d, m; one with three letters for two people. Read it in an audit record: [erased]; in a waiting
        // approval: PersonalDataKeyMissingException.
        await using var kernel = await StartAsync();
        var cs = Cs(kernel);
        await kernel.Under.GivenAsync(PdData.RegisterP(), PdData.RegisterQ(), PdData.RegisterN());
        await kernel.Under.GivenAsync(PdData.Person(_clock), ApprovalRule());
        var shared = new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]);
        await kernel.Under.GivenAsync(Person(Reason7, Label7a, Label7b), shared);
        var (approvalId, _) = await ProposeAsync(kernel, new PostGroup(PdData.Id(), [PdData.P], [PdData.Q]), Reason14, Label14);
        var stream = Approvals.Stream(Ctx.Company, approvalId);
        var audit = StoredCopy.Audit(shared.CommandId);
        var state = StoredCopy.State(stream);
        var auditReason = await SharedKeyDb.ReadAsync(cs, audit, TextAt.Reason) ?? "";
        var stateReason = await SharedKeyDb.ReadAsync(cs, state, TextAt.Reason) ?? "";
        Assert.True(auditReason.StartsWith("pd2:dm:", StringComparison.Ordinal) && stateReason.StartsWith("pd2:dm:", StringComparison.Ordinal), $"Given: both stored as pd2:dm:…, stored: {Start(auditReason)} and {Start(stateReason)}");

        var damages = new (string Name, Func<string, Task<string>> Damage)[]
        {
            ("one changed character in the body", stored => Task.FromResult(WithBodyChanged(stored))),
            ("letters dd where the list says d, m", stored => Task.FromResult("pd2:dd:" + stored["pd2:dm:".Length..])),
            ("three letters for two people", _ => SharedFormAsync(kernel.Keys, TextAt.Reason.MemberPath, "A text of three people", (PdData.P, Document), (PdData.Q, Master), (PdData.N, Document))),
        };
        foreach (var (name, damage) in damages)
        {
            await SharedKeyDb.WriteAsync(cs, audit, TextAt.Reason, await damage(auditReason));
            await SharedKeyDb.WriteAsync(cs, state, TextAt.Reason, await damage(stateReason));
            await using var fresh = await kernel.RestartAsync();

            var read = await AuditAsync(fresh, shared.CommandId);
            Assert.True(read == Show(Erased, Label7a, Label7b), $"{name}: the audit record reads {read}");
            var fault = await Record.ExceptionAsync(() => fresh.Under.StateAsync<ApprovalState>(stream));
            Assert.True(fault is PersonalDataKeyMissingException, $"{name}: the approval must be a fault (PersonalDataKeyMissingException), got {fault?.GetType().Name ?? "a read"}.");
        }

        static string WithBodyChanged(string stored)
        {
            var parts = stored.Split(':');
            var body = (parts[2][0] == 'A' ? "B" : "A") + parts[2][1..];
            return $"pd2:{parts[1]}:{body}:{parts[3]}";
        }
    }

    [Fact]
    public Task PSK_P4_both_kernels_read_and_export_the_same() =>
        Check.SampleAsync(
            SharedKeyModel.Samples,
            async sample =>
            {
                // [SCENARIO] PSK-P4: the same random scenario on both kernels (the same ids) reads every text the same and
                // exports every approval text the same, for each person alone, with and without restricted data, and for
                // all of them with restricted data.
                var memoryClock = new PdClock();
                var postgresClock = new PdClock();
                await using var memory = await new InMemorySharedKeyKernelFactory().StartAsync(memoryClock);
                await using var postgres = await new PostgresSharedKeyKernelFactory(server).StartAsync(postgresClock);

                var inMemory = await SharedKeyModel.RunAsync(memory, memoryClock, sample);
                var onPostgres = await SharedKeyModel.RunAsync(postgres, postgresClock, sample);

                Assert.Equal(inMemory.Reads, onPostgres.Reads);
                Assert.Equal(inMemory.ApprovalExports, onPostgres.ApprovalExports);
            },
            iter: 3,
            threads: 1);
}
