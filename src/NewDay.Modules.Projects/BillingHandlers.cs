using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Projects;

/// <summary>
/// Project billing (spec services J32–J52, open question 4). A billing command decides what to invoice and records it
/// as <see cref="ProjectBillingRequested"/>; <see cref="Reactor"/> runs <c>sales.post-invoice</c> as the next step of the
/// same plan (numbered, taxed and posted by the sales engine); <see cref="InvoiceContributor"/> marks the entries or
/// plan lines invoiced in that step, with the drawn number. <see cref="CreditContributor"/> makes them uninvoiced again
/// when <c>sales.post-credit-memo</c> credits the invoice. If any step is refused, nothing of the plan is kept.
/// </summary>
internal static class BillingHandlers
{
    /// <summary>The kind of the derived id of a billing command's <c>sales.post-invoice</c> step.</summary>
    private const string SalesStepKind = "project-invoice";

    public static Decision InvoiceTimeAndExpenses(InvoiceProjectTimeAndExpenses c, IReadContext reads)
    {
        if (ProjectRules.Project(c.ProjectCode, reads) is not { } project)
        {
            return Decision.Refuse(ProjectRules.ProjectNotFound(c.ProjectCode, "projectCode"));
        }

        if (project.BillingMethod != BillingMethod.TimeAndMaterials)
        {
            return Decision.Refuse(ProjectRules.MethodMismatch(project, "time-and-materials"));
        }

        var entries = new List<ProjectEntryState>();
        if (c.EntryIds is not null)
        {
            if (c.EntryIds.Count == 0)
            {
                return Decision.Refuse(new TypedError(ProjectErrors.EntriesRequired, "Name at least one entry, or leave the entries out to bill all.", "entryIds", "entries-required"));
            }

            var errors = new List<TypedError>();
            var seen = new HashSet<Guid>();
            for (var i = 0; i < c.EntryIds.Count; i++)
            {
                var id = c.EntryIds[i];
                var path = FormattableString.Invariant($"entryIds[{i}]");
                if (!seen.Add(id))
                {
                    errors.Add(new TypedError(ProjectErrors.EntryDuplicate, $"Entry {id:D} is named twice.", path, "entry-once"));
                }
                else if (ProjectRules.Entry(id, reads) is not { } entry)
                {
                    errors.Add(ProjectRules.EntryNotFound(id, path));
                }
                else if (Billability(entry, project, c.UpTo, path) is { } error)
                {
                    errors.Add(error);
                }
                else
                {
                    entries.Add(entry);
                }
            }

            if (ProjectRules.RefuseIfAny(errors) is { } refusal)
            {
                return refusal;
            }
        }
        else
        {
            // The unbilled row holds the approved, billable, uninvoiced entries (#286); each one billed is read from its own
            // stream, so a concurrent change to it is seen, and recording other time changes nothing read here.
            var candidates = (ProjectRules.Unbilled(project.ProjectCode, reads)?.Entries ?? [])
                .Where(e => e.Date <= c.UpTo)
                .Select(e => ProjectRules.Entry(e.EntryId, reads))
                .OfType<ProjectEntryState>();
            entries.AddRange(candidates.Where(e => Billability(e, project, c.UpTo, "entryIds") is null));
            if (entries.Count == 0)
            {
                return Decision.Refuse(new TypedError(
                    ProjectErrors.NothingToBill,
                    $"Project {project.ProjectCode} has no approved, billable, uninvoiced entries up to {ProjectRules.Day(c.UpTo)}.",
                    "upTo",
                    "something-to-bill"));
            }
        }

        var ordered = entries
            .OrderBy(e => e.Date)
            .ThenBy(e => e.Kind == ProjectEntryKind.Time ? 0 : 1)
            .ThenBy(e => e.EntryId.ToString("D"), StringComparer.Ordinal)
            .ToArray();
        var dimensions = project.Dimensions.Count == 0 ? null : project.Dimensions;

        // Decision 6 (M4): the request holds the entry's own description and its ids, never a text about the person; the
        // line text is composed when the invoice is built (Reactor, decision 8). A time entry whose resource belongs to
        // a resource posting group with a product group uses that product group (spec posting-groups-setup PG12).
        var groupErrors = new List<TypedError>();
        var missingGroups = new HashSet<string>(StringComparer.Ordinal);
        var lines = new SalesLine[ordered.Length];
        for (var i = 0; i < ordered.Length; i++)
        {
            var e = ordered[i];
            var productGroup = project.ProductGroup;
            if (e.Kind == ProjectEntryKind.Time && e.ResourceId is { } resourceId
                && ProjectRules.Resource(resourceId, reads) is { PostingGroup: { } resourceGroup })
            {
                var lookup = PostingSetup.ResourceProductGroup(reads.Context.Company, resourceGroup, "projectCode", reads);
                if (!lookup.Found)
                {
                    if (missingGroups.Add(resourceGroup))
                    {
                        groupErrors.Add(lookup.Error!);
                    }

                    continue;
                }

                productGroup = lookup.ProductGroup ?? project.ProductGroup;
            }

            lines[i] = e.Kind == ProjectEntryKind.Time
                ? new SalesLine(e.Description, e.Quantity, e.UnitPrice, productGroup, project.TaxCategory, dimensions)
                : new SalesLine(e.Description, 1m, e.Value, productGroup, project.TaxCategory, dimensions);
        }

        if (ProjectRules.RefuseIfAny(groupErrors) is { } groupRefusal)
        {
            return groupRefusal;
        }

        ProjectBillingLineRef[] refs = [.. ordered.Select(e => new ProjectBillingLineRef(e.EntryId, e.Kind, e.Date, e.ResourceId))];
        return Request(c.CommandId, project, c.PostingDate, c.DocumentDate, c.UpTo, c.DueDate, lines, ordered.Sum(e => e.Value), [.. ordered.Select(e => e.EntryId)], [], refs, reads);
    }

