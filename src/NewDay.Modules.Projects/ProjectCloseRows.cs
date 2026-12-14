namespace NewDay.Modules.Projects;

/// <summary>
/// The rows the period close reads to find the projects that can still block at a period end
/// (docs/specs/slice-4/period-close.md decision 19, #318). Every row is a synchronous projection of one of 16 buckets per
/// company: the unsigned 64-bit FNV-1a hash of the project code's UTF-16 code units (offset basis
/// 14695981039346656037, prime 1099511628211) modulo 16, written as two digits <c>00</c> to <c>15</c>. Rows hold project
/// codes, plan line codes, counts, flags and dates only, in ordinal order of the code; never a name or an amount.
/// </summary>
/// <remarks>#318 compile stub: the shapes and names the tests read; nothing registers or writes these rows yet.</remarks>
public static class ProjectCloseRows
{
    /// <summary><c>projects.wip-open/{company}:{bucket}</c>: the projects with unbilled entries or posted WIP (conditions a and b).</summary>
    public const string WipOpenCategory = "projects.wip-open";

    /// <summary><c>projects.invoiced-month/{company}:{yyyy-MM}:{bucket}</c>: the projects with an invoice posted in that month (condition c).</summary>
    public const string InvoicedMonthCategory = "projects.invoiced-month";

    /// <summary><c>projects.invoiced-months/{company}:{bucket}</c>: the months for which an invoiced-month row of the bucket exists.</summary>
    public const string InvoicedMonthsCategory = "projects.invoiced-months";

    /// <summary><c>projects.billing-plans/{company}:{bucket}</c>: a record projection of the fixed-price and milestone projects' plan line codes.</summary>
    public const string BillingPlansCategory = "projects.billing-plans";

    /// <summary><c>projects.plan-invoiced/{company}:{bucket}</c>: the plan line codes the project ledger shows as invoiced now.</summary>
    public const string PlanInvoicedCategory = "projects.plan-invoiced";
}

/// <summary>A row of <see cref="ProjectCloseRows.WipOpenCategory"/>: the bucket's projects with unbilled entries or posted WIP, by code.</summary>
/// <param name="Projects">The projects listed, in ordinal order of the code.</param>
public sealed record ProjectWipOpenRow(IReadOnlyList<ProjectWipOpen> Projects);

/// <summary>A project in a <see cref="ProjectWipOpenRow"/>.</summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="UnbilledEntries">The number of entries in the project's <c>projects.unbilled</c> row.</param>
/// <param name="WipPosted">True while the project's posted WIP is not 0.</param>
public sealed record ProjectWipOpen(string ProjectCode, int UnbilledEntries, bool WipPosted);

/// <summary>A row of <see cref="ProjectCloseRows.InvoicedMonthCategory"/>: the bucket's projects invoiced in the month, by code. Never shrinks.</summary>
/// <param name="Projects">The projects listed, in ordinal order of the code.</param>
public sealed record ProjectInvoicedMonthRow(IReadOnlyList<ProjectInvoicedInMonth> Projects);

/// <summary>A project in a <see cref="ProjectInvoicedMonthRow"/>.</summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="LatestPosting">The latest posting date of its invoices in that month.</param>
public sealed record ProjectInvoicedInMonth(string ProjectCode, DateOnly LatestPosting);

/// <summary>A row of <see cref="ProjectCloseRows.InvoicedMonthsCategory"/>: the months (<c>yyyy-MM</c>, ordinal order) with an invoiced-month row of the bucket. Never shrinks.</summary>
/// <param name="Months">The months as <c>yyyy-MM</c>.</param>
public sealed record ProjectInvoicedMonthsRow(IReadOnlyList<string> Months);

/// <summary>A row of <see cref="ProjectCloseRows.BillingPlansCategory"/> or <see cref="ProjectCloseRows.PlanInvoicedCategory"/>: projects and plan line codes, by project code.</summary>
/// <param name="Projects">The projects listed, in ordinal order of the code.</param>
public sealed record ProjectPlanLinesRow(IReadOnlyList<ProjectPlanLines> Projects);

/// <summary>A project's plan line codes in a <see cref="ProjectPlanLinesRow"/>.</summary>
/// <param name="ProjectCode">The project.</param>
/// <param name="LineCodes">The plan line codes, in ordinal order.</param>
public sealed record ProjectPlanLines(string ProjectCode, IReadOnlyList<string> LineCodes);
