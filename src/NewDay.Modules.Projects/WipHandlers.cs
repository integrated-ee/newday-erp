using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Projects;

/// <summary>
/// Project work in progress (spec services J53–J60, open question 3): the sales value of earned, unbilled work as of a
/// date, posted as the change since the project's last WIP posting: the WIP account (party <c>project:{code}</c>)
/// against the WIP revenue account of the project posting setup, with the project's dimensions on both lines.
/// </summary>
internal static class WipHandlers
{
    public static Decision Post(PostProjectWip c, IReadContext reads)
    {
        if (ProjectRules.AccountingCurrency(reads) is not { } currency)
        {
            return Decision.Refuse(ProjectRules.CompanyNotFound());
        }

        if (ProjectRules.Project(c.ProjectCode, reads) is not { } project)
        {
            return Decision.Refuse(ProjectRules.ProjectNotFound(c.ProjectCode, "projectCode"));
        }

        var company = reads.Context.Company;
        if (reads.Get<ProjectPostingSetupState>(ProjectStreams.Setup(company)) is not { } setup)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.SetupMissingAccount,
                "The company has no project posting setup: no WIP account and no WIP revenue account.",
                rule: "project-posting-setup-set",
                suggestion: new SuggestedCommand(ProjectRules.Name<SetProjectPostingSetup>(), "Set the WIP account and the WIP revenue account first.")));
        }

        var ledger = ProjectRules.Ledger(project.ProjectCode, reads);
        if (BeforeLast(ledger, c.AsOf) is { } last)
        {
            return Decision.Refuse(new TypedError(
                ProjectErrors.WipAsOfBeforeLast,
                $"Project {project.ProjectCode}'s WIP was last posted as of {ProjectRules.Day(last)}; the as-of date does not go back.",
                "asOf",
                "wip-as-of-not-before-last"));
        }

        var (wip, previous, held, moved) = Change(project, ledger, setup, c.AsOf, reads, readHeld: true);
        var change = wip - previous;
        var accountsStream = ProjectStreams.WipAccounts(company, project.ProjectCode);
        if (change == 0m && !moved)
        {
            return Decision.None;
        }

        var errors = new List<TypedError>();
        string[] accounts = moved
            ? [held!.WipAccount, held.WipRevenueAccount, setup.WipAccount, setup.WipRevenueAccount]
            : [setup.WipAccount, setup.WipRevenueAccount];
        foreach (var account in accounts.Distinct(StringComparer.Ordinal))
        {
            if (PostingSetup.DirectPostingAccount(company, account, null, reads).Error is { } accountError)
            {
                errors.Add(accountError);
            }
        }

        var resolved = DimensionSets.Resolve(company, project.Dimensions, "dimensions", reads);
        errors.AddRange(resolved.Errors);
        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var postingDate = c.PostingDate ?? c.AsOf;
        var dimensions = resolved.Dimensions ?? Dimensions.None;
        var party = ProjectStreams.Party(project.ProjectCode);
        var lines = new List<JournalLine>();
        void Move(string wipAccount, string revenueAccount, decimal amount)
        {
            if (amount != 0m)
            {
                lines.Add(new JournalLine(wipAccount, new Money(amount, currency), dimensions, Party: party));
                lines.Add(new JournalLine(revenueAccount, new Money(-amount, currency), dimensions));
            }
        }

        if (moved)
        {
            // The setup moved since the last posting: the posted WIP leaves the old accounts, the new WIP goes onto the
            // setup's, so the WIP account's balance for the project is always the WIP of its last posting.
            Move(held!.WipAccount, held.WipRevenueAccount, -previous);
            Move(setup.WipAccount, setup.WipRevenueAccount, wip);
        }
        else
        {
            Move(setup.WipAccount, setup.WipRevenueAccount, change);
        }

        var decision = Decision.Emit(ProjectStreams.Ledger(company, project.ProjectCode), new ProjectWipPosted(project.ProjectCode, c.AsOf, postingDate, wip, previous, change));
        if (resolved.Registration is { } registration)
        {
            decision = decision.AndEmit(registration.Stream, registration.Event);
        }

        if (held is null || held.WipAccount != setup.WipAccount || held.WipRevenueAccount != setup.WipRevenueAccount)
        {
            decision = decision.AndSave(accountsStream, new ProjectWipAccountsState(project.ProjectCode, setup.WipAccount, setup.WipRevenueAccount, (held?.Version ?? 0) + 1));
        }

        return lines.Count == 0
            ? decision
            : decision.AndPost(new JournalEntry(postingDate, lines, project.ProjectCode, $"WIP {project.ProjectCode} as of {ProjectRules.Day(c.AsOf)}"));
    }

    /// <summary>The project's last WIP as-of date when <paramref name="asOf"/> is before it (WIP cannot be posted as of it); null otherwise.</summary>
    internal static DateOnly? BeforeLast(ProjectLedgerState? ledger, DateOnly asOf) => ledger?.WipAsOf is { } last && asOf < last ? last : null;

    /// <summary>
    /// What <c>project.post-wip</c> as of <paramref name="asOf"/> would move: the WIP, the WIP posted so far, the accounts
    /// it was posted to, and whether the setup moved them. It posts exactly when the WIP changed or the accounts moved; the
    /// close blocker (spec period-close PC30–PC35) asks the same, so the blocker and its fix cannot disagree.
    /// </summary>
    /// <param name="project">The project.</param>
    /// <param name="ledger">Its ledger.</param>
    /// <param name="setup">The company's project posting setup.</param>
    /// <param name="asOf">The as-of date.</param>
    /// <param name="reads">The read context.</param>
    /// <param name="readHeld">
    /// False to skip the accounts the posted WIP sits on when it is 0 (period-close decision 19, #318): moved accounts need
    /// posted WIP, so the close does not read them then. <c>project.post-wip</c> passes true and reads them always.
    /// </param>
    internal static (decimal Wip, decimal Previous, ProjectWipAccountsState? Held, bool Moved) Change(
        ProjectState project, ProjectLedgerState? ledger, ProjectPostingSetupState setup, DateOnly asOf, IReadContext reads, bool readHeld)
    {
        var wip = Wip(project, ledger, asOf, reads);
        var previous = ledger?.PostedWip ?? 0m;
        var held = readHeld || previous != 0m
            ? reads.Get<ProjectWipAccountsState>(ProjectStreams.WipAccounts(reads.Context.Company, project.ProjectCode))
            : null;
        var moved = previous != 0m && held is not null && (held.WipAccount != setup.WipAccount || held.WipRevenueAccount != setup.WipRevenueAccount);
        return (wip, previous, held, moved);
    }

    /// <summary>
    /// The sales value of the project's earned, unbilled work as of <paramref name="asOf"/>: approved billable entries
    /// dated on or before it (time and materials), fixed-price plan lines dated on or before it, milestones completed
    /// on or before it, each unless invoiced as of it. Work is invoiced as of a date when an invoice posted on or before
    /// it billed the work and no credit memo posted on or before it credited that invoice: WIP is the state as of the
    /// date, so a credit after it does not change it (spec services J56, J58, open question 16).
    /// </summary>
    /// <remarks>
    /// Read without a row that grows with the project's history (#286): the unbilled row (work not on any uncredited
    /// invoice now), plus the work of the uncredited invoices posted after the date (not invoiced yet as of it), minus the
    /// work of the invoices posted on or before the date and credited after it (still invoiced as of it). Only the
    /// invoice links and entries of those invoices are read; the ledger names them.
    /// </remarks>
    private static decimal Wip(ProjectState project, ProjectLedgerState? ledger, DateOnly asOf, IReadContext reads)
    {
        var invoices = ledger?.Invoices ?? [];
        var creditedAfter = (ledger?.Credits ?? []).Where(c => c.PostingDate > asOf).Select(c => c.InvoiceNo).ToHashSet(StringComparer.Ordinal);
        var stillInvoiced = invoices
            .Where(i => i.PostingDate <= asOf && i.CreditMemoNo is not null && creditedAfter.Contains(i.InvoiceNo))
            .Select(i => ProjectRules.InvoiceLink(i.InvoiceNo, reads))
            .OfType<ProjectInvoiceLink>()
            .ToArray();

        if (project.BillingMethod == BillingMethod.TimeAndMaterials)
        {
            var invoicedThen = stillInvoiced.SelectMany(l => l.EntryIds).ToHashSet();
            var unbilledNow = (ProjectRules.Unbilled(project.ProjectCode, reads)?.Entries ?? []).Select(e => (e.EntryId, e.Date, e.Value));
            var invoicedLater = invoices
                .Where(i => i.PostingDate > asOf && i.CreditMemoNo is null)
                .Select(i => ProjectRules.InvoiceLink(i.InvoiceNo, reads))
                .OfType<ProjectInvoiceLink>()
                .SelectMany(l => l.EntryIds)
                .Select(id => ProjectRules.Entry(id, reads))
                .OfType<ProjectEntryState>()
                .Where(e => e.Status == ProjectEntryStatus.Approved && e.Billable)
                .Select(e => (e.EntryId, e.Date, e.Value));
            return unbilledNow.Concat(invoicedLater)
                .Where(e => e.Date <= asOf && !invoicedThen.Contains(e.EntryId))
                .DistinctBy(e => e.EntryId)
                .Sum(e => e.Value);
        }

        static bool InvoicedBy(string? invoiceNo, DateOnly? invoicedOn, DateOnly asOf) => invoiceNo is not null && invoicedOn <= asOf;

        var linesInvoicedThen = stillInvoiced.SelectMany(l => l.PlanLineCodes).ToHashSet(StringComparer.Ordinal);
        var progress = ledger?.PlanLines ?? [];
        return project.BillingPlan
            .Select(line => (Line: line, Progress: progress.FirstOrDefault(p => p.Code == line.Code)))
            .Where(l => (project.BillingMethod == BillingMethod.FixedPrice ? l.Line.Date <= asOf : l.Progress?.CompletedOn <= asOf)
                && !InvoicedBy(l.Progress?.InvoiceNo, l.Progress?.InvoicedOn, asOf)
                && !linesInvoicedThen.Contains(l.Line.Code))
            .Sum(l => l.Line.Amount);
    }
}
