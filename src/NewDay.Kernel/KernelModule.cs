using System.Globalization;

namespace NewDay.Kernel;

/// <summary>
/// What the kernel itself registers in every catalog, ahead of the installed modules: the period
/// calendar (<c>period.*</c>), number series definitions (<c>number-series.define</c>), the generic
/// set-back of versioned master data (<c>record.restore-version</c>), schedules (<c>schedule.*</c>), the tenant's
/// feature flags and release ring (<c>feature.*</c>, <c>release-ring.set</c>) and a company's archive
/// (<c>company.archive</c>, <c>company.unarchive</c>). These are
/// kernel rules every company depends on, so they cannot be left out by a host that forgets a module.
/// They are not listed in <see cref="ModuleCatalog.Modules"/>.
/// </summary>
internal sealed class KernelModule(ModuleCatalog catalog) : IModule
{
    /// <summary>The module name the built-ins register under; no installed module may use it.</summary>
    public const string ModuleName = "kernel";

    private static readonly ScheduleHandlers.ZoneDefaulter ScheduleZones = new();

    private readonly ScheduleHandlers _schedules = new(catalog);
    private readonly CustomFieldRules _customFields = new(catalog);

    private readonly PolicyHandlers _policies = new(catalog);

    public string Name => ModuleName;

    /// <summary>True for the stream categories only the kernel's own handlers may write.</summary>
    public static bool OwnsCategory(string category) =>
        category is Periods.Category or NumberSeries.DefinitionCategory or Schedules.Category or Schedules.RunCategory
            or PersonalDataStreams.SubjectCategory or PersonalDataLedgers.Category
            or FeatureFlags.Category or FeatureFlags.RingCategory or CompanyArchive.Category
            or Policies.Category or SecondPerson.Category or Approvals.Category or Notices.Category
            or CustomFields.Category or RuleBindings.Category or Numbering.PrefixesCategory;

