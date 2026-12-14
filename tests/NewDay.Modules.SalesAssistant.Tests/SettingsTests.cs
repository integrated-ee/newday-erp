using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.SalesAssistant.Tests.SaKit;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>docs/specs/sales-assistant.md section 2, settings (SA7–SA13, decision 17).</summary>
public sealed class SettingsTests
{
    [Fact]
    public void SA7_without_a_settings_record_the_built_in_defaults_apply_and_the_feature_is_off()
    {
        Assert.Equal(Json(Defaults(enabled: false)), Json(FollowUpDefaults.Settings));

        var w = SaWorld.Create(enabled: null);
        Assert.Null(w.State<FollowUpSettings>(SettingsStream()));
    }

    [Fact]
    public void SA8_Eva_saves_the_settings_with_a_reason_version_1_and_the_change_log_names_her_and_the_reason()
    {
        var w = SaWorld.Create(enabled: null);
        var command = new SetFollowUpSettings(Id(), Defaults(enabled: true));

        var result = w.Try(EvaCtx with { Provenance = new Provenance("Start the pilot") }, command);

        Assert.True(result.Committed);
        var version = Assert.Single(Versions(w.Kernel, SettingsStream()));
        Assert.Equal((1L, command.CommandId), (version.Version, version.CommandId));
        Assert.Equal(Json(Defaults(enabled: true)), Json(w.State<FollowUpSettings>(SettingsStream())));
        var audit = Assert.Single(w.Kernel.Audit, a => a.CommandId == command.CommandId);
        Assert.Equal((Eva, "Start the pilot"), (audit.Actor.Id, audit.Provenance.Reason));
    }

    [Fact]
    public void SA9_an_agent_or_a_plugin_is_refused_person_only_and_nothing_is_saved()
    {
        var w = SaWorld.Create(enabled: null);

        foreach (var context in new[] { AgentFor(Eva, SetupAdmin), Plugin(SetupAdmin) })
        {
            var result = w.Kernel.Execute(context, CommandPlan.Of(new SetFollowUpSettings(Id(), Defaults(enabled: true))));

            var error = Refused(result, "follow-up.person-only");
            Assert.Equal("person-required", error.Rule);
        }

        Assert.Empty(Versions(w.Kernel, SettingsStream()));
    }

    [Fact]
    public void SA9_an_agents_simulation_runs_as_for_a_person_and_warns_person_only()
    {
        var w = SaWorld.Create(enabled: null);

        var simulated = w.Kernel.Simulate(AgentFor(Eva, SetupAdmin), CommandPlan.Of(new SetFollowUpSettings(Id(), Defaults(enabled: true))));

        Assert.Contains(simulated.Warnings, e => e.Code == "follow-up.person-only");
        Assert.Empty(Versions(w.Kernel, SettingsStream()));
    }

    [Fact]
    public void SA9_the_command_itself_says_a_person_is_required()
    {
        var error = new SetFollowUpSettings(Id(), Defaults()).PersonRequired();

        Assert.NotNull(error);
        Assert.Equal(("follow-up.person-only", "person-required"), (error.Code, error.Rule));
    }