    public static Decision InvoiceBillingPlan(InvoiceProjectBillingPlan c, IReadContext reads)
    {
        if (ProjectRules.Project(c.ProjectCode, reads) is not { } project)
        {
            return Decision.Refuse(ProjectRules.ProjectNotFound(c.ProjectCode, "projectCode"));
        }

        if (project.BillingMethod == BillingMethod.TimeAndMaterials)
        {
            return Decision.Refuse(ProjectRules.MethodMismatch(project, "fixed-price or milestone"));
        }

        if (c.LineCodes is null || c.LineCodes.Count == 0)
        {
            return Decision.Refuse(new TypedError(ProjectErrors.PlanLinesRequired, "Name at least one billing plan line.", "lineCodes", "plan-lines-required"));
        }

        var progress = ProjectRules.Ledger(project.ProjectCode, reads)?.PlanLines ?? [];
        var errors = new List<TypedError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var billed = new List<(ProjectBillingPlanLine Line, DateOnly TaxPoint)>();
        for (var i = 0; i < c.LineCodes.Count; i++)
        {
            var code = c.LineCodes[i];
            var path = FormattableString.Invariant($"lineCodes[{i}]");
            var line = project.BillingPlan.FirstOrDefault(l => l.Code == code);
            var done = progress.FirstOrDefault(p => p.Code == code);
            if (!seen.Add(code ?? ""))
            {
                errors.Add(new TypedError(ProjectErrors.PlanLineDuplicate, $"Plan line {code} is named twice.", path, "plan-line-once"));
            }
            else if (line is null)
            {
                errors.Add(ProjectHandlers.PlanLineNotFound(project, code, path));
            }
            else if (done?.InvoiceNo is { } invoice)
            {
                errors.Add(new TypedError(ProjectErrors.PlanLineInvoiced, $"Plan line {code} is already invoiced on {invoice}.", path, "plan-line-invoiced-once"));
            }
            else if (project.BillingMethod == BillingMethod.Milestones && done?.CompletedOn is null)
            {
                errors.Add(new TypedError(
                    ProjectErrors.MilestoneNotCompleted,
                    $"Milestone {code} is not completed yet.",
                    path,
                    "milestone-completed",
                    new SuggestedCommand(ProjectRules.Name<CompleteProjectMilestone>(), $"Complete milestone {code} first.")));
            }
            else
            {
                billed.Add((line, project.BillingMethod == BillingMethod.Milestones ? done!.CompletedOn!.Value : line.Date));
            }
        }

        if (errors.Count == 0 && billed.Select(b => b.TaxPoint).Distinct().Count() > 1)
        {
            errors.Add(new TypedError(
                ProjectErrors.PlanLineDatesDiffer,
                "The plan lines have different tax points; one invoice has one tax point, so invoice them separately.",
                "lineCodes",
                "one-tax-point-per-invoice"));
        }

        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var dimensions = project.Dimensions.Count == 0 ? null : project.Dimensions;
        var lines = billed.Select(b => new SalesLine(b.Line.Description, 1m, b.Line.Amount, project.ProductGroup, project.TaxCategory, dimensions)).ToArray();
        return Request(c.CommandId, project, c.PostingDate, c.DocumentDate, billed[0].TaxPoint, c.DueDate, lines, billed.Sum(b => b.Line.Amount), [], [.. billed.Select(b => b.Line.Code)], [], reads);
    }

