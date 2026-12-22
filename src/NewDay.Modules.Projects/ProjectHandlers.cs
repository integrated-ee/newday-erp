using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Projects;

/// <summary>Handlers of projects (spec services J11–J17), milestones (J45) and the project posting setup (J53).</summary>
internal static class ProjectHandlers
{
    public static Decision Create(CreateProject c, IReadContext reads)
    {
        if (ProjectRules.AccountingCurrency(reads) is not { } currency)
        {
            return Decision.Refuse(ProjectRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        var codeValid = ProjectRules.IsCode(c.ProjectCode);
        if (!codeValid)
        {
            errors.Add(new TypedError(
                ProjectErrors.ProjectCodeInvalid,
                $"'{c.ProjectCode}' is not a valid project code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.",
                "projectCode",
                "code-format"));
        }

        CheckName(c.Name, errors);
        if (c.CustomerId == Guid.Empty || !reads.Use<CustomerState, bool>(SalesStreams.Customer(company, c.CustomerId), s => s is not null))
        {
            errors.Add(ProjectRules.CustomerNotFound(c.CustomerId, "customerId"));
        }

        if (!ProjectRules.IsCode(c.ProductGroup) || !reads.Use<ProductPostingGroupState, bool>(FinanceStreams.ProductPostingGroup(company, c.ProductGroup), s => s is not null))
        {
            errors.Add(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Product posting group '{c.ProductGroup}' does not exist.",
                "productGroup",
                "product-group-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateProductPostingGroup))!, "Create the product posting group first.")));
        }

        if (!ProjectRules.IsCode(c.TaxCategory) || !reads.Use<TaxCategoryState, bool>(FinanceStreams.TaxCategory(company, c.TaxCategory), s => s is not null))
        {
            errors.Add(new TypedError(
                FinanceErrors.TaxCategoryNotFound,
                $"Tax category '{c.TaxCategory}' does not exist.",
                "taxCategory",
                "tax-category-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateTaxCategory))!, "Create the tax category first.")));
        }

        var draft = new ProjectState(
            c.ProjectCode,
            c.Name,
            c.CustomerId,
            c.BillingMethod,
            c.ProductGroup,
            c.TaxCategory,
            c.Tasks ?? [],
            c.Budget ?? [],
            c.BillingPlan ?? [],
            c.ResourcePrices ?? [],
            c.Dimensions ?? [],
            c.StartDate,
            c.EndDate,
            0m,
            0m,
            1);
        CheckContent(draft, stored: null, currency, checkTasks: true, checkBudget: true, checkPlan: true, checkPrices: true, checkDimensions: true, reads, errors);

        if (codeValid && reads.Use<ProjectState, bool>(ProjectStreams.Project(company, c.ProjectCode), s => s is not null))
        {
            errors.Add(new TypedError(
                ProjectErrors.ProjectExists,
                $"Project {c.ProjectCode} already exists.",
                "projectCode",
                "project-unique",
                new SuggestedCommand(ProjectRules.Name<UpdateProject>(), "Change the existing project instead.")));
        }

        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        return Decision.Save(ProjectStreams.Project(company, c.ProjectCode), WithTotals(draft, currency));
    }

    public static Decision Update(UpdateProject c, IReadContext reads)
    {
        if (ProjectRules.AccountingCurrency(reads) is not { } currency)
        {
            return Decision.Refuse(ProjectRules.CompanyNotFound());
        }

        if (ProjectRules.Project(c.ProjectCode, reads) is not { } state)
        {
            return Decision.Refuse(ProjectRules.ProjectNotFound(c.ProjectCode, "projectCode"));
        }

        var errors = new List<TypedError>();
        if (c.Name is not null)
        {
            CheckName(c.Name, errors);
        }

        if (c.ExpectedVersion is { } expected && expected != state.Version)
        {
            errors.Add(new TypedError(
                ProjectErrors.ProjectVersionConflict,
                string.Create(CultureInfo.InvariantCulture, $"Project {state.ProjectCode} is at version {state.Version}, not {expected}; reload it and apply the change again."),
                "expectedVersion",
                "version-current"));
        }

        var next = state with
        {
            Name = c.Name ?? state.Name,
            Tasks = c.Tasks ?? state.Tasks,
            Budget = c.Budget ?? state.Budget,
            BillingPlan = c.BillingPlan ?? state.BillingPlan,
            ResourcePrices = c.ResourcePrices ?? state.ResourcePrices,
            Dimensions = c.Dimensions ?? state.Dimensions,
            StartDate = c.StartDate is null ? state.StartDate : c.StartDate.Value,
            EndDate = c.EndDate is null ? state.EndDate : c.EndDate.Value,
        };
        CheckContent(
            next,
            state,
            currency,
            checkTasks: c.Tasks is not null,
            checkBudget: c.Budget is not null || c.Tasks is not null,
            checkPlan: c.BillingPlan is not null,
            checkPrices: c.ResourcePrices is not null,
            checkDimensions: c.Dimensions is not null,
            reads,
            errors);

        if (c.Tasks is not null)
        {
            var kept = next.Tasks.Select(t => t.Code).ToHashSet(StringComparer.Ordinal);
            var removed = state.Tasks.Select(t => t.Code).Where(code => !kept.Contains(code)).ToHashSet(StringComparer.Ordinal);
            var used = state.Tasks.Select(t => t.Code).Where(code => removed.Contains(code) && ProjectRules.TaskInUse(state.ProjectCode, code, reads)).ToArray();
            if (used.Length > 0)
            {
                errors.Add(new TypedError(
                    ProjectErrors.TaskInUse,
                    $"Task {string.Join(", ", used)} has entries and cannot be removed.",
                    "tasks",
                    "task-without-entries"));
            }
        }

        if (c.BillingPlan is not null && ProjectRules.Ledger(state.ProjectCode, reads) is { } ledger)
        {
            var locked = ledger.PlanLines
                .Where(p => p.InvoiceNo is not null || p.CompletedOn is not null)
                .Where(p => state.BillingPlan.FirstOrDefault(l => l.Code == p.Code) is not { } before || !next.BillingPlan.Contains(before))
                .Select(p => p.Code)
                .ToArray();
            if (locked.Length > 0)
            {
                errors.Add(new TypedError(
                    ProjectErrors.PlanLineLocked,
                    $"Plan line {string.Join(", ", locked)} is invoiced or completed and cannot be changed or removed.",
                    "billingPlan",
                    "plan-line-locked"));
            }
        }

        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        next = WithTotals(next, currency);
        return Same(next, state) ? Decision.None : Decision.Save(ProjectStreams.Project(reads.Context.Company, state.ProjectCode), next with { Version = state.Version + 1 });
    }

    public static Decision CompleteMilestone(CompleteProjectMilestone c, IReadContext reads)
    {
        if (ProjectRules.Project(c.ProjectCode, reads) is not { } project)
        {
            return Decision.Refuse(ProjectRules.ProjectNotFound(c.ProjectCode, "projectCode"));
        }

        if (project.BillingMethod != BillingMethod.Milestones)
        {
            return Decision.Refuse(ProjectRules.MethodMismatch(project, "milestone"));
        }

        if (project.BillingPlan.All(l => l.Code != c.LineCode))
        {
            return Decision.Refuse(PlanLineNotFound(project, c.LineCode, "lineCode"));
        }

        var progress = ProjectRules.Ledger(project.ProjectCode, reads)?.PlanLines.FirstOrDefault(p => p.Code == c.LineCode);
        if (progress?.CompletedOn is { } completed)
        {
            return Decision.Refuse(new TypedError(
                ProjectErrors.MilestoneAlreadyCompleted,
                $"Milestone {c.LineCode} was completed on {ProjectRules.Day(completed)}.",
                "lineCode",
                "milestone-completed-once"));
        }

        return Decision.Emit(ProjectStreams.Ledger(reads.Context.Company, project.ProjectCode), new ProjectMilestoneCompleted(project.ProjectCode, c.LineCode, c.CompletionDate));
    }

    public static Decision SetPostingSetup(SetProjectPostingSetup c, IReadContext reads)
    {
        if (ProjectRules.AccountingCurrency(reads) is null)
        {
            return Decision.Refuse(ProjectRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (PostingSetup.DirectPostingAccount(company, c.WipAccount, "wipAccount", reads).Error is { } wip)
        {
            errors.Add(wip);
        }

        if (PostingSetup.DirectPostingAccount(company, c.WipRevenueAccount, "wipRevenueAccount", reads).Error is { } revenue)
        {
            errors.Add(revenue);
        }

        if (c.WipAccount == c.WipRevenueAccount)
        {
            errors.Add(new TypedError(
                ProjectErrors.WipAccountsSame,
                "The WIP account and the WIP revenue account must differ.",
                "wipRevenueAccount",
                "wip-accounts-differ"));
        }

        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = ProjectStreams.Setup(company);
        var state = reads.Get<ProjectPostingSetupState>(stream);
        if (state is not null && state.WipAccount == c.WipAccount && state.WipRevenueAccount == c.WipRevenueAccount)
        {
            return Decision.None;
        }

        return Decision.Save(stream, new ProjectPostingSetupState(c.WipAccount, c.WipRevenueAccount, (state?.Version ?? 0) + 1));
    }

    internal static TypedError PlanLineNotFound(ProjectState project, string? code, string field) => new(
        ProjectErrors.PlanLineNotFound,
        $"Project {project.ProjectCode} has no billing plan line '{code}'.",
        field,
        "plan-line-exists");

    private static void CheckName(string? name, List<TypedError> errors)
    {
        if (ProjectRules.IsBlank(name))
        {
            errors.Add(new TypedError(ProjectErrors.ProjectNameRequired, "The project needs a name.", "name", "name-required"));
        }
    }

    /// <summary>
    /// Checks a project's tasks, budget, billing plan, resource prices, dates and dimensions. On a change (<paramref name="stored"/>
    /// given) a line is checked only when it changed against the stored ones (#360 item 2, <see cref="Changed{T}"/>): a line
    /// sent back as stored is not checked again, so a resource or dimension value that no longer exists does not refuse an
    /// Edit that never touched it. What holds for a list as a whole is always checked: at least one task, unique task and plan
    /// line codes, one price per resource, a dimension once, the plan by billing method, and every budget line's task among
    /// the project's tasks.
    /// </summary>
    private static void CheckContent(
        ProjectState p,
        ProjectState? stored,
        Currency currency,
        bool checkTasks,
        bool checkBudget,
        bool checkPlan,
        bool checkPrices,
        bool checkDimensions,
        IReadContext reads,
        List<TypedError> errors)
    {
        if (checkTasks)
        {
            if (p.Tasks.Count == 0)
            {
                errors.Add(new TypedError(ProjectErrors.TasksRequired, "A project needs at least one task.", "tasks", "tasks-required"));
            }

            var codes = new HashSet<string>(StringComparer.Ordinal);
            var changed = Changed(p.Tasks, stored?.Tasks);
            for (var i = 0; i < p.Tasks.Count; i++)
            {
                var task = p.Tasks[i];
                var path = FormattableString.Invariant($"tasks[{i}]");
                if (task is null)
                {
                    errors.Add(new TypedError(ProjectErrors.TaskCodeInvalid, "A task is missing.", path + ".code", "code-format"));
                    continue;
                }

                if (changed[i] && !ProjectRules.IsCode(task.Code))
                {
                    errors.Add(new TypedError(ProjectErrors.TaskCodeInvalid, $"'{task.Code}' is not a valid task code.", path + ".code", "code-format"));
                }
                else if (!codes.Add(task.Code))
                {
                    errors.Add(new TypedError(ProjectErrors.TaskDuplicate, $"Task {task.Code} is given twice.", path + ".code", "task-unique"));
                }

                if (changed[i] && ProjectRules.IsBlank(task.Name))
                {
                    errors.Add(new TypedError(ProjectErrors.TaskNameRequired, "A task needs a name.", path + ".name", "name-required"));
                }
            }
        }

        if (checkBudget)
        {
            var tasks = p.Tasks.Where(t => t is not null).Select(t => t.Code).ToHashSet(StringComparer.Ordinal);
            var changed = Changed(p.Budget, stored?.Budget);
            for (var i = 0; i < p.Budget.Count; i++)
            {
                var line = p.Budget[i];
                var path = FormattableString.Invariant($"budget[{i}]");
                if (line is null)
                {
                    errors.Add(new TypedError(ProjectErrors.BudgetTaskNotFound, "A budget line is missing.", path + ".taskCode", "budget-task-exists"));
                    continue;
                }

                // The project's own tasks, on every line: a task removed by this change takes its budget lines with it.
                if (!tasks.Contains(line.TaskCode ?? ""))
                {
                    errors.Add(new TypedError(ProjectErrors.BudgetTaskNotFound, $"The project has no task '{line.TaskCode}'.", path + ".taskCode", "budget-task-exists"));
                }

                if (!changed[i])
                {
                    continue;
                }

                if (line.ResourceId is { } resource && !ProjectRules.ResourceExists(resource, reads))
                {
                    errors.Add(ProjectRules.ResourceNotFound(resource, path + ".resourceId"));
                }

                if (line.Quantity <= 0m || !ProjectRules.HasDecimals(line.Quantity, ProjectRules.UnitDecimals))
                {
                    errors.Add(new TypedError(ProjectErrors.BudgetQuantityInvalid, "A budget quantity must be more than 0, with at most 6 decimals.", path + ".quantity", "quantity-valid"));
                }

                if (!ProjectRules.IsUnitAmount(line.UnitCost))
                {
                    errors.Add(new TypedError(ProjectErrors.BudgetPriceInvalid, "A budget unit cost must be 0 or more, with at most 6 decimals.", path + ".unitCost", "unit-amount-valid"));
                }

                if (!ProjectRules.IsUnitAmount(line.UnitPrice))
                {
                    errors.Add(new TypedError(ProjectErrors.BudgetPriceInvalid, "A budget unit price must be 0 or more, with at most 6 decimals.", path + ".unitPrice", "unit-amount-valid"));
                }
            }
        }

        if (checkPlan)
        {
            if (p.BillingMethod == BillingMethod.TimeAndMaterials && p.BillingPlan.Count > 0)
            {
                errors.Add(new TypedError(
                    ProjectErrors.BillingPlanNotAllowed,
                    "A time-and-materials project is billed from its entries and has no billing plan.",
                    "billingPlan",
                    "billing-plan-by-method"));
            }
            else if (p.BillingMethod != BillingMethod.TimeAndMaterials && p.BillingPlan.Count == 0)
            {
                errors.Add(new TypedError(
                    ProjectErrors.BillingPlanRequired,
                    "A fixed-price or milestone project needs a billing plan.",
                    "billingPlan",
                    "billing-plan-by-method"));
            }

            var codes = new HashSet<string>(StringComparer.Ordinal);
            var changed = Changed(p.BillingPlan, stored?.BillingPlan);
            for (var i = 0; i < p.BillingPlan.Count; i++)
            {
                var line = p.BillingPlan[i];
                var path = FormattableString.Invariant($"billingPlan[{i}]");
                if (line is null || (changed[i] && !ProjectRules.IsCode(line.Code)))
                {
                    errors.Add(new TypedError(ProjectErrors.PlanLineCodeInvalid, $"'{line?.Code}' is not a valid plan line code.", path + ".code", "code-format"));
                    continue;
                }

                if (!codes.Add(line.Code))
                {
                    errors.Add(new TypedError(ProjectErrors.PlanLineDuplicate, $"Plan line {line.Code} is given twice.", path + ".code", "plan-line-unique"));
                }

                if (!changed[i])
                {
                    continue;
                }

                if (ProjectRules.IsBlank(line.Description))
                {
                    errors.Add(new TypedError(ProjectErrors.PlanLineDescriptionRequired, "A plan line needs a description.", path + ".description", "description-required"));
                }

                if (line.Amount <= 0m || !ProjectRules.HasDecimals(line.Amount, currency.Decimals))
                {
                    errors.Add(new TypedError(
                        ProjectErrors.PlanLineAmountInvalid,
                        string.Create(CultureInfo.InvariantCulture, $"A plan line amount must be more than 0 with at most {currency.Decimals} decimals."),
                        path + ".amount",
                        "amount-valid"));
                }
            }
        }

        if (checkPrices)
        {
            var seen = new HashSet<Guid>();
            var changed = Changed(p.ResourcePrices, stored?.ResourcePrices);
            for (var i = 0; i < p.ResourcePrices.Count; i++)
            {
                var price = p.ResourcePrices[i];
                var path = FormattableString.Invariant($"resourcePrices[{i}]");
                if (price is null)
                {
                    continue;
                }

                if (!seen.Add(price.ResourceId))
                {
                    errors.Add(new TypedError(ProjectErrors.ResourcePriceDuplicate, $"Resource {price.ResourceId:D} has two prices.", path + ".resourceId", "resource-price-unique"));
                }
                else if (changed[i] && !ProjectRules.ResourceExists(price.ResourceId, reads))
                {
                    errors.Add(ProjectRules.ResourceNotFound(price.ResourceId, path + ".resourceId"));
                }

                if (changed[i] && !ProjectRules.IsUnitAmount(price.UnitPrice))
                {
                    errors.Add(new TypedError(ProjectErrors.ResourcePriceInvalid, "A unit price must be 0 or more, with at most 6 decimals.", path + ".unitPrice", "unit-price-valid"));
                }
            }
        }

        if (p.StartDate is { } start && p.EndDate is { } end && end < start)
        {
            errors.Add(new TypedError(ProjectErrors.EndBeforeStart, "The end date is before the start date.", "endDate", "end-not-before-start"));
        }

        if (checkDimensions && p.Dimensions.Count > 0)
        {
            // The set is resolved whole; what it says about a value sent back as stored (its dimension or value no longer
            // exists) is left out. A dimension given twice is the set's, whichever value changed.
            var changed = Changed(p.Dimensions, stored?.Dimensions);
            errors.AddRange(DimensionSets.Resolve(reads.Context.Company, p.Dimensions, "dimensions", reads).Errors
                .Where(e => e.Code == FinanceErrors.DimensionSetDuplicateDimension || LineIndex(e.Field, "dimensions") is not { } i || i >= changed.Length || changed[i]));
        }
    }

    /// <summary>
    /// Which of the <paramref name="lines"/> changed against the <paramref name="stored"/> ones (#360 item 2): a line equal in
    /// value to a stored line not matched yet is unchanged; any other line (edited, added, or a second copy of a stored line)
    /// changed. Lines are records of values, so 40 equals 40.00, and a line keeps counting as unchanged when another line is
    /// removed before it or the lines are reordered. Without stored lines (a new project) every line changed.
    /// </summary>
    private static bool[] Changed<T>(IReadOnlyList<T> lines, IReadOnlyList<T>? stored)
        where T : class
    {
        var unmatched = new List<T>(stored ?? []);
        var changed = new bool[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            var at = lines[i] is { } line ? unmatched.IndexOf(line) : -1;
            if (at < 0)
            {
                changed[i] = true;
            }
            else
            {
                unmatched.RemoveAt(at);
            }
        }

        return changed;
    }

    /// <summary>The line index in an error's field <c>{list}[{index}]…</c>, or null for a field that names no line of the list.</summary>
    private static int? LineIndex(string? field, string list)
    {
        if (field is null || !field.StartsWith(list + "[", StringComparison.Ordinal))
        {
            return null;
        }

        var end = field.IndexOf(']', list.Length + 1);
        return end > list.Length + 1 && int.TryParse(field.AsSpan(list.Length + 1, end - list.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            ? index
            : null;
    }

    private static ProjectState WithTotals(ProjectState p, Currency currency) => p with
    {
        BudgetCost = p.Budget.Sum(l => ProjectRules.Round(l.Quantity * l.UnitCost, currency)),
        BudgetValue = p.Budget.Sum(l => ProjectRules.Round(l.Quantity * l.UnitPrice, currency)),
    };

    private static bool Same(ProjectState a, ProjectState b) =>
        a.Name == b.Name
        && a.Tasks.SequenceEqual(b.Tasks)
        && a.Budget.SequenceEqual(b.Budget)
        && a.BillingPlan.SequenceEqual(b.BillingPlan)
        && a.ResourcePrices.SequenceEqual(b.ResourcePrices)
        && a.Dimensions.SequenceEqual(b.Dimensions)
        && a.StartDate == b.StartDate
        && a.EndDate == b.EndDate;
}
