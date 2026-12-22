namespace NewDay.Kernel;

/// <summary>
/// Builds the audit records of a committed plan. Every kernel calls it with the plan's steps when it
/// commits and stores the records in the same transaction as the events and journal entries (the
/// PostgreSQL kernel in an append-only table), so a committed command never lacks its audit record.
/// Pure: the commit time is passed in.
/// </summary>
public static class AuditTrail
{
    /// <summary>
    /// The provenance a step's audit record keeps: its context's (the approval's for a command an approval ran), with the
    /// command's own reason member when the context gave none (spec provenance-and-activity-log PV46); a reason or label
    /// that already has a sealed form (a copied ciphertext) as <c>[erased]</c>, never sealed or opened again (spec
    /// provenance-shared-key decision 3).
    /// </summary>
    /// <param name="context">The context the plan ran in.</param>
    /// <param name="step">The step.</param>
    /// <param name="origins">As for <see cref="Build"/>.</param>
    internal static Provenance ProvenanceOf(CommandContext context, StepResult step, IReadOnlyDictionary<Guid, StepOrigin>? origins = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(step);
        var actor = origins?.GetValueOrDefault(step.Command.CommandId)?.Context ?? context;

        // When both are given the context's reason is recorded and the member stays on the command.
        var provenance = actor.Provenance ?? Provenance.None;
        if (provenance.Reason is null && ReasonRules.MemberReason(step.Command) is { } memberReason)
        {
            provenance = new Provenance(memberReason, provenance.Sources) { Vouched = provenance.Vouched };
        }

        return ProvenanceSealing.WithoutSealedForms(provenance);
    }

    /// <summary>One audit record per step of a committed plan, in step order.</summary>
    /// <param name="context">The context the plan ran in (actor, on-behalf-of, provenance).</param>
    /// <param name="planId">The plan's id.</param>
    /// <param name="steps">The plan's steps; every one must have succeeded.</param>
    /// <param name="committedAt">The commit time (UTC).</param>
    /// <param name="catalog">The catalog, for command contract names.</param>
    /// <param name="origins">
    /// By command id, the steps whose actor, provenance or policy decisions are not the plan's (<see cref="PlanOutcome.Origins"/>):
    /// commands an approval ran, and commands a policy rule let run; null for none.
    /// </param>
    /// <exception cref="ArgumentException">A step was refused, or its command type is not registered.</exception>
    public static IReadOnlyList<AuditRecord> Build(
        CommandContext context,
        Guid planId,
        IReadOnlyList<StepResult> steps,
        DateTimeOffset committedAt,
        ModuleCatalog catalog,
        IReadOnlyDictionary<Guid, StepOrigin>? origins = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(catalog);
        var at = committedAt.ToUniversalTime();
        var records = new AuditRecord[steps.Count];
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i] ?? throw new ArgumentException("A step is null.", nameof(steps));
            if (!step.Succeeded)
            {
                throw new ArgumentException($"Step {i} ({step.Command.GetType().Name}) was refused; only committed steps are audited.", nameof(steps));
            }

            var name = catalog.CommandNameOf(step.Command)
                ?? throw new ArgumentException($"Command {step.Command.GetType().Name} is not registered.", nameof(steps));
            var origin = origins?.GetValueOrDefault(step.Command.CommandId);
            var actor = origin?.Context ?? context;
            var provenance = ProvenanceOf(context, step, origins);

            records[i] = new AuditRecord(
                planId,
                i,
                step.Command.CommandId,
                name,
                step.Command,
                context.Tenant,
                context.Company,
                actor.Actor,
                actor.OnBehalfOf,
                actor.CorrelationId,
                at,
                provenance,
                origin is null ? [] : [.. origin.PolicyDecisions],
                step.Reads.Select(ToAuditRead).ToArray(),
                [.. step.Numbers],
                actor.AuthenticationMethods is { Count: > 0 } methods ? [.. methods] : null)
            {
                Warnings = [.. step.Warnings],
            };
        }

        return records;
    }

    /// <summary>The storable form of a recorded read.</summary>
    /// <param name="read">The read.</param>
    /// <exception cref="ArgumentException">The read is of an unknown kind.</exception>
    public static AuditRead ToAuditRead(RecordedRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        return read switch
        {
            VersionRead v => new AuditRead(AuditReadKind.Version, v.Stream, v.ObservedVersion, PlanStep: v.PlanStep),
            ValueRead v => new AuditRead(AuditReadKind.Value, v.Stream, Value: KernelJson.Canonical(v.Value)),
            NumberRead n => new AuditRead(AuditReadKind.Number, n.Stream, n.LastSequence),
            LedgerBalanceRead l => new AuditRead(
                AuditReadKind.LedgerBalance,
                l.Stream,
                Value: KernelJson.Canonical(new LedgerBalanceAudit(l.From, l.To, l.Mode, l.RowCount, l.Sha256))),
            _ => throw new ArgumentException($"Unknown read kind {read.GetType().Name}.", nameof(read)),
        };
    }
}

/// <summary>
/// The audit value of a <see cref="LedgerBalanceRead"/> (docs/specs/year-end-close.md YE90, erratum YEE2): the range, the
/// mode, the row count and the SHA-256 of the canonical rows the handler saw.
/// </summary>
/// <param name="From">The first posting date.</param>
/// <param name="To">The last posting date.</param>
/// <param name="Mode">Which entries counted.</param>
/// <param name="Rows">How many rows.</param>
/// <param name="Sha256">The digest of the canonical rows.</param>
internal sealed record LedgerBalanceAudit(DateOnly From, DateOnly To, ClosingEntries Mode, int Rows, string Sha256);
