using System.Globalization;

namespace NewDay.Modules.SalesAssistant;

/// <summary>
/// The reason sentences of the list (docs/specs/sales-assistant.md "Labels"): built from a follow-up's facts when it is
/// read, in the reader's language, day counts to the read's today. Names come from the books at read time.
/// </summary>
internal static class Reasons
{
    private static readonly string[] EnMonths = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    private static readonly string[] EtMonths = ["jaan", "veebr", "märts", "apr", "mai", "juuni", "juuli", "aug", "sept", "okt", "nov", "dets"];

    /// <summary>The names a reason may need, looked up at read time.</summary>
    /// <param name="Opportunity">An opportunity's name by id, or null.</param>
    /// <param name="ProductGroup">A product posting group's description by code, or null.</param>
    /// <param name="Reminder">A seasonal reminder's name by code, or null.</param>
    public sealed record Names(Func<Guid, string?> Opportunity, Func<string, string?> ProductGroup, Func<string, string?> Reminder);

    /// <summary>The reason of <paramref name="state"/> in <paramref name="language"/> on <paramref name="today"/>.</summary>
    public static string Of(FollowUpState state, string language, DateOnly today, Names names)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(names);
        var et = string.Equals(language, "et", StringComparison.Ordinal);
        var f = state.Facts ?? new FollowUpFacts();
        string Date(DateOnly? d) => d is { } day ? FormatDate(day, today, et) : "?";
        int Since(DateOnly? d) => d is { } day ? Math.Max(0, today.DayNumber - day.DayNumber) : 0;
        string Ago(DateOnly? d) => DaysAgo(Since(d), et);
        string Opportunity() => (f.OpportunityId is { } id ? names.Opportunity(id) : null) ?? "?";

        switch (state.Kind)
        {
            case FollowUpKind.QuoteFollowUp:
                var contact = f.LastContactOn is { } c
                    ? et ? $"viimati suheldud {Date(c)} ({Ago(c)})" : $"last contact {Date(c)} ({Ago(c)})"
                    : et ? "sellest saati pole suheldud" : "no contact since";
                return et
                    ? $"Pakkumine {f.QuoteNo} saadetud {Date(f.QuoteDate)} ({Ago(f.QuoteDate)}); {contact}"
                    : $"Quote {f.QuoteNo} sent {Date(f.QuoteDate)} ({Ago(f.QuoteDate)}); {contact}";
            case FollowUpKind.QuoteExpiring:
                var left = f.ValidUntil is { } v ? Math.Max(0, v.DayNumber - today.DayNumber) : 0;
                return et
                    ? $"Pakkumine {f.QuoteNo} kehtib kuni {Date(f.ValidUntil)} (jäänud {Days(left, et)})"
                    : $"Quote {f.QuoteNo} is valid until {Date(f.ValidUntil)} ({Days(left, et)} left)";
            case FollowUpKind.OpportunityOverdue:
                return et
                    ? $"{Opportunity()}: pidi sulguma {Date(f.ExpectedCloseDate)} ({Ago(f.ExpectedCloseDate)})"
                    : $"{Opportunity()}: expected to close {Date(f.ExpectedCloseDate)} ({Ago(f.ExpectedCloseDate)})";
            case FollowUpKind.OpportunityIdle:
                var since = f.LastContactOn ?? f.CreatedOn;
                return et
                    ? $"{Opportunity()}: pole suheldud alates {Date(since)} ({Days(Since(since), et)})"
                    : $"{Opportunity()}: no contact since {Date(since)} ({Days(Since(since), et)})";
            case FollowUpKind.OrderRhythm:
                var usual = f.UsualIntervalDays ?? 0;
                var invoices = f.Basis == RhythmBasis.Invoices;
                return et
                    ? $"{(invoices ? "Viimane arve" : "Viimane tellimus")} {Date(f.LastOrderOn)} ({Ago(f.LastOrderOn)}), tavaliselt iga {usual} päeva järel"
                    : $"{(invoices ? "Last invoice" : "Last order")} {Date(f.LastOrderOn)} ({Ago(f.LastOrderOn)}), usually every {usual} {(usual == 1 ? "day" : "days")}";
            case FollowUpKind.TurnoverDrop:
                var culture = et ? CultureInfo.GetCultureInfo("et-EE") : CultureInfo.InvariantCulture;
                string Amount(decimal? a) => (a ?? 0m).ToString("N2", culture);
                var drop = (f.DropPercent ?? 0m).ToString("0.0", culture);
                return et
                    ? $"Käive kvartalis alates {Date(f.QuarterStart)} langes aastatagusega võrreldes {drop} % ({Amount(f.NetNow)} vs {Amount(f.NetYearBefore)})"
                    : $"Turnover in the quarter from {Date(f.QuarterStart)} fell {drop} % on a year earlier ({Amount(f.NetNow)} vs {Amount(f.NetYearBefore)})";
            case FollowUpKind.ProductGroupLost:
                var group = (f.ProductGroup is { } code ? names.ProductGroup(code) : null) ?? f.ProductGroup ?? "?";
                return et
                    ? $"Lõpetas {group} ostmise; viimati arveldatud {Date(f.LastInvoicedOn)}"
                    : $"Stopped buying {group}; last invoiced {Date(f.LastInvoicedOn)}";
            case FollowUpKind.KeyCustomerNoMeeting:
                if (f.LastContactOn is not { } meeting)
                {
                    return et ? "Võtmeklient; kohtumisi pole kirjas" : "Key customer; no meeting on record";
                }

                return et
                    ? $"Võtmeklient; viimane kohtumine {Date(meeting)} ({Ago(meeting)})"
                    : $"Key customer; last meeting {Date(meeting)} ({Ago(meeting)})";
            case FollowUpKind.Seasonal:
                var reminder = (f.ReminderCode is { } r ? names.Reminder(r) : null) ?? f.ReminderCode ?? "?";
                return et ? $"{reminder}, tähtaeg {Date(f.DueOn)}" : $"{reminder}, by {Date(f.DueOn)}";
            default:
                return "";
        }
    }

    /// <summary>A short date in the language, with the year when it is not the read's year: "1 Dec", "19 Nov 2025", et "1. dets".</summary>
    public static string FormatDate(DateOnly day, DateOnly today, bool et)
    {
        var text = et
            ? string.Create(CultureInfo.InvariantCulture, $"{day.Day}. {EtMonths[day.Month - 1]}")
            : string.Create(CultureInfo.InvariantCulture, $"{day.Day} {EnMonths[day.Month - 1]}");
        return day.Year == today.Year ? text : string.Create(CultureInfo.InvariantCulture, $"{text} {day.Year}");
    }

    private static string Days(int n, bool et) =>
        et ? string.Create(CultureInfo.InvariantCulture, $"{n} {(n == 1 ? "päev" : "päeva")}") : string.Create(CultureInfo.InvariantCulture, $"{n} {(n == 1 ? "day" : "days")}");

    private static string DaysAgo(int n, bool et) => et ? $"{Days(n, et)} tagasi" : $"{Days(n, et)} ago";
}