    public void Register(IModuleBuilder builder) => builder
        .Event<PeriodOpened>()
        .Event<PeriodSoftClosed>()
        .Event<PeriodClosed>()
        .Event<PeriodReopened>()
        .Event<NumberSeriesDefined>()
        .Projection<PeriodCalendar>(Periods.Category, PeriodCalendar.Apply)
        .Projection<NumberSeriesState>(NumberSeries.DefinitionCategory, (state, e) => e is NumberSeriesDefined d ? new NumberSeriesState(d.Code, d.Prefix, d.Width) : state)
        .Handle<OpenPeriod>(Open)
        .Handle<SoftClosePeriod>(SoftClose)
        .Handle<ClosePeriod>(Close)
        .Handle<ReopenPeriod>(Reopen)
        .Handle<DefineNumberSeries>(NumberSeriesFamilies.Define)
        // Number series families (#549, docs/specs/reservation-due-date-numbering-rules.md Model §3): the company's
        // prefixes record, the system's index of it and the decision rule numbering.series.
        .InternalRecord<NumberSeriesPrefixesState>(Numbering.PrefixesCategory)
        .Handle<IndexNumberSeriesPrefixes>(NumberSeriesFamilies.Index)
        .DecisionRule(
            KernelSlots.SeriesChoice,
            ModuleTexts.Of("Number series choice", "Numbriseeria valik"),
            ModuleTexts.Of(
                "Which number series a new document draws from. Built-in: the document's default series.",
                "Millisest numbriseeriast uus dokument numbri saab. Sisseehitatud reegel: dokumendi vaikeseeria."))
        .Handle<RestoreRecordVersion>(Restore)
        // Schedules (#38): records, run streams and their commands; offered on the surfaces by SchedulerModule.
        .Event<ScheduleRunRecorded>()
        .Record<ScheduleState>(Schedules.Category)
        .Projection<ScheduleRunState>(Schedules.RunCategory, ScheduleHandlers.ApplyRun)
        .Handle<CreateSchedule>(_schedules.Create)
        .Handle<UpdateSchedule>(_schedules.Update)
        // A recurrence without a zone takes the company's when the schedule is saved (spec company-time-zone Z21–Z25).
        .Default<CreateSchedule>(ScheduleZones)
        .Default<UpdateSchedule>(ScheduleZones)
        .Handle<PauseSchedule>(ScheduleHandlers.Pause)
        .Handle<ResumeSchedule>(_schedules.Resume)
        .Handle<RecordScheduleRun>(ScheduleHandlers.RecordRun)
        // Personal data (#51): erasure, export and the kernel's own follow-ups of an erasure.
        .Event<PersonalDataErased>()
        .Event<PersonalDataDocumentKeyShredded>()
        .Event<PersonalDataExported>()
        .Event<PersonalDataErasureReapplied>()
        .Projection<PersonalDataSubjectState>(PersonalDataStreams.SubjectCategory, PersonalDataSubjectState.Apply)
        .Projection<PersonalDataLedger>(PersonalDataLedgers.Category, (state, _) => state)
        .Handle<ErasePersonalData>((c, reads) => PersonalDataRules.Erase(c, reads, catalog.PersonalDataKinds))
        .Handle<ExportPersonalData>((c, reads) => PersonalDataRules.Export(c, reads, catalog.PersonalDataKinds))
        .Handle<ShredPersonalDataDocumentKey>(PersonalDataRules.ShredDocumentKey)
        .Handle<ReapplyPersonalDataErasure>(PersonalDataRules.Reapply)
        // Feature flags and release rings (#39): tenant records and their person-only commands; offered by FeatureFlagsModule.
        .Record<FeatureSetState>(FeatureFlags.Category)
        .Record<ReleaseRingState>(FeatureFlags.RingCategory)
        .Handle<EnableFeature>(FeatureFlagHandlers.Enable)
        .Handle<DisableFeature>(FeatureFlagHandlers.Disable)
        .Handle<SetReleaseRing>(FeatureFlagHandlers.SetRing)
        // Archiving a company (#699, docs/specs/company-archive.md): the company's archive record and its two commands;
        // offered by CompanyArchiveModule. The plan runner's gate reads the record.
        .Record<CompanyArchiveState>(CompanyArchive.Category)
        .Handle<ArchiveCompany>(CompanyArchiveHandlers.Archive)
        .Handle<UnarchiveCompany>(CompanyArchiveHandlers.Unarchive)
        // Policies (#32): the policy record, approval and notice streams and their commands; offered on the surfaces by PolicyModule.
        .Event<ApprovalRequested>()
        .Event<ApprovalApproved>()
        .Event<ApprovalRejected>()
        .Event<NoticeRaised>()
        .Event<NoticeDismissed>()
        .Record<PolicyState>(Policies.Category)
        .Projection<ApprovalState>(Approvals.Category, PolicyHandlers.ApplyApproval)
        .Projection<NoticeState>(Notices.Category, PolicyHandlers.ApplyNotice)
        .Event<QueueItemOpened>()
        .SyncProjection<QueueItemState>(PolicyIndexes.QueueCategory, PolicyIndexes.QueueEvents, PolicyIndexes.QueueKey, PolicyIndexes.ApplyQueue)
        .ListIndex<QueueItemState>(PolicyIndexes.QueueIndex, PolicyIndexes.QueueCategory, PolicyIndexes.QueueEntries)
        .SyncProjectionByKeys<ApprovalRequested, PendingCommand>(PolicyIndexes.PendingCommandCategory, PolicyIndexes.PendingCommandKeys, (_, _, e) => new PendingCommand(e.ApprovalId))
        .Handle<UpdatePolicy>(_policies.Update)
        .Record<SecondPersonState>(SecondPerson.Category)
        .Handle<SetSecondPerson>(PolicyHandlers.SetSecondPerson)
        .Handle<RequestApproval>(PolicyHandlers.RefuseRequest)
        .Handle<ApproveApproval>(PolicyHandlers.Approve)
        .Handle<RejectApproval>(PolicyHandlers.Reject)
        .Handle<DismissNotice>(PolicyHandlers.Dismiss)
        // Custom fields (#36, spec docs/specs/slice-4/custom-fields.md): the company's field sets per entity and the
        // schema.* commands; offered on the surfaces by CustomFieldsModule.
        .Record<CustomFieldSet>(CustomFields.Category)
        .Handle<AddCustomField>(_customFields.Add)
        .Handle<UpdateCustomField>(_customFields.Update)
        .Handle<RemoveCustomField>(_customFields.Remove)
        // Rule bindings (#549, docs/specs/rule-bindings.md §4): which provider answers a company's decision rule; offered
        // on the surfaces by the host's SystemModule.
        .Record<RuleBindingState>(RuleBindings.Category)
        .Handle<SetRuleBinding>(RuleBindingHandlers.Set);