    public static TheoryData<string, string> InvalidSettings() => new()
    {
        { "rhythmFactor 0.9", "settings.rhythmFactor" },
        { "rhythmMinDates 2", "settings.rhythmMinDates" },
        { "rhythmMinDays -1", "settings.rhythmMinDays" },
        { "quoteFollowUpDays -1", "settings.quoteFollowUpDays" },
        { "quoteExpiringDays -1", "settings.quoteExpiringDays" },
        { "opportunityIdleDays -1", "settings.opportunityIdleDays" },
        { "keyCustomerMeetingDays -1", "settings.keyCustomerMeetingDays" },
        { "overdueSuppressDays -1", "settings.overdueSuppressDays" },
        { "doneCooldownDays -1", "settings.doneCooldownDays" },
        { "dismissDays -1", "settings.dismissDays" },
        { "turnoverDropPercent 0", "settings.turnoverDropPercent" },
        { "turnoverDropPercent 101", "settings.turnoverDropPercent" },
        { "turnoverMinPrevious -1", "settings.turnoverMinPrevious" },
        { "keyCustomerTopN 0", "settings.keyCustomerTopN" },
        { "recordSource empty", "settings.recordSource" },
        { "recordSource with a space", "settings.recordSource" },
        { "recordSource upper case", "settings.recordSource" },
        { "recordSource 65 characters", "settings.recordSource" },
        { "two reminders Q4", "settings.seasonal[1].code" },
        { "code q 4", "settings.seasonal[0].code" },
        { "code 21 characters", "settings.seasonal[0].code" },
        { "month 13", "settings.seasonal[0].month" },
        { "month 0", "settings.seasonal[0].month" },
        { "31 April", "settings.seasonal[0].day" },
        { "29 February", "settings.seasonal[0].day" },
        { "day 0", "settings.seasonal[0].day" },
        { "lead days 121", "settings.seasonal[0].leadDays" },
        { "lead days -1", "settings.seasonal[0].leadDays" },
        { "empty name", "settings.seasonal[0].name" },
    };

    private static SeasonalReminder Reminder(string code = "Q4", int month = 1, int day = 1, int lead = 21, string name = "Plan next year's meetings") => new(code, name, month, day, lead, true);

