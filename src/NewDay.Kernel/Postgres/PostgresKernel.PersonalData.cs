using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// Personal data on the PostgreSQL kernel (spec docs/specs/slice-4/personal-data.md, ADR 0024): the keys a commit seals
/// with, which commands named which subject, the erasure log (header, pending entries, the head this database last
/// wrote, its check and replay at start), the list index entries of erased subjects, export, resolution and maintenance.
/// </summary>
public sealed partial class PostgresKernel
{
    /// <summary>The system actor the kernel's own personal-data commands run as.</summary>
    private static readonly Actor KernelActor = new("kernel", ActorKind.System);

    /// <inheritdoc />
    public async Task<PersonalDataExportDocument> ExportPersonalDataAsync(TenantId tenant, IReadOnlyList<PersonalDataSubject> subjects, bool includeRestricted = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        var wanted = subjects.ToHashSet();
        var keyring = _personal.Keyring(tenant);
        var items = new HashSet<PersonalDataItem>();
        void Add(string json, Type type, string source, string location, long? version, string contract, DateTimeOffset? at = null)
        {
            if (!PersonalDataInventory.Holds(type))
            {
                return;
            }

            var texts = new List<PersonalText>();
            var shared = new List<SharedPersonalText>();
            PersonalDataInventory.Walk(
                JsonNode.Parse(json),
                type,
                text =>
                {
                    texts.Add(text);
                    return null;
                },
                text =>
                {
                    shared.Add(text);
                    return null;
                });
            foreach (var text in texts)
            {
                if (!wanted.Contains(text.Subject) || text.Value == ErasedPersonalData.Placeholder)
                {
                    continue;
                }

                var opened = keyring.Open(text, includeRestricted, out var restricted) ?? text.Value;
                if (opened != ErasedPersonalData.Placeholder)
                {
                    items.Add(new PersonalDataItem(text.Subject, source, location, version, contract, text.Path, opened, restricted));
                }
            }

            foreach (var text in shared)
            {
                AddShared(text, source, location, version, contract, at);
            }
        }

        // A provenance text of several people (spec provenance-shared-key decision 10): listed for each exported person it is
        // sealed for when everyone's share opens; a restricted person's only with restricted data and when that person is
        // exported too; marked restricted when any of its people is.
        void AddShared(SharedPersonalText text, string source, string location, long? version, string contract, DateTimeOffset? at)
        {
            if (!text.People.Any(p => wanted.Contains(p.Subject)))
            {
                return;
            }

            var opened = keyring.OpenShared(text, includeRestricted ? wanted : null, out var restricted, out var people);
            if (opened == ErasedPersonalData.Placeholder)
            {
                // An ordinary read of an audit record shows [erased] here (decision 6). An export does not leave a text out
                // unsaid: when nobody it can be sealed for is erased, the key is lost (PD106).
                if (people.Count == 0 && !keyring.AnyErased(text.People.Select(p => p.Subject)))
                {
                    throw new PersonalDataKeyMissingException($"The text at '{text.Path}' of {contract} {location} does not open although nobody it can be sealed for is erased; restore the key store.");
                }

                return;
            }

            foreach (var subject in people.Where(wanted.Contains).Distinct())
            {
                items.Add(new PersonalDataItem(subject, source, location, version, contract, text.Path, ProvenanceText.WithoutNul(opened), restricted, at));
            }
        }

        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in wanted.Select(s => s.Id.ToString("D")).Distinct(StringComparer.Ordinal))
        {
            // Only rows that hold the subject's id (the subject member is plaintext) can hold its sealed data.
            var versions = (await Sql.QueryAsync(
                connection,
                null,
                [
                    Sql.Command("SELECT category, key, version, state::text FROM record_version WHERE strpos(state::text, $1) > 0 ORDER BY id", id),
                    Sql.Command("SELECT command_id, command_name, command::text, committed_at FROM audit_record WHERE strpos(command::text, $1) > 0 ORDER BY id", id),
                ],
                cancellationToken).ConfigureAwait(false));
            foreach (var row in versions[0])
            {
                var record = new StreamId((string)row[0]!, (string)row[1]!);
                if (Catalog.StateType(record.Category) is { } type)
                {
                    Add((string)row[3]!, type, PersonalDataSources.Record, record.ToString(), (long)row[2]!, record.Category);
                }
            }

            foreach (var (recorded, json, type) in await _events.ReadStoredContainingAsync(connection, id, cancellationToken).ConfigureAwait(false))
            {
                Add(json, type, PersonalDataSources.Event, recorded.Stream.ToString(), recorded.Version, recorded.ContractName);
            }

            foreach (var row in versions[1])
            {
                if (Catalog.CommandType((string)row[1]!) is { } type)
                {
                    Add((string)row[2]!, type, PersonalDataSources.Command, ((Guid)row[0]!).ToString("D"), null, (string)row[1]!, new DateTimeOffset((DateTime)row[3]!));
                }
            }
        }

