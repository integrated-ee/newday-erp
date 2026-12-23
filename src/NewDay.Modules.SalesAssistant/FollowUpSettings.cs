using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

// Settings of docs/specs/sales-assistant.md (#582), "Settings".

/// <summary>
/// The company's sales assistant settings (record <c>sales-assistant.settings/{company:D}</c>). Saved whole by
/// <c>follow-up.set-settings</c>; <see cref="FollowUpDefaults.Settings"/> while no record exists.
/// </summary>
/// <param name="Enabled">The feature is on (decision 17).</param>
/// <param name="RecordSource">The only source whose records the company accepts (decision 12).</param>
/// <param name="RhythmBasis">Where the ordering rhythm comes from (decision 6).</param>
/// <param name="RhythmMinDates">The fewest dates a rhythm needs; at least 3.</param>
/// <param name="RhythmFactor">"Silent" is the usual interval times this; at least 1.0.</param>
/// <param name="RhythmMinDays">"Silent" is at least this many days.</param>
/// <param name="OrderRhythm"><c>order-rhythm</c> on.</param>
/// <param name="QuoteFollowUp"><c>quote-follow-up</c> on.</param>
/// <param name="QuoteFollowUpDays">Days after a quote or the last contact.</param>
/// <param name="QuoteExpiring"><c>quote-expiring</c> on.</param>
/// <param name="QuoteExpiringDays">Days before the validity end.</param>
/// <param name="OpportunityOverdue"><c>opportunity-overdue</c> on.</param>
/// <param name="OpportunityIdle"><c>opportunity-idle</c> on.</param>
/// <param name="OpportunityIdleDays">Days with no contact on an opportunity.</param>
/// <param name="TurnoverDrop"><c>turnover-drop</c> on.</param>
/// <param name="TurnoverDropPercent">The smallest drop, 1 to 100.</param>
/// <param name="TurnoverMinPrevious">The earlier quarter must be above this; 0 or more.</param>
/// <param name="ProductGroupLost"><c>product-group-lost</c> on.</param>
/// <param name="KeyCustomerNoMeeting"><c>key-customer-no-meeting</c> on.</param>
/// <param name="KeyCustomerMeetingDays">Days without a meeting.</param>
/// <param name="KeyCustomerTopN">The top N customers by turnover are key; null for none, else 1 or more.</param>
/// <param name="OverdueSuppressDays">Days overdue that suppress selling (decision 14).</param>
/// <param name="DoneCooldownDays">Days a done signal stays away (decision 13).</param>
/// <param name="DismissDays">Days a not-relevant signal stays away (decision 13).</param>
/// <param name="Seasonal">The seasonal reminders.</param>
[Label("en", "Sales assistant settings"), Label("et", "Müügiabi seaded")]
public sealed record FollowUpSettings(
    bool Enabled,
    string RecordSource,
    RhythmBasis RhythmBasis,
    int RhythmMinDates,
    decimal RhythmFactor,
    int RhythmMinDays,
    bool OrderRhythm,
    bool QuoteFollowUp,
    int QuoteFollowUpDays,
    bool QuoteExpiring,
    int QuoteExpiringDays,
    bool OpportunityOverdue,
    bool OpportunityIdle,
    int OpportunityIdleDays,
    bool TurnoverDrop,
    int TurnoverDropPercent,
    decimal TurnoverMinPrevious,
    bool ProductGroupLost,
    bool KeyCustomerNoMeeting,
    int KeyCustomerMeetingDays,
    int? KeyCustomerTopN,
    int OverdueSuppressDays,
    int DoneCooldownDays,
    int DismissDays,
    IReadOnlyList<SeasonalReminder> Seasonal);

/// <summary>A seasonal reminder: a day every year, with a lead time.</summary>
/// <param name="Code">1 to 20 of <c>A-Z 0-9 -</c>; unique in the settings.</param>
/// <param name="Name">The reminder's name; required.</param>
/// <param name="Month">1 to 12.</param>
/// <param name="Day">A day every year has in that month.</param>
/// <param name="LeadDays">0 to 120.</param>
/// <param name="KeyCustomersOnly">Only for key customers; otherwise for every customer with a salesperson.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SeasonalReminder(string Code, string Name, int Month, int Day, int LeadDays, bool KeyCustomersOnly);

/// <summary>The built-in defaults, used while a company has no settings record.</summary>
public static class FollowUpDefaults
{
    /// <summary>
    /// Off, <c>built-in</c>, <c>auto</c>, 4 dates, factor 2.0, 7 days, every signal on, quote follow-up 7 days, expiring 3
    /// days, opportunity idle 14 days, turnover drop 30 % above 0, key customer meeting 60 days, no top N, overdue 15 days,
    /// done cooldown 14 days, dismiss 90 days, no seasonal reminders.
    /// </summary>
    public static FollowUpSettings Settings { get; } = new(
        Enabled: false,
        RecordSource: BuiltInSource,
        RhythmBasis: RhythmBasis.Auto,
        RhythmMinDates: 4,
        RhythmFactor: 2.0m,
        RhythmMinDays: 7,
        OrderRhythm: true,
        QuoteFollowUp: true,
        QuoteFollowUpDays: 7,
        QuoteExpiring: true,
        QuoteExpiringDays: 3,
        OpportunityOverdue: true,
        OpportunityIdle: true,
        OpportunityIdleDays: 14,
        TurnoverDrop: true,
        TurnoverDropPercent: 30,
        TurnoverMinPrevious: 0m,
        ProductGroupLost: true,
        KeyCustomerNoMeeting: true,
        KeyCustomerMeetingDays: 60,
        KeyCustomerTopN: null,
        OverdueSuppressDays: 15,
        DoneCooldownDays: 14,
        DismissDays: 90,
        Seasonal: []);