    private static string ReopenCommand => ContractNameAttribute.Of(typeof(ReopenPeriod))!;

    private static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Decision Open(OpenPeriod c, IReadContext reads)
    {
        if (c.End < c.Start)
        {
            return Decision.Refuse(new TypedError(
                PeriodErrorCodes.InvalidRange, $"The period ends ({Day(c.End)}) before it starts ({Day(c.Start)}).", "end", "period-range-valid"));
        }

        var stream = Periods.Calendar(reads.Context.Company);
        var overlapping = reads.Get<PeriodCalendar>(stream)?.Periods.FirstOrDefault(p => p.Start <= c.End && c.Start <= p.End);
        return overlapping is not null
            ? Decision.Refuse(new TypedError(
                PeriodErrorCodes.Overlaps,
                $"{Day(c.Start)}–{Day(c.End)} overlaps the period {Day(overlapping.Start)}–{Day(overlapping.End)}.",
                "start",
                "periods-do-not-overlap"))
            : Decision.Emit(stream, new PeriodOpened(c.Start, c.End));
    }

    private static Decision SoftClose(SoftClosePeriod c, IReadContext reads) =>
        Change(reads, c.Start, (stream, period) => period.Status == PeriodStatus.Closed
            ? Decision.Refuse(AlreadyClosed(period))
            : Decision.Emit(stream, new PeriodSoftClosed(c.Start, [.. c.AllowedCommands ?? []])));

    private static Decision Close(ClosePeriod c, IReadContext reads) =>
        Change(reads, c.Start, (stream, period) => period.Status == PeriodStatus.Closed
            ? Decision.Refuse(AlreadyClosed(period))
            : CloseUnlessBlocked(stream, period, reads));

    /// <summary>
    /// Asks the close-blockers slot for the period (spec docs/specs/slice-4/period-close.md): any hard blocker refuses the
    /// close with <c>period.close-blocked</c> followed by each hard blocker's own error; otherwise the period closes with
    /// the warnings recorded (null when none). The providers read through <paramref name="reads"/>, so what they read is
    /// in the close's read set (K4). Sorted by code, then subject, so module order never matters.
    /// </summary>
    private static Decision CloseUnlessBlocked(StreamId stream, AccountingPeriod period, IReadContext reads)
    {
        var blockers = reads.Provide(PeriodSlots.CloseBlockers, new CloseBlockersRequest(reads.Context.Company, period.Start, period.End))
            .OrderBy(b => b.Error.Code, StringComparer.Ordinal)
            .ThenBy(b => b.Subject, StringComparer.Ordinal)
            .ToArray();
        var hard = blockers.Where(b => b.Severity == CloseBlockerSeverity.Hard).Select(b => b.Error).ToArray();
        var warnings = blockers.Where(b => b.Severity != CloseBlockerSeverity.Hard).Select(b => b.Error).ToArray();
        if (hard.Length == 0)
        {
            return Decision.Emit(stream, new PeriodClosed(period.Start, warnings.Length == 0 ? null : warnings));
        }

        var args = Range(period);
        args["count"] = hard.Length.ToString(CultureInfo.InvariantCulture);
        args["blockers"] = string.Join(",", hard.Select(e => e.Code));
        if (warnings.Length > 0)
        {
            args["warnings"] = string.Join(",", warnings.Select(e => e.Code));
        }

        var blocked = new TypedError(
            PeriodErrorCodes.CloseBlocked,
            $"The period {Day(period.Start)}–{Day(period.End)} cannot be closed yet: {hard.Length} close step(s) are not done.",
            "start",
            hard[0].Rule,
            hard[0].Suggestion,
            args);
        return Decision.Refuse([blocked, .. hard]);
    }

    private static Decision Reopen(ReopenPeriod c, IReadContext reads) =>
        Change(reads, c.Start, (stream, period) => period.Status == PeriodStatus.Open
            ? Decision.Refuse(new TypedError(
                PeriodErrorCodes.AlreadyOpen, $"The period {Day(period.Start)}–{Day(period.End)} is already open.", "start", "period-not-open", args: Range(period)))
            : Decision.Emit(stream, new PeriodReopened(c.Start)));

