using NewDay.Kernel;

namespace NewDay.Modules.Projects;

/// <summary>
/// Handlers of time and expense entries (spec services J18–J31): priced when recorded, approved by a person only,
/// rejected before approval, reversed after it. Entries post nothing to the G/L: they are the project ledger.
/// </summary>
internal static class EntryHandlers
{
    /// <summary>Most hours a resource records on one day, across entries and projects.</summary>
    private const decimal MaxHoursPerDay = 24m;

    public static Decision RecordTime(RecordProjectTime c, IReadContext reads)
    {
        if (ProjectRules.AccountingCurrency(reads) is not { } currency)
        {
            return Decision.Refuse(ProjectRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        CheckEntryId(c.EntryId, reads, errors);
        var hoursValid = c.Hours > 0m && c.Hours <= MaxHoursPerDay && ProjectRules.HasDecimals(c.Hours, 2);
        if (!hoursValid)
        {
            errors.Add(new TypedError(ProjectErrors.HoursInvalid, "Hours must be more than 0 and at most 24, with at most 2 decimals.", "hours", "hours-valid"));
        }

        CheckDescription(c.Description, errors);
        var (project, task) = CheckProject(c.ProjectCode, c.TaskCode, c.Date, c.Billable, reads, errors);
        var resource = ProjectRules.Resource(c.ResourceId, reads);
        if (resource is null)
        {
            errors.Add(ProjectRules.ResourceNotFound(c.ResourceId, "resourceId"));
        }
        else if (resource.Blocked)
        {
            errors.Add(Blocked(resource));
        }
        else if (hoursValid)
        {
            var day = reads.Get<ResourceDayState>(ProjectStreams.ResourceDay(reads.Context.Company, resource.ResourceId, c.Date));
            var recorded = (day?.EntryIds ?? [])
                .Select(id => ProjectRules.Entry(id, reads))
                .Where(e => e is { Status: ProjectEntryStatus.Submitted or ProjectEntryStatus.Approved })
                .Sum(e => e!.Quantity);
            if (recorded + c.Hours > MaxHoursPerDay)
            {
                errors.Add(new TypedError(
                    ProjectErrors.DayOver24Hours,
                    FormattableString.Invariant($"{resource.Name} already has {recorded} h on {ProjectRules.Day(c.Date)}; {c.Hours} h more would be over 24 h."),
                    "hours",
                    "day-at-most-24-hours"));
            }
        }

        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var price = ProjectRules.PriceOn(resource!, c.Date);
        var unitPrice = project!.ResourcePrices.FirstOrDefault(p => p.ResourceId == resource!.ResourceId)?.UnitPrice ?? price.UnitPrice;
        var billable = project.BillingMethod == BillingMethod.TimeAndMaterials && (c.Billable ?? task!.Billable);
        return Decision.Emit(
            ProjectStreams.Entry(reads.Context.Company, c.EntryId),
            new ProjectTimeRecorded(
                c.EntryId,
                project.ProjectCode,
                task!.Code,
                resource!.ResourceId,
                resource.Name,
                c.Date,
                c.Hours,
                c.Description,
                billable,
                price.UnitCost,
                unitPrice,
                ProjectRules.Round(c.Hours * price.UnitCost, currency),
                ProjectRules.Round(c.Hours * unitPrice, currency)));
    }

    public static Decision RecordExpense(RecordProjectExpense c, IReadContext reads)
    {
        if (ProjectRules.AccountingCurrency(reads) is not { } currency)
        {
            return Decision.Refuse(ProjectRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        CheckEntryId(c.EntryId, reads, errors);
        if (c.Amount <= 0m || !ProjectRules.HasDecimals(c.Amount, currency.Decimals))
        {
            errors.Add(new TypedError(
                ProjectErrors.AmountInvalid,
                FormattableString.Invariant($"The amount must be more than 0 with at most {currency.Decimals} decimals."),
                "amount",
                "amount-valid"));
        }

        if (c.BillableAmount is { } billableAmount && (billableAmount < 0m || !ProjectRules.HasDecimals(billableAmount, currency.Decimals)))
        {
            errors.Add(new TypedError(
                ProjectErrors.BillableAmountInvalid,
                FormattableString.Invariant($"The billable amount must be 0 or more with at most {currency.Decimals} decimals."),
                "billableAmount",
                "billable-amount-valid"));
        }

        CheckDescription(c.Description, errors);
        var (project, task) = CheckProject(c.ProjectCode, c.TaskCode, c.Date, c.Billable, reads, errors);
        if (c.ResourceId is { } resourceId)
        {
            if (ProjectRules.Resource(resourceId, reads) is not { } resource)
            {
                errors.Add(ProjectRules.ResourceNotFound(resourceId, "resourceId"));
            }
            else if (resource.Blocked)
            {
                errors.Add(Blocked(resource));
            }
        }

        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var billable = project!.BillingMethod == BillingMethod.TimeAndMaterials && (c.Billable ?? task!.Billable);
        return Decision.Emit(
            ProjectStreams.Entry(reads.Context.Company, c.EntryId),
            new ProjectExpenseRecorded(c.EntryId, project.ProjectCode, task!.Code, c.ResourceId, c.Date, c.Description, billable, c.Amount, c.BillableAmount ?? c.Amount));
    }

    public static Decision Approve(ApproveProjectEntries c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(
                ProjectErrors.ApprovalNeedsPerson,
                "Only a signed-in person approves time and expenses; an agent's or integration's entries wait for a person.",
                rule: "approval-by-person"));
        }

        if (c.EntryIds is null || c.EntryIds.Count == 0)
        {
            return Decision.Refuse(new TypedError(ProjectErrors.EntriesRequired, "Name at least one entry.", "entryIds", "entries-required"));
        }

        var errors = new List<TypedError>();
        var seen = new HashSet<Guid>();
        var approved = new List<EmittedEvent>();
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
            else if (entry.Status != ProjectEntryStatus.Submitted)
            {
                errors.Add(NotSubmitted(entry, path));
            }
            else
            {
                approved.Add(new EmittedEvent(ProjectStreams.Entry(reads.Context.Company, id), new ProjectEntryApproved(id, entry.ProjectCode)));
            }
        }

        return ProjectRules.RefuseIfAny(errors) ?? approved.Aggregate(Decision.None, (d, e) => d.AndEmit(e.Stream, e.Event));
    }

    public static Decision Reject(RejectProjectEntry c, IReadContext reads)
    {
        if (ProjectRules.Entry(c.EntryId, reads) is not { } entry)
        {
            return Decision.Refuse(ProjectRules.EntryNotFound(c.EntryId, "entryId"));
        }

        if (entry.Status != ProjectEntryStatus.Submitted)
        {
            return Decision.Refuse(NotSubmitted(entry, "entryId"));
        }

        return Decision.Emit(ProjectStreams.Entry(reads.Context.Company, c.EntryId), new ProjectEntryRejected(c.EntryId, entry.ProjectCode, c.Reason));
    }

    public static Decision Reverse(ReverseProjectEntry c, IReadContext reads)
    {
        if (ProjectRules.Entry(c.EntryId, reads) is not { } entry)
        {
            return Decision.Refuse(ProjectRules.EntryNotFound(c.EntryId, "entryId"));
        }

        if (entry.Status != ProjectEntryStatus.Approved)
        {
            return Decision.Refuse(new TypedError(
                ProjectErrors.EntryNotApproved,
                $"Entry {c.EntryId:D} is {entry.Status.ToString().ToLowerInvariant()}, not approved; only an approved entry is reversed.",
                "entryId",
                "entry-approved",
                new SuggestedCommand(ProjectRules.Name<RejectProjectEntry>(), "Reject a submitted entry instead.")));
        }

        if (entry.InvoiceNo is { } invoice)
        {
            return Decision.Refuse(new TypedError(
                ProjectErrors.EntryInvoiced,
                $"Entry {c.EntryId:D} is invoiced on {invoice}; credit the invoice first.",
                "entryId",
                "entry-not-invoiced",
                new SuggestedCommand("sales.post-credit-memo", $"Credit invoice {invoice}, then reverse the entry.")));
        }

        return Decision.Emit(ProjectStreams.Entry(reads.Context.Company, c.EntryId), new ProjectEntryReversed(c.EntryId, entry.ProjectCode));
    }

    private static TypedError NotSubmitted(ProjectEntryState entry, string field) => new(
        ProjectErrors.EntryNotSubmitted,
        $"Entry {entry.EntryId:D} is {entry.Status.ToString().ToLowerInvariant()}, not waiting for approval.",
        field,
        "entry-submitted");

    private static TypedError Blocked(ResourceState resource) => new(
        ProjectErrors.ResourceBlocked,
        $"Resource {resource.Name} is blocked.",
        "resourceId",
        "resource-not-blocked",
        new SuggestedCommand(ProjectRules.Name<UpdateResource>(), $"Unblock {resource.Name} first."));

    private static void CheckEntryId(Guid entryId, IReadContext reads, List<TypedError> errors)
    {
        if (entryId == Guid.Empty)
        {
            errors.Add(new TypedError(ProjectErrors.EntryIdRequired, "An entry needs an id.", "entryId", "id-required"));
        }
        else if (reads.Use<ProjectEntryState, bool>(ProjectStreams.Entry(reads.Context.Company, entryId), s => s is not null))
        {
            errors.Add(new TypedError(ProjectErrors.EntryExists, $"Entry {entryId:D} already exists.", "entryId", "entry-unique"));
        }
    }

    private static void CheckDescription(string? description, List<TypedError> errors)
    {
        if (ProjectRules.IsBlank(description))
        {
            errors.Add(new TypedError(ProjectErrors.DescriptionRequired, "Describe what was done.", "description", "description-required"));
        }
    }

    /// <summary>The project and task of an entry, checking the task, the billable flag and the project's dates.</summary>
    private static (ProjectState? Project, ProjectTask? Task) CheckProject(string projectCode, string taskCode, DateOnly date, bool? billable, IReadContext reads, List<TypedError> errors)
    {
        if (ProjectRules.Project(projectCode, reads) is not { } project)
        {
            errors.Add(ProjectRules.ProjectNotFound(projectCode, "projectCode"));
            return (null, null);
        }

        var task = project.Tasks.FirstOrDefault(t => t.Code == taskCode);
        if (task is null)
        {
            errors.Add(new TypedError(ProjectErrors.TaskNotFound, $"Project {project.ProjectCode} has no task '{taskCode}'.", "taskCode", "task-exists"));
        }

        if (billable == true && project.BillingMethod != BillingMethod.TimeAndMaterials)
        {
            errors.Add(new TypedError(
                ProjectErrors.BillableNotAllowed,
                $"Project {project.ProjectCode} is billed by its billing plan; its entries track cost only and are never billable.",
                "billable",
                "billable-by-method"));
        }

        if ((project.StartDate is { } start && date < start) || (project.EndDate is { } end && date > end))
        {
            errors.Add(new TypedError(
                ProjectErrors.OutsideProjectDates,
                $"{ProjectRules.Day(date)} is outside project {project.ProjectCode}'s dates.",
                "date",
                "entry-within-project-dates"));
        }

        return (project, task);
    }
}