    /// <summary>The source of the built-in scheduled input (decision 12).</summary>
    public const string BuiltInSource = "built-in";
}

/// <summary>The checks of <c>follow-up.set-settings</c> (SA10, SA11). Pure.</summary>
internal static partial class SettingsRules
{
    /// <summary>The errors of <paramref name="settings"/>, each <c>follow-up.settings-invalid</c> on its field.</summary>
    /// <param name="settings">The settings.</param>
    public static IReadOnlyList<TypedError> Check(FollowUpSettings settings)
    {
        const int MaxDays = 3650;
        const decimal MaxRhythmFactor = 100m;
        var errors = new List<TypedError>();
        if (settings is null)
        {
            errors.Add(new TypedError(FollowUpErrors.SettingsInvalid, "The settings are required.", "settings", "required"));
            return errors;
        }

        void Add(string field, string message, string rule) =>
            errors.Add(new TypedError(FollowUpErrors.SettingsInvalid, message, "settings." + field, rule, new SuggestedCommand("follow-up.set-settings", "Correct the setting and save again.")));

        if (settings.RecordSource is not { } source || !SourcePattern().IsMatch(source))
        {
            Add("recordSource", "The record source is 1 to 64 of a-z, 0-9, '.' and '-'.", "source-label");
        }

        if (settings.RhythmMinDates < 3)
        {
            Add("rhythmMinDates", "A rhythm needs at least 3 dates.", "min-3");
        }

        if (settings.RhythmFactor < 1.0m)
        {
            Add("rhythmFactor", "The rhythm factor is at least 1.0.", "min-1");
        }
        else if (settings.RhythmFactor > MaxRhythmFactor)
        {
            Add("rhythmFactor", "The rhythm factor is at most 100.", "max-100");
        }

        if (!Enum.IsDefined(settings.RhythmBasis))
        {
            Add("rhythmBasis", "The rhythm basis is auto, orders or invoices.", "rhythm-basis-known");
        }

        foreach (var (field, value) in new[]
        {
            ("rhythmMinDays", settings.RhythmMinDays), ("quoteFollowUpDays", settings.QuoteFollowUpDays), ("quoteExpiringDays", settings.QuoteExpiringDays),
            ("opportunityIdleDays", settings.OpportunityIdleDays), ("keyCustomerMeetingDays", settings.KeyCustomerMeetingDays),
            ("overdueSuppressDays", settings.OverdueSuppressDays), ("doneCooldownDays", settings.DoneCooldownDays), ("dismissDays", settings.DismissDays),
        })
        {
            if (value < 0)
            {
                Add(field, "A number of days is 0 or more.", "days-not-negative");
            }
            else if (value > MaxDays)
            {
                // An upper bound keeps the date arithmetic in range (#743 m4); ten years is beyond any follow-up rule.
                Add(field, "A number of days is at most 3650.", "days-at-most-3650");
            }
        }

        if (settings.TurnoverDropPercent is < 1 or > 100)
        {
            Add("turnoverDropPercent", "The turnover drop is 1 to 100 percent.", "percent-1-100");
        }

        if (settings.TurnoverMinPrevious < 0m)
        {
            Add("turnoverMinPrevious", "The minimum turnover is 0 or more.", "not-negative");
        }

        if (settings.KeyCustomerTopN is < 1)
        {
            Add("keyCustomerTopN", "The number of top customers is 1 or more.", "min-1");
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        var seasonal = settings.Seasonal ?? [];
        for (var i = 0; i < seasonal.Count; i++)
        {
            var reminder = seasonal[i];
            var at = FormattableString.Invariant($"seasonal[{i}]");
            if (reminder is null)
            {
                Add(at, "A seasonal reminder is required.", "required");
                continue;
            }

            if (reminder.Code is not { } code || !CodePattern().IsMatch(code))
            {
                Add(at + ".code", "A reminder code is 1 to 20 of A-Z, 0-9 and '-'.", "code-pattern");
            }
            else if (!codes.Add(code))
            {
                Add(at + ".code", "Two reminders have the same code.", "code-unique");
            }

            if (string.IsNullOrWhiteSpace(reminder.Name))
            {
                Add(at + ".name", "A reminder needs a name.", "required");
            }

            if (reminder.Month is < 1 or > 12)
            {
                Add(at + ".month", "The month is 1 to 12.", "month-1-12");
            }
            else if (reminder.Day < 1 || reminder.Day > (reminder.Month == 2 ? 28 : DateTime.DaysInMonth(2025, reminder.Month)))
            {
                Add(at + ".day", "The day must be one every year has in that month.", "day-every-year");
            }

            if (reminder.LeadDays is < 0 or > 120)
            {
                Add(at + ".leadDays", "The lead time is 0 to 120 days.", "lead-0-120");
            }
        }

        return errors;
    }

    /// <summary>True for a source label: 1 to 64 of <c>a-z 0-9 . -</c>.</summary>
    /// <param name="source">The source.</param>
    public static bool IsSource(string? source) => source is not null && SourcePattern().IsMatch(source);

    [GeneratedRegex("^[a-z0-9.-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SourcePattern();

    [GeneratedRegex("^[A-Z0-9-]{1,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
