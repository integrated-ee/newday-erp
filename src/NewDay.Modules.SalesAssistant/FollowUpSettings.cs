namespace NewDay.Modules.SalesAssistant;

// Settings of docs/specs/sales-assistant.md (#582), "Settings". Stubs of increment A, tests first.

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
public sealed record SeasonalReminder(string Code, string Name, int Month, int Day, int LeadDays, bool KeyCustomersOnly);

/// <summary>The built-in defaults, used while a company has no settings record.</summary>
public static class FollowUpDefaults
{
    /// <summary>
    /// Off, <c>built-in</c>, <c>auto</c>, 4 dates, factor 2.0, 7 days, every signal on, quote follow-up 7 days, expiring 3
    /// days, opportunity idle 14 days, turnover drop 30 % above 0, key customer meeting 60 days, no top N, overdue 15 days,
    /// done cooldown 14 days, dismiss 90 days, no seasonal reminders.
    /// </summary>
    public static FollowUpSettings Settings => throw new NotImplementedException();
}