    private static FollowUpSettings Case(string name)
    {
        var d = Defaults();
        return name switch
        {
            "rhythmFactor 0.9" => d with { RhythmFactor = 0.9m },
            "rhythmMinDates 2" => d with { RhythmMinDates = 2 },
            "rhythmMinDays -1" => d with { RhythmMinDays = -1 },
            "quoteFollowUpDays -1" => d with { QuoteFollowUpDays = -1 },
            "quoteExpiringDays -1" => d with { QuoteExpiringDays = -1 },
            "opportunityIdleDays -1" => d with { OpportunityIdleDays = -1 },
            "keyCustomerMeetingDays -1" => d with { KeyCustomerMeetingDays = -1 },
            "overdueSuppressDays -1" => d with { OverdueSuppressDays = -1 },
            "doneCooldownDays -1" => d with { DoneCooldownDays = -1 },
            "dismissDays -1" => d with { DismissDays = -1 },
            "turnoverDropPercent 0" => d with { TurnoverDropPercent = 0 },
            "turnoverDropPercent 101" => d with { TurnoverDropPercent = 101 },
            "turnoverMinPrevious -1" => d with { TurnoverMinPrevious = -1m },
            "keyCustomerTopN 0" => d with { KeyCustomerTopN = 0 },
            "recordSource empty" => d with { RecordSource = "" },
            "recordSource with a space" => d with { RecordSource = "acme crm" },
            "recordSource upper case" => d with { RecordSource = "Acme-crm" },
            "recordSource 65 characters" => d with { RecordSource = new string('a', 65) },
            "two reminders Q4" => d with { Seasonal = [Reminder(), Reminder(month: 6)] },
            "code q 4" => d with { Seasonal = [Reminder(code: "q 4")] },
            "code 21 characters" => d with { Seasonal = [Reminder(code: new string('A', 21))] },
            "month 13" => d with { Seasonal = [Reminder(month: 13)] },
            "month 0" => d with { Seasonal = [Reminder(month: 0)] },
            "31 April" => d with { Seasonal = [Reminder(month: 4, day: 31)] },
            "29 February" => d with { Seasonal = [Reminder(month: 2, day: 29)] },
            "day 0" => d with { Seasonal = [Reminder(day: 0)] },
            "lead days 121" => d with { Seasonal = [Reminder(lead: 121)] },
            "lead days -1" => d with { Seasonal = [Reminder(lead: -1)] },
            "empty name" => d with { Seasonal = [Reminder(name: "")] },
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
    }

    [Theory]
    [MemberData(nameof(InvalidSettings))]
    public void SA10_SA11_invalid_settings_are_refused_settings_invalid_on_the_field_and_nothing_is_saved(string @case, string field)
    {
        var w = SaWorld.Create(enabled: null);

        var result = w.Try(EvaCtx, new SetFollowUpSettings(Id(), Case(@case)));

        Refused(result, "follow-up.settings-invalid", field);
        Assert.Empty(Versions(w.Kernel, SettingsStream()));
    }

    [Fact]
    public void SA10_SA11_the_limits_themselves_are_valid()
    {
        var w = SaWorld.Create(enabled: null);
        var limits = Defaults() with
        {
            RhythmFactor = 1.0m,
            RhythmMinDates = 3,
            RhythmMinDays = 0,
            QuoteFollowUpDays = 0,
            QuoteExpiringDays = 0,
            OpportunityIdleDays = 0,
            KeyCustomerMeetingDays = 0,
            OverdueSuppressDays = 0,
            DoneCooldownDays = 0,
            DismissDays = 0,
            TurnoverDropPercent = 100,
            TurnoverMinPrevious = 0m,
            KeyCustomerTopN = 1,
            RecordSource = "acme-crm.v2" + new string('x', 53),
            Seasonal = [Reminder(code: "ABCDEFGHIJ0123456789", month: 2, day: 28, lead: 120), Reminder(code: "XMAS-1", month: 12, day: 31, lead: 0)],
        };
        Assert.Equal(64, limits.RecordSource.Length);

        var result = w.Try(EvaCtx, new SetFollowUpSettings(Id(), limits));

        Assert.True(result.Committed, Json(result.Errors.Select(e => new { e.Code, e.Field })));
        Assert.Equal(Json(limits), Json(w.State<FollowUpSettings>(SettingsStream())));
        Assert.True(w.Try(EvaCtx, new SetFollowUpSettings(Id(), limits with { TurnoverDropPercent = 1 })).Committed);
    }

    [Fact]
    public void SA12_saving_the_settings_without_a_reason_is_refused_reason_required()
    {
        var w = SaWorld.Create();

        var result = w.Kernel.Execute(TestContexts.WithoutReason(EvaCtx), CommandPlan.Of(new SetFollowUpSettings(Id(), Defaults() with { DismissDays = 30 })));

        Refused(result, "kernel.reason-required", "provenance.reason");
        Assert.Single(Versions(w.Kernel, SettingsStream()));
    }

    [Fact]
    public void Saving_the_settings_already_in_effect_saves_nothing()
    {
        var w = SaWorld.Create();

        var again = w.Try(EvaCtx, new SetFollowUpSettings(Id(), Defaults()));

        Assert.True(again.Committed);
        Assert.Empty(again.Records);
        Assert.Single(Versions(w.Kernel, SettingsStream()));
    }

    [Fact]
    public void SA13_restoring_a_version_of_the_settings_last_run_key_feedback_or_open_set_records_is_refused()
    {
        var w = SaWorld.Create().Sa43Givens();
        w.RecordDay(Dec(13));
        var rhythm = w.OpenId(T, FollowUpKind.OrderRhythm);
        w.Run(new DismissFollowUp(Id(), rhythm, DismissReason.NotInterested), AnnaCtx);
        var quoteKey = KeyId(K, FollowUpKind.QuoteFollowUp, Sq12);
        var records = new[]
        {
            SettingsStream(),
            RunStream(),
            KeyStream(quoteKey),
            FeedbackStream(T, FollowUpKind.OrderRhythm),
            OpenStream(Bucket(quoteKey)),
        };

        foreach (var record in records)
        {
            Assert.NotEmpty(Versions(w.Kernel, record));
            var before = w.Kernel.RecordVersions.Count;

            var result = w.Try(EvaCtx, new RestoreRecordVersion(Id(), record.ToString(), 1));

            Refused(result, "follow-up.restore-not-allowed", "record");
            Assert.Equal(before, w.Kernel.RecordVersions.Count);
        }
    }
}