    private static TypedError AlreadyClosed(AccountingPeriod period) =>
        new(PeriodErrorCodes.AlreadyClosed, $"The period {Day(period.Start)}–{Day(period.End)} is already closed.", "start", "period-not-closed",
            new SuggestedCommand(ReopenCommand, "Reopen the period first."), Range(period));

    private static Dictionary<string, string> Range(AccountingPeriod period) =>
        new(StringComparer.Ordinal) { ["from"] = Day(period.Start), ["to"] = Day(period.End) };

    private static Decision Change(IReadContext reads, DateOnly start, Func<StreamId, AccountingPeriod, Decision> decide)
    {
        var stream = Periods.Calendar(reads.Context.Company);
        var period = reads.Get<PeriodCalendar>(stream)?.Periods.FirstOrDefault(p => p.Start == start);
        return period is null
            ? Decision.Refuse(new TypedError(
                PeriodErrorCodes.NotFound, $"No period starts on {Day(start)}.", "start", "period-exists",
                // The catalog's opener (finance: company.open-fiscal-year), a command on the surfaces (spec explain-palette-et E28).
                new SuggestedCommand(reads.PeriodOpenerCommand, $"Give the first day of an existing period, or open the periods covering {Day(start)}."),
                new Dictionary<string, string>(StringComparer.Ordinal) { ["date"] = Day(start) }))
            : decide(stream, period);
    }

    private Decision Restore(RestoreRecordVersion c, IReadContext reads)
    {
        StreamId? record = null;
        try
        {
            record = c.Record is null ? null : StreamId.Parse(c.Record);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            // Not a category/key: refused below.
        }

        if (record is { Category: Schedules.Category })
        {
            return ScheduleHandlers.RefuseRestore();
        }

        if (record is { } feature && FeatureFlagHandlers.IsFeatureRecord(feature.Category))
        {
            return FeatureFlagHandlers.RefuseRestore();
        }

        if (record is { Category: CompanyArchive.Category })
        {
            return CompanyArchiveHandlers.RefuseRestore();
        }

        if (record is { Category: Policies.Category })
        {
            // Spec policy-engine decision 2: a restore would skip the person-only and step-up checks of policy.update.
            return Decision.Refuse(new TypedError(
                PolicyErrorCodes.RestoreThroughUpdate,
                "The policy is not set back with record.restore-version; a person changes it again with policy.update and the earlier rules.",
                "record",
                "policy-changed-by-update",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdatePolicy))!, "Change the policy to the earlier version's rules.")));
        }

        if (record is { Category: SecondPerson.Category })
        {
            // Spec second-person-setting decision 3: the same, for the company's second-person setting.
            return Decision.Refuse(new TypedError(
                PolicyErrorCodes.RestoreThroughUpdate,
                "Whether a second person is needed is not set back with record.restore-version; a person changes it again with policy.set-second-person.",
                "record",
                "policy-changed-by-update",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(SetSecondPerson))!, "Say again whether the company needs a second person.")));
        }

        if (record is { Category: RuleBindings.Category })
        {
            return RuleBindingHandlers.RefuseRestore();
        }

        if (record is { Category: CustomFields.Category })
        {
            return CustomFieldRules.RefuseRestore();
        }

        if (record is { } partnerRec && catalog.PartnerRecordOf(partnerRec.Category) is not null)
        {
            return Decision.Refuse(new TypedError(
                RecordErrorCodes.NotARecord,
                $"Partner record '{partnerRec.Category}' cannot be restored directly with record.restore-version; use the partner module's commands.",
                "record",
                "partner-record-not-restorable"));
        }

        return record is { } r && catalog.IsRecord(r.Category) && !catalog.IsInternalRecord(r.Category)
            ? MasterData.Restore(reads, r, c.Version)
            : Decision.Refuse(new TypedError(
                RecordErrorCodes.NotARecord,
                $"'{c.Record}' is not a versioned master-data record; name one as category/key, e.g. customer/3f2a….",
                "record",
                "record-is-versioned"));
    }
}