    /// <summary>Why an entry cannot be billed on the project up to a date, or null when it can.</summary>
    private static TypedError? Billability(ProjectEntryState entry, ProjectState project, DateOnly upTo, string field)
    {
        if (entry.ProjectCode != project.ProjectCode)
        {
            return new TypedError(ProjectErrors.EntryNotInProject, $"Entry {entry.EntryId:D} belongs to project {entry.ProjectCode}.", field, "entry-in-project");
        }

        if (entry.Status != ProjectEntryStatus.Approved)
        {
            return new TypedError(ProjectErrors.EntryNotApproved, $"Entry {entry.EntryId:D} is {entry.Status.ToString().ToLowerInvariant()}, not approved.", field, "entry-approved");
        }

        if (!entry.Billable)
        {
            return new TypedError(ProjectErrors.EntryNotBillable, $"Entry {entry.EntryId:D} is not billable.", field, "entry-billable");
        }

        if (entry.InvoiceNo is { } invoice)
        {
            return new TypedError(ProjectErrors.EntryAlreadyInvoiced, $"Entry {entry.EntryId:D} is already invoiced on {invoice}.", field, "entry-invoiced-once");
        }

        return entry.Date > upTo
            ? new TypedError(ProjectErrors.EntryAfterUpTo, $"Entry {entry.EntryId:D} is dated {ProjectRules.Day(entry.Date)}, after {ProjectRules.Day(upTo)}.", field, "entry-within-period")
            : null;
    }

    private static Decision Request(
        Guid commandId,
        ProjectState project,
        DateOnly postingDate,
        DateOnly? documentDate,
        DateOnly supplyDate,
        DateOnly? dueDate,
        SalesLine[] lines,
        decimal net,
        Guid[] entryIds,
        string[] planLineCodes,
        ProjectBillingLineRef[] lineRefs,
        IReadContext reads)
    {
        var salesCommandId = DerivedIds.For(reads.Context.Tenant, SalesStepKind, reads.Context.Company.Value.ToString("D"), commandId.ToString("D"));
        return Decision.Emit(
            ProjectStreams.Billing(reads.Context.Company, salesCommandId),
            new ProjectBillingRequested(project.ProjectCode, salesCommandId, project.CustomerId, postingDate, documentDate, supplyDate, dueDate, lines, net, entryIds, planLineCodes, lineRefs));
    }

    /// <summary>
    /// Runs the requested invoice as the <c>sales.post-invoice</c> step after the billing command ("invoice build",
    /// spec invoice-line-person-names decision 8). Each entry line's text is composed here by the decision rule
    /// <c>projects.invoice-line-text</c> from the effective setting, the resource and its role as they are now; every read
    /// enters the plan's read set. A rule error refuses the billing step (the kernel's M1). A request stored before #508
    /// (no line refs) is posted with its lines as stored.
    /// </summary>
    internal sealed class Reactor : ISyncReactor<ProjectBillingRequested>
    {
        public IEnumerable<Command> React(ProjectBillingRequested @event, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(@event);
            ArgumentNullException.ThrowIfNull(reads);
            return [new PostSalesInvoice(@event.SalesCommandId, @event.CustomerId, @event.PostingDate, Lines(@event, reads), @event.DocumentDate, @event.SupplyDate, @event.DueDate)];
        }