        // Every other command's reason and labels, from its audit record (PD101): sealed for people its step read, so only
        // rows whose reads name an exported person's subject stream; a sealed text starts with pd1: or pd2:.
        await using var command = Sql.Statement(
            connection,
            null,
            """
            SELECT command_id, command_name, committed_at, provenance::text, reads::text FROM audit_record
            WHERE strpos(provenance::text, '"pd') > 0 AND command_name <> $2 AND tenant = $3
              AND EXISTS (SELECT 1 FROM unnest($1::text[]) AS named(subject) WHERE strpos(reads::text, named.subject) > 0)
            ORDER BY id
            """,
            wanted.Select(s => s.ToString()).ToArray(),
            ProvenanceSealing.CarrierCommand,
            tenant.Value);
        var reasons = new List<(SharedPersonalText Text, Guid CommandId, string Name, DateTimeOffset At)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var candidates = ProvenanceSealing.Subjects(Json<StoredRead[]>(reader.GetString(4)).Select(r => r.ToRead()));
                if (!candidates.Any(wanted.Contains))
                {
                    continue;
                }

                PersonalTextHolder[] people = [.. candidates.Select(c => new PersonalTextHolder(c, null))];
                foreach (var (path, text) in ProvenanceSealing.Texts(Json<Provenance>(reader.GetString(3))).Where(t => ProvenanceSealing.HasSealedForm(t.Text)))
                {
                    reasons.Add((new SharedPersonalText(path, text, people), reader.GetGuid(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2)));
                }
            }
        }

        keyring.ForgetMissing();
        await keyring.FetchAsync(reasons.SelectMany(r => r.Text.People).Select(p => p.Subject), cancellationToken).ConfigureAwait(false);
        foreach (var (text, commandId, name, at) in reasons)
        {
            AddShared(text, PersonalDataSources.Command, commandId.ToString("D"), null, name, at);
        }

        return new PersonalDataExportDocument(
            subjects,
            [.. items
                .OrderBy(i => i.Subject.ToString(), StringComparer.Ordinal)
                .ThenBy(i => i.Source, StringComparer.Ordinal)
                .ThenBy(i => i.Location, StringComparer.Ordinal)
                .ThenBy(i => i.Version)
                .ThenBy(i => i.Member, StringComparer.Ordinal)]);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PersonalDataSubject>> FindSubjectsAsync(TenantId tenant, CompanyId company, string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        var wanted = text.Trim();
        var categories = Catalog.Projections.Concat(Catalog.Records).Concat(Catalog.SyncProjections)
            .Where(c => PersonalDataInventory.Holds(c.Value))
            .GroupBy(c => c.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        var matches = new HashSet<PersonalDataSubject>();
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var snapshot = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        var keyring = _personal.Keyring(tenant);
        var rows = (await Sql.QueryAsync(
            connection,
            snapshot,
            [Sql.Command("SELECT category, state::text FROM stream WHERE category = ANY($1) AND state IS NOT NULL AND state <> 'null'::jsonb", (object)categories.Keys.ToArray())],
            cancellationToken).ConfigureAwait(false))[0];
        foreach (var row in rows)
        {
            var type = categories[(string)row[0]!];
            foreach (var personal in PersonalDataInventory.Texts(keyring.OpenNode((string)row[1]!, type), type))
            {
                if (personal.Value != ErasedPersonalData.Placeholder && string.Equals(personal.Value.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(personal.Subject);
                }
            }
        }

        // Decisions 12 (x) and 12 (aa), PD78, PD81, PD82: only subjects the subjects providers know in the company the
        // export or erasure will run in, asked as erase and export ask them (decision 12 (a)), and the subjects their facts
        // link by the same rule; so export run in that company accepts the whole result, and erase does too except a legal
        // person. A text that only another company's subjects hold, or one found only inside a pending or rejected
        // approval's stored command (a party nobody created), finds nobody.
        var reads = new RecordingReadContext(
            new CommandContext(tenant, company, KernelActor),
            new PgStateView(connection, snapshot, Catalog, company, keyring),
            Catalog);
        var found = new HashSet<PersonalDataSubject>();
        foreach (var subject in matches)
        {
            if (reads.Provide(PersonalDataSlots.Subjects, subject) is not { } facts)
            {
                continue;
            }

            found.Add(subject);
            foreach (var linked in facts.Linked.Where(l => reads.Provide(PersonalDataSlots.Subjects, l) is not null))
            {
                found.Add(linked);
            }
        }

        await snapshot.CommitAsync(cancellationToken).ConfigureAwait(false);
        return [.. found.OrderBy(s => s.ToString(), StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    /// <remarks>
    /// Finishes erasures whose keys and log entries a failed step left pending (spec personal-data PD59), then runs
    /// <c>person-data.shred-document-key</c> as the system for each restricted subject whose retention ended before today.
    /// </remarks>
    public async Task<int> RunPersonalDataMaintenanceAsync(CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using (var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await Sql.ScalarAsync(connection, null, "SELECT tenant FROM erasure_log_pending LIMIT 1", cancellationToken).ConfigureAwait(false) is Guid pendingTenant)
            {
                await ApplyErasuresAsync(new TenantId(pendingTenant), [], advanceHead: true, cancellationToken).ConfigureAwait(false);
            }
        }

        var today = DateOnly.FromDateTime(_options.Time.GetUtcNow().UtcDateTime);
        List<PersonalDataSubjectState> due;
        await using (var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            var rows = (await Sql.QueryAsync(
                connection,
                null,
                [Sql.Command("SELECT state::text FROM stream WHERE category = $1 AND state IS NOT NULL", PersonalDataStreams.SubjectCategory)],
                cancellationToken).ConfigureAwait(false))[0];
            due = [.. rows
                .Select(r => JsonSerializer.Deserialize<PersonalDataSubjectState>((string)r[0]!, KernelJson.Options))
                .OfType<PersonalDataSubjectState>()
                .Where(s => s.DocumentKeyDue(today))];
        }

        var shredded = 0;
        foreach (var state in due)
        {
            var tenant = await _personal.TenantAsync(cancellationToken).ConfigureAwait(false);
            var context = new CommandContext(tenant, await SystemCompanyAsync(cancellationToken).ConfigureAwait(false), KernelActor);
            var command = new ShredPersonalDataDocumentKey(PersonalDataCommandIds.ShredDocumentKey(tenant, state.Subject), state.Kind, state.Id);
            if (await ExecuteAsync(context, CommandPlan.Of(command), cancellationToken).ConfigureAwait(false) is { Committed: true, Duplicate: false })
            {
                shredded++;
            }
        }

        return shredded;
    }

    /// <summary>What a commit writes for personal data, and what it leaves to do after it.</summary>
    /// <param name="Commands">Statements for the commit batch.</param>
    /// <param name="Erases">True when keys are to be shredded after the commit.</param>
    /// <param name="Reapplied">The keys a reapplied erasure shreds (not logged again).</param>
    private sealed record PersonalWrites(IReadOnlyList<NpgsqlBatchCommand> Commands, bool Erases, IReadOnlyList<(PersonalDataSubject Subject, PersonalDataKeyKind Key)> Reapplied);

    /// <summary>
    /// The keys the commit seals with: of every personal text in its commands, events, records and states, and of everybody
    /// the provenance of a step that has a reason or a label is sealed for (spec provenance-shared-key decision 13: one
    /// call creates them all; a step without a text creates no key for it).
    /// </summary>
    private static IEnumerable<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> SealingKeys(
        CommandContext context, PlanOutcome decided, IEnumerable<(StreamId Stream, long Version, object? State)> rows) =>
        decided.Steps.SelectMany(s => PersonalDataInventory.Texts(s.Command)
                .Concat(s.Events.SelectMany(e => PersonalDataInventory.Texts(e.Event)))
                .Concat(s.Records.SelectMany(r => PersonalDataInventory.Texts(r.State))))
            .Concat(rows.SelectMany(r => PersonalDataInventory.Texts(r.State)))
            .Where(t => t.Value != ErasedPersonalData.Placeholder)
            .Select(t => (t.Subject, t.Key))
            .Concat(decided.Steps
                .Where(s => HasText(AuditTrail.ProvenanceOf(context, s, decided.Origins)))
                .SelectMany(s => ProvenanceSealing.SealsOf(s))
                .Select(seal => (Subject: PersonalDataLedgers.Parse(seal.Subject), seal.Key))
                .Where(k => k.Subject is not null)
                .Select(k => (k.Subject!.Value, k.Key)))
            .Distinct();

    /// <summary>True when a provenance has a reason or a label to seal (not <c>[erased]</c>).</summary>
    private static bool HasText(Provenance provenance) =>
        provenance.Reason is { } reason && reason != ErasedPersonalData.Placeholder
        || provenance.Sources.Any(s => s.Label is { } label && label != ErasedPersonalData.Placeholder);

    /// <summary>
    /// The erasure log head to record with this commit when the database has none yet (the tenant's first commit writes the
    /// log's header, spec personal-data decision 7); null when there is no log or the head is recorded.
    /// </summary>
    private async Task<PersonalDataErasureLogHead?> LogHeaderAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, TenantId tenant, CancellationToken cancellationToken)
    {
        if (_options.ErasureLog is not { } log || _headRecorded)
        {
            return null;
        }

        if (await Sql.ScalarAsync(connection, transaction, "SELECT EXISTS (SELECT 1 FROM erasure_log_head)", cancellationToken).ConfigureAwait(false) is true)
        {
            _headRecorded = true;
            return null;
        }

        var head = await log.CreateAsync(tenant, cancellationToken).ConfigureAwait(false);
        return head.Count == 0
            ? head
            : throw new PersonalDataErasureLogException(
                $"The erasure log already holds {head.Count} erasures of tenant {tenant}, but this database recorded no erasure log: it is another database's log (spec personal-data PD55).");
    }

    /// <summary>
    /// The statements a commit adds for personal data: the subjects its steps named (their books), the erasure log head on
    /// the first commit, the log entries an erasing step is about to append (pending until written after the commit), and
    /// the list index entries of every state that names a subject the commit erases, derived again from the placeholder.
    /// </summary>
    private async Task<PersonalWrites> ErasureWritesAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CommandContext context,
        PlanOutcome decided,
        IReadOnlyCollection<(StreamId Stream, long Version, object? State)> rows,
        PersonalDataErasureLogHead? head,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var commands = new List<NpgsqlBatchCommand>();
        var references = decided.Steps.SelectMany(s => PersonalDataLedgers.Named(s.Reads).Select(subject => (Subject: subject.ToString(), s.Command.CommandId))).Distinct().ToArray();
        if (references.Length > 0)
        {
            commands.Add(Sql.Command(
                "INSERT INTO personal_data_reference (subject, command_id) SELECT * FROM unnest($1::text[], $2::uuid[]) ON CONFLICT DO NOTHING",
                references.Select(r => r.Subject).ToArray(),
                references.Select(r => r.CommandId).ToArray()));
        }

        if (head is not null)
        {
            commands.Add(Sql.Command("INSERT INTO erasure_log_head (tenant, count, hash) VALUES ($1, $2, $3) ON CONFLICT DO NOTHING", head.Tenant.Value, head.Count, head.Hash));
        }

        var pending = new List<(PersonalDataSubject Subject, PersonalDataKeyKind Key, Guid CommandId)>();
        var reapplied = new List<(PersonalDataSubject Subject, PersonalDataKeyKind Key)>();
        var erasing = new HashSet<PersonalDataSubject>();
        foreach (var step in decided.Steps)
        {
            foreach (var emitted in step.Events)
            {
                switch (emitted.Event)
                {
                    case PersonalDataErased e:
                        var subject = new PersonalDataSubject(e.SubjectKind, e.SubjectId);
                        erasing.Add(subject);
                        pending.Add((subject, PersonalDataKeyKind.Master, step.Command.CommandId));
                        if (e.RestrictedUntil is null)
                        {
                            pending.Add((subject, PersonalDataKeyKind.Document, step.Command.CommandId));
                        }

                        break;
                    case PersonalDataDocumentKeyShredded e:
                        pending.Add((new PersonalDataSubject(e.SubjectKind, e.SubjectId), PersonalDataKeyKind.Document, step.Command.CommandId));
                        break;
                    case PersonalDataErasureReapplied e:
                        reapplied.Add((new PersonalDataSubject(e.SubjectKind, e.SubjectId), e.Key));
                        if (e.Key == PersonalDataKeyKind.Master)
                        {
                            erasing.Add(new PersonalDataSubject(e.SubjectKind, e.SubjectId));
                        }

                        break;
                }
            }
        }

        if (pending.Count > 0)
        {
            commands.Add(Sql.Command(
                """
                INSERT INTO erasure_log_pending (tenant, subject, key_kind, command_id, erased_at)
                SELECT $1, s, k, c, $5 FROM unnest($2::text[], $3::text[], $4::uuid[]) WITH ORDINALITY AS x(s, k, c, o) ORDER BY o
                """,
                context.Tenant.Value,
                pending.Select(p => p.Subject.ToString()).ToArray(),
                pending.Select(p => PersonalDataErasureChain.KeyText(p.Key)).ToArray(),
                pending.Select(p => p.CommandId).ToArray(),
                now));
        }

        if (erasing.Count > 0)
        {
            commands.AddRange(await ReindexErasedAsync(connection, transaction, context.Tenant, erasing, rows, cancellationToken).ConfigureAwait(false));
        }

        return new PersonalWrites(commands, pending.Count > 0 || reapplied.Count > 0, reapplied);
    }

    /// <summary>
    /// The list index entries of every stored state that names a subject being erased, derived again from the state as it
    /// reads after the erasure (its texts the placeholder, spec personal-data PD28); states the commit itself writes excepted.
    /// </summary>
    private async Task<IReadOnlyList<NpgsqlBatchCommand>> ReindexErasedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        TenantId tenant,
        HashSet<PersonalDataSubject> erasing,
        IReadOnlyCollection<(StreamId Stream, long Version, object? State)> written,
        CancellationToken cancellationToken)
    {
        var categories = Catalog.ListIndexes.Values.Distinct(StringComparer.Ordinal)
            .Where(c => Catalog.StateType(c) is { } type && PersonalDataInventory.Holds(type))
            .ToArray();
        if (categories.Length == 0)
        {
            return [];
        }

        var skip = written.Select(w => w.Stream).ToHashSet();
        var keyring = _personal.Keyring(tenant);
        keyring.Erasing(erasing);
        var states = new List<(StreamId Stream, long Version, object? State)>();
        var rows = (await Sql.QueryAsync(
            connection,
            transaction,
            [Sql.Command("SELECT category, key, version, state::text FROM stream WHERE category = ANY($1) AND state IS NOT NULL", (object)categories)],
            cancellationToken).ConfigureAwait(false))[0];
        foreach (var row in rows)
        {
            var stream = new StreamId((string)row[0]!, (string)row[1]!);
            var type = Catalog.StateType(stream.Category)!;
            var json = (string)row[3]!;
            if (skip.Contains(stream) || !PersonalDataInventory.Texts(JsonNode.Parse(json), type).Any(t => erasing.Contains(t.Subject)))
            {
                continue;
            }

            states.Add((stream, (long)row[2]!, keyring.Deserialize(json, type)));
        }

        if (states.Count == 0)
        {
            return [];
        }

        return
        [
            Sql.Command(
                "DELETE FROM list_index_entry e USING unnest($1::text[], $2::text[]) AS s(c, k) WHERE e.category = s.c AND e.key = s.k",
                states.Select(s => s.Stream.Category).ToArray(),
                states.Select(s => s.Stream.Key).ToArray()),
            InsertListIndexEntries(states, new RowsStateView(states, new PgStateView(connection, transaction, Catalog, default, keyring))),
        ];
    }

    /// <summary>
    /// After an erasing commit, at start and in maintenance: shreds the keys of reapplied entries and of the pending
    /// entries, appends the pending entries to the erasure log (idempotent per subject and key), records the log's head
    /// (unless <paramref name="advanceHead"/> is false: a reapplied entry moves the head itself, PD53) and removes the
    /// pending entries it finished, and only those (spec personal-data decisions 5 and 7, PD50, PD51). One kernel at a
    /// time does this for a database (an advisory lock), so entries reach the log in their commit order and an entry
    /// another commit adds meanwhile is left for it. A crash in here is finished by the next maintenance run or start.
    /// </summary>
    private async Task ApplyErasuresAsync(TenantId tenant, IReadOnlyList<(PersonalDataSubject Subject, PersonalDataKeyKind Key)> reapplied, bool advanceHead, CancellationToken cancellationToken)
    {
        foreach (var (subject, key) in reapplied)
        {
            await _personal.Keys.EraseAsync(tenant, subject, key, cancellationToken).ConfigureAwait(false);
        }

        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
        var pending = (await Sql.QueryAsync(
            connection,
            transaction,
            [
                Sql.Command("SELECT pg_advisory_xact_lock($1)", ErasureLock),
                Sql.Command("SELECT seq, tenant, subject, key_kind, command_id, erased_at FROM erasure_log_pending ORDER BY seq"),
            ],
            cancellationToken).ConfigureAwait(false))[1];
        var done = new List<long>(pending.Count);
        foreach (var row in pending)
        {
            var subject = PersonalDataLedgers.Parse((string)row[2]!) ?? throw new InvalidOperationException($"A pending erasure names no subject: '{row[2]}'.");
            var key = PersonalDataErasureChain.ParseKey((string)row[3]!) ?? throw new InvalidOperationException($"A pending erasure names no key: '{row[3]}'.");
            var entryTenant = new TenantId((Guid)row[1]!);
            await _personal.Keys.EraseAsync(entryTenant, subject, key, cancellationToken).ConfigureAwait(false);
            if (_options.ErasureLog is { } log)
            {
                var erasedAt = new DateTimeOffset(DateTime.SpecifyKind((DateTime)row[5]!, DateTimeKind.Utc));
                await log.AppendAsync(new PersonalDataErasure(entryTenant, subject, key, (Guid)row[4]!, erasedAt), cancellationToken).ConfigureAwait(false);
            }

            done.Add((long)row[0]!);
        }

        var writes = new List<NpgsqlBatchCommand>();
        if (advanceHead && _options.ErasureLog is { } erasureLog && await erasureLog.HeadAsync(tenant, cancellationToken).ConfigureAwait(false) is { } head)
        {
            // Only forward: a head is never moved back by a slower caller.
            writes.Add(Sql.Command("UPDATE erasure_log_head SET count = $2, hash = $3 WHERE tenant = $1 AND count < $2", tenant.Value, head.Count, head.Hash));
        }

        if (done.Count > 0)
        {
            writes.Add(Sql.Command("DELETE FROM erasure_log_pending WHERE seq = ANY($1)", done.ToArray()));
        }

        if (writes.Count > 0)
        {
            await Sql.QueryAsync(connection, transaction, writes, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// At start (spec personal-data decision 7, PD36-PD40): a database that recorded an erasure log head refuses to run
    /// without the log, with an older log or another log. Entries the log has beyond the head that this database did not
    /// write (a restored backup) are applied again through <c>person-data.reapply-erasure</c>; entries an erasing commit
    /// left pending (a crash after its commit) are finished.
    /// </summary>
    private async Task StartPersonalDataAsync(CancellationToken cancellationToken)
    {
        PersonalDataErasureLogHead recorded;
        HashSet<(string Subject, string Key)> pending;
        await using (var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
        {
            var found = await Sql.QueryAsync(
                connection,
                null,
                [
                    Sql.Command("SELECT tenant, count, hash FROM erasure_log_head ORDER BY tenant LIMIT 1"),
                    Sql.Command("SELECT subject, key_kind FROM erasure_log_pending"),
                ],
                cancellationToken).ConfigureAwait(false);
            if (found[0].Count == 0)
            {
                await RefuseForeignLogAsync(connection, cancellationToken).ConfigureAwait(false);
                return;
            }

            recorded = new PersonalDataErasureLogHead(new TenantId((Guid)found[0][0][0]!), (long)found[0][0][1]!, (string)found[0][0][2]!);
            pending = found[1].Select(r => ((string)r[0]!, (string)r[1]!)).ToHashSet();
        }

        var tenant = recorded.Tenant;
        _personal.Know(tenant);
        if (_options.ErasureLog is not { } log)
        {
            throw new PersonalDataErasureLogException(
                $"The database recorded an erasure log for tenant {tenant}, but the kernel has none: configure it (restore it from its own backup if it is lost).");
        }

        var head = await log.HeadAsync(tenant, cancellationToken).ConfigureAwait(false)
            ?? throw new PersonalDataErasureLogException($"The erasure log has no header for tenant {tenant} although the database recorded one: restore the log from its own backup.");
        if (head.Count < recorded.Count)
        {
            throw new PersonalDataErasureLogException(
                $"The erasure log of tenant {tenant} has {head.Count} entries, fewer than the {recorded.Count} the database recorded: it is an older copy; restore the current log.");
        }

        var entries = await log.ReadAsync(tenant, cancellationToken).ConfigureAwait(false);
        var hashAt = recorded.Count == 0 ? PersonalDataErasureChain.HeaderHash(tenant) : entries[(int)recorded.Count - 1].Hash;
        if (!string.Equals(hashAt, recorded.Hash, StringComparison.Ordinal))
        {
            throw new PersonalDataErasureLogException(
                $"The erasure log of tenant {tenant} differs from the one the database recorded (entry {recorded.Count}): restore the right log.");
        }

        _headRecorded = true;
        foreach (var entry in entries.Skip((int)recorded.Count))
        {
            var erasure = entry.Erasure;
            if (pending.Contains((erasure.Subject.ToString(), PersonalDataErasureChain.KeyText(erasure.Key))))
            {
                // Written by this database's own commit just before a crash: finished below.
                continue;
            }

            var context = new CommandContext(tenant, await SystemCompanyAsync(cancellationToken).ConfigureAwait(false), KernelActor);
            var command = new ReapplyPersonalDataErasure(
                PersonalDataCommandIds.ReapplyErasure(tenant, erasure.Subject, erasure.Key),
                erasure.Subject.Kind,
                erasure.Subject.Id,
                erasure.Key,
                erasure.CommandId,
                erasure.ErasedAt);
            var result = await ExecuteCoreAsync(context, CommandPlan.Of(command), cancellationToken).ConfigureAwait(false);
            if (!result.Committed)
            {
                throw new PersonalDataErasureLogException(
                    $"The erasure of {erasure.Subject} ({PersonalDataErasureChain.KeyText(erasure.Key)}) could not be applied again: {string.Join("; ", result.Errors.Select(e => e.Message))}");
            }

            // Spec personal-data PD53: the database's head moves past an entry only once its key is shredded, so a start
            // that fails part-way reapplies the rest next time (the reapply itself is then a duplicate).
            await _personal.Keys.EraseAsync(tenant, erasure.Subject, erasure.Key, cancellationToken).ConfigureAwait(false);
            await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await Sql.QueryAsync(
                connection,
                null,
                [Sql.Command("UPDATE erasure_log_head SET count = $2, hash = $3 WHERE tenant = $1 AND count < $2", tenant.Value, entry.Sequence, entry.Hash)],
                cancellationToken).ConfigureAwait(false);
        }

        await ApplyErasuresAsync(tenant, [], advanceHead: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Spec personal-data PD55: a database that recorded no log head never adopts a log that already holds erasures, of
    /// its tenant when the database names one (its first plan), or of any tenant when it names none (a new, empty
    /// database): that log belongs to another database, and its erasures would be silently skipped.
    /// </summary>
    private async Task RefuseForeignLogAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        if (_options.ErasureLog is not { } log)
        {
            return;
        }

        var known = await Sql.ScalarAsync(connection, null, "SELECT tenant FROM plan_log ORDER BY committed_at LIMIT 1", cancellationToken).ConfigureAwait(false) is Guid id
            ? new TenantId(id)
            : (TenantId?)null;
        foreach (var tenant in known is { } t ? [t] : await log.TenantsAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await log.HeadAsync(tenant, cancellationToken).ConfigureAwait(false) is { Count: > 0 } head)
            {
                throw new PersonalDataErasureLogException(
                    $"The erasure log holds {head.Count} erasures of tenant {tenant}, but this database recorded no erasure log: it is another database's log. Configure this database's own log (a new database starts with none).");
            }
        }
    }

    /// <summary>The company the kernel's own commands run in: the first one the database knows, or none.</summary>
    private async Task<CompanyId> SystemCompanyAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await Sql.ScalarAsync(connection, null, "SELECT company FROM plan_log ORDER BY committed_at LIMIT 1", cancellationToken).ConfigureAwait(false) is Guid company
            ? new CompanyId(company)
            : new CompanyId(Guid.Empty);
    }
}
