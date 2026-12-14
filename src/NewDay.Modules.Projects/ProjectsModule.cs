using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Projects;

/// <summary>
/// The Projects module (spec docs/specs/slice-3/services.md): resources with dated cost and sales prices, projects with
/// tasks, budget, billing method and billing plan, time and expense entries with approval by a person, project billing
/// through <c>sales.post-invoice</c> (time and materials, fixed price, milestones), crediting through
/// <c>sales.post-credit-memo</c>, and project work in progress. Country-neutral: accounts come from the finance setup and
/// the project posting setup, tax from the sales posting engine, holidays from the finance calendar slot.
/// </summary>
public sealed class ProjectsModule : IModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "projects";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Projects", "Projektid", "Projects, time and expenses.", "Projektid, aeg ja kulud."));
        builder
            .Provide(PersonalDataSlots.Subjects, new ResourcePersonalData())
            .Event<ProjectTimeRecorded>()
            .Event<ProjectExpenseRecorded>()
            .Event<ProjectEntryApproved>()
            .Event<ProjectEntryRejected>()
            .Event<ProjectEntryReversed>()
            .Event<ProjectEntryInvoiced>()
            .Event<ProjectEntryInvoiceCredited>()
            .Event<ProjectMilestoneCompleted>()
            .Event<ProjectInvoiced>()
            .Event<ProjectInvoiceCredited>()
            .Event<ProjectWipPosted>()
            .Event<ProjectBillingRequested>()
            .Record<ResourceState>(ProjectStreams.ResourceCategory)
            .Record<ProjectState>(ProjectStreams.ProjectCategory)
            .RecordDirectory(ProjectStreams.DirectoryCategory, ProjectStreams.ProjectCategory, ProjectStreams.CompanyPart)
            .Record<ProjectPostingSetupState>(ProjectStreams.SetupCategory)
            .Record<ProjectWipAccountsState>(ProjectStreams.WipAccountsCategory)
            .Record<ProjectBillingSettingsState>(ProjectStreams.BillingSettingsCategory)
            .Record<ResourceRoleState>(ProjectStreams.ResourceRoleCategory)
            .RecordDirectory(ProjectStreams.ResourceRoleDirectoryCategory, ProjectStreams.ResourceRoleCategory, ProjectStreams.CompanyPart)
            .Projection<ProjectEntryState>(ProjectStreams.EntryCategory, ProjectFolds.ApplyEntry)
            .Projection<ProjectLedgerState>(ProjectStreams.LedgerCategory, ProjectFolds.ApplyLedger)
            .Projection<ProjectBillingState>(ProjectStreams.BillingCategory, ProjectFolds.ApplyBilling)
            .SyncProjection<ProjectPosition>(ProjectStreams.PositionCategory, [.. ProjectFolds.EntryEvents, .. ProjectFolds.LedgerEvents], ProjectFolds.ProjectKey, ProjectFolds.ApplyPosition)
            .SyncProjection<ProjectUnbilledEntries>(ProjectStreams.UnbilledCategory, ProjectFolds.UnbilledEvents, ProjectFolds.ProjectKey, ProjectFolds.ApplyUnbilled)
            .SyncProjection<ProjectTaskUse>(ProjectStreams.TaskUseCategory, ProjectFolds.RecordedEvents, ProjectFolds.TaskUseKey, ProjectFolds.ApplyTaskUse)
            .SyncProjection<ProjectTimeRecorded, ResourceDayState>(
                ProjectStreams.ResourceDayCategory,
                (stream, e) => ProjectStreams.CompanyPart(stream) + ":" + e.ResourceId.ToString("D") + ":" + ProjectRules.Day(e.Date),
                ProjectFolds.ApplyResourceDay)
            .SyncProjection<ProjectInvoiced, ProjectInvoiceLink>(
                ProjectStreams.InvoiceLinkCategory,
                (stream, e) => ProjectStreams.CompanyPart(stream) + ":" + Uri.EscapeDataString(e.InvoiceNo),
                ProjectFolds.ApplyInvoiceLink)

            // The rows the period close finds its candidates in (spec period-close decision 19, #318).
            .SyncProjectionByKeys<ProjectWipOpenRow>(ProjectCloseRows.WipOpenCategory, ProjectCloseFolds.WipOpenEvents, ProjectCloseFolds.WipOpenKeys, ProjectCloseFolds.FoldWipOpen)
            .SyncProjectionByKeys<ProjectInvoicedMonthRow>(ProjectCloseRows.InvoicedMonthCategory, ProjectCloseFolds.InvoicedEvents, ProjectCloseFolds.InvoicedMonthKeys, ProjectCloseFolds.FoldInvoicedMonth)
            .SyncProjectionByKeys<ProjectInvoicedMonthsRow>(ProjectCloseRows.InvoicedMonthsCategory, ProjectCloseFolds.InvoicedEvents, ProjectCloseFolds.InvoicedMonthsKeys, ProjectCloseFolds.FoldInvoicedMonths)
            .SyncProjectionByKeys<ProjectPlanLinesRow>(ProjectCloseRows.PlanInvoicedCategory, ProjectCloseFolds.PlanInvoicedEvents, ProjectCloseFolds.PlanInvoicedKeys, ProjectCloseFolds.FoldPlanInvoiced)
            .RecordProjection<ProjectState, ProjectPlanLinesRow>(ProjectCloseRows.BillingPlansCategory, ProjectStreams.ProjectCategory, ProjectCloseFolds.BillingPlanKeys, ProjectCloseFolds.FoldBillingPlans)
            .Handle<CreateResource>(ResourceHandlers.Create)
            .Handle<UpdateResource>(ResourceHandlers.Update)
            .Handle<SetResourcePrice>(ResourceHandlers.SetPrice)
            .Handle<CreateProject>(ProjectHandlers.Create)
            .Handle<UpdateProject>(ProjectHandlers.Update)
            .Handle<CompleteProjectMilestone>(ProjectHandlers.CompleteMilestone)
            .Handle<SetProjectPostingSetup>(ProjectHandlers.SetPostingSetup)
            .Handle<SetProjectBillingSettings>(InvoiceLinePersonHandlers.SetBillingSettings)
            .Handle<SetProjectInvoiceLinePerson>(InvoiceLinePersonHandlers.SetInvoiceLinePerson)
            .Handle<CreateResourceRole>(InvoiceLinePersonHandlers.CreateRole)
            .Handle<UpdateResourceRole>(InvoiceLinePersonHandlers.UpdateRole)
            .Validate(new InvoiceLinePersonHandlers.RestoreGuard())
            .Handle<RecordProjectTime>(EntryHandlers.RecordTime)
            .Handle<RecordProjectExpense>(EntryHandlers.RecordExpense)
            .Handle<ApproveProjectEntries>(EntryHandlers.Approve)
            .Handle<RejectProjectEntry>(EntryHandlers.Reject)
            .Handle<ReverseProjectEntry>(EntryHandlers.Reverse)
            .Handle<InvoiceProjectTimeAndExpenses>(BillingHandlers.InvoiceTimeAndExpenses)
            .Handle<InvoiceProjectBillingPlan>(BillingHandlers.InvoiceBillingPlan)
            .Handle<PostProjectWip>(WipHandlers.Post)
            .Provide(PeriodSlots.CloseBlockers, new WipCloseBlockers())
            .React(new BillingHandlers.Reactor())
            .Contribute(new BillingHandlers.InvoiceContributor())
            .Contribute(new BillingHandlers.CreditContributor())

            // What a time or expense line of a project invoice says (spec invoice-line-person-names decision 7).
            .DecisionRule(
                ProjectSlots.InvoiceLineText,
                ModuleTexts.Of("Invoice line text", "Arve rea tekst"),
                ModuleTexts.Of("What a time or expense line of a project invoice says.", "Mida projekti arve aja- või kulurida ütleb."));
        ProjectReads.Register(builder);
    }
}