        private static IReadOnlyList<SalesLine> Lines(ProjectBillingRequested request, IReadContext reads)
        {
            if (request.LineRefs is not { Count: > 0 } refs)
            {
                return request.Lines;
            }

            if (refs.Count != request.Lines.Count)
            {
                throw new InvalidOperationException($"Billing request {request.SalesCommandId:D} has {refs.Count} line refs for {request.Lines.Count} lines.");
            }

            var company = reads.Context.Company;
            var person = ProjectRules.Project(request.ProjectCode, reads) is { } project
                ? InvoiceLinePersonHandlers.Effective(project, reads.Get<ProjectBillingSettingsState>(ProjectStreams.BillingSettings(company)))
                : InvoiceLinePerson.Role;
            var lines = new SalesLine[refs.Count];
            for (var i = 0; i < refs.Count; i++)
            {
                var line = request.Lines[i];
                var at = refs[i];
                var resource = at.ResourceId is { } id ? ProjectRules.Resource(id, reads) : null;

                // An erased subject opens as the placeholder (decision 11, N2): its name is not sent, so nothing seals for it.
                var name = resource is null || resource.Name == ErasedPersonalData.Placeholder ? null : resource.Name;
                var role = resource?.RoleCode is { } code ? InvoiceLinePersonHandlers.Role(code, reads) : null;
                var text = reads.Provide(
                    ProjectSlots.InvoiceLineText,
                    new InvoiceLineTextRequest(company, request.ProjectCode, at.Kind, at.Date, line.Description, person, at.ResourceId, name, role?.Code, role?.Name));
                lines[i] = line with
                {
                    Description = text.Text,
                    PersonText = text.PersonText is { } personText && at.ResourceId is { } subject
                        ? new LinePersonText(ProjectReadNames.Resource, subject, personText)
                        : null,
                };
            }

            return lines;
        }
    }

    /// <summary>Marks what a project's <c>sales.post-invoice</c> step billed as invoiced, with the drawn number, in the same step.</summary>
    internal sealed class InvoiceContributor : IContributor<PostSalesInvoice>
    {
        public Contribution Contribute(PostSalesInvoice command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (!DerivedIds.IsReserved(command.CommandId)
                || decision.Events.Select(e => e.Event).OfType<SalesInvoicePosted>().FirstOrDefault() is not { } posted
                || reads.Get<ProjectBillingState>(ProjectStreams.Billing(reads.Context.Company, command.CommandId)) is not { } billing)
            {
                return Contribution.None;
            }

            var request = billing.Request;
            if (posted.Net != request.Net)
            {
                return new Contribution([], [], [new TypedError(
                    ProjectErrors.InvoiceMismatch,
                    FormattableString.Invariant($"Invoice {posted.No} came to {posted.Net}, not the {request.Net} project {request.ProjectCode} billed; nothing is marked invoiced."),
                    rule: "invoice-equals-billed-value")]);
            }

            var company = reads.Context.Company;
            var events = new List<EmittedEvent>
            {
                new(ProjectStreams.Ledger(company, request.ProjectCode), new ProjectInvoiced(request.ProjectCode, posted.No, posted.PostingDate, posted.Net, request.EntryIds, request.PlanLineCodes)),
            };
            events.AddRange(request.EntryIds.Select(id => new EmittedEvent(ProjectStreams.Entry(company, id), new ProjectEntryInvoiced(id, request.ProjectCode, posted.No, posted.PostingDate))));
            return new Contribution(events, [], []);
        }
    }

    /// <summary>Makes what a credited project invoice billed uninvoiced again, in the credit memo's step.</summary>
    internal sealed class CreditContributor : IContributor<PostSalesCreditMemo>
    {
        public Contribution Contribute(PostSalesCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>().FirstOrDefault() is not { InvoiceNo: { } invoiceNo } memo
                || reads.Get<ProjectInvoiceLink>(ProjectStreams.InvoiceLink(reads.Context.Company, invoiceNo)) is not { } link)
            {
                return Contribution.None;
            }

            // A partial credit memo (docs/specs/orders.md S4) is refused: the billing link is credited whole.
            if (command.Lines is { Count: > 0 })
            {
                return new Contribution([], [], [new TypedError(ProjectErrors.PartialCreditNotAllowed, $"Invoice {invoiceNo} is a project invoice; it is credited whole.", "lines", "credit-whole")]);
            }

            var company = reads.Context.Company;
            var events = new List<EmittedEvent>
            {
                new(ProjectStreams.Ledger(company, link.ProjectCode), new ProjectInvoiceCredited(link.ProjectCode, link.InvoiceNo, memo.No, memo.PostingDate, link.Net, link.EntryIds, link.PlanLineCodes)),
            };
            events.AddRange(link.EntryIds.Select(id => new EmittedEvent(
                ProjectStreams.Entry(company, id),
                new ProjectEntryInvoiceCredited(id, link.ProjectCode, link.InvoiceNo, memo.No, memo.PostingDate))));
            return new Contribution(events, [], []);
        }
    }
}
