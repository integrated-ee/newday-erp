namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>
/// Requests of <c>follow-up.signals</c> built by hand, for the built-in rule and the slot's check (spec decision 11,
/// "The rule's request and result"). Every request is for company A and has no history, quotes, opportunities or
/// feedback unless a test gives them, so any signal a test does not expect shows.
/// </summary>
public static class RuleKit
{
    public static TargetHistory History(
        DateOnly[]? orders = null,
        DateOnly[]? invoices = null,
        QuarterNet[]? quarters = null,
        ProductGroupQuarter[]? groups = null,
        DateOnly? lastContact = null,
        DateOnly? lastMeeting = null) =>
        new(orders ?? [], invoices ?? [], quarters ?? [], groups ?? [], lastContact, lastMeeting);

    public static FollowUpSignalsRequest Request(
        DateOnly asOf,
        Guid? target = null,
        TargetKind targetKind = TargetKind.Customer,
        bool key = false,
        string? owner = SaKit.Anna,
        FollowUpSettings? settings = null,
        TargetHistory? history = null,
        QuoteFact[]? quotes = null,
        OpportunityFact[]? opportunities = null,
        FeedbackFact[]? feedback = null) =>
        new(SaKit.Company, asOf, new FollowUpTarget(targetKind, target ?? SaKit.K), key, owner, settings ?? SaKit.Defaults(), history ?? History(), quotes ?? [], opportunities ?? [], feedback ?? []);

    /// <summary>SQ-12 of SA14: quote date 1 Dec 2026, valid until 31 Dec, no opportunity.</summary>
    public static QuoteFact Sq12Fact(DateOnly? lastContact = null, string? opportunityOwner = null, DateOnly? validUntil = null) =>
        new(SaKit.Sq12, "SQ-12", SaKit.Dec(1), validUntil ?? SaKit.Dec(31), opportunityOwner, lastContact);

    /// <summary>SQ-13 of SA17: quote date 10 Dec, valid until 15 Dec.</summary>
    public static QuoteFact Sq13Fact(DateOnly? lastContact = null) => new(SaKit.Sq13, "SQ-13", SaKit.Dec(10), SaKit.Dec(15), null, lastContact);

    /// <summary>SA21's order dates of T: 8, 17, 26 Oct, 4, 13 and 19 Nov 2026.</summary>
    public static DateOnly[] TOrderDates() => [SaKit.Oct(8), SaKit.Oct(17), SaKit.Oct(26), SaKit.Nov(4), SaKit.Nov(13), SaKit.Nov(19)];

    /// <summary>The first day of the quarter <paramref name="q"/> (1–4) of <paramref name="year"/>.</summary>
    public static DateOnly Q(int year, int q) => new(year, ((q - 1) * 3) + 1, 1);

    /// <summary>The 8 complete quarters before 13 Dec 2026 (Q4 2024 to Q3 2026), each 0 unless given.</summary>
    public static QuarterNet[] Quarters(params (DateOnly Start, decimal Net)[] nets)
    {
        var starts = new[] { Q(2024, 4), Q(2025, 1), Q(2025, 2), Q(2025, 3), Q(2025, 4), Q(2026, 1), Q(2026, 2), Q(2026, 3) };
        return [.. starts.Select(s => new QuarterNet(s, nets.Where(n => n.Start == s).Select(n => n.Net).DefaultIfEmpty(0m).Single()))];
    }

    public static FollowUpSignal Signal(Guid target, FollowUpKind kind, Guid? subjectId, string? subjectKey, string? owner, int score, FollowUpFacts facts, TargetKind targetKind = TargetKind.Customer) =>
        new(new FollowUpTarget(targetKind, target), kind, subjectId, subjectKey, owner, score, facts);

    public static FollowUpSignal[] Evaluate(FollowUpSignalsRequest request) => [.. FollowUpRules.BuiltIn(request).Signals];

    public static FollowUpSignal[] Evaluate(FollowUpSignalsRequest request, FollowUpKind kind) => [.. Evaluate(request).Where(s => s.Kind == kind)];

    /// <summary>Asserts the signals equal <paramref name="expected"/>, in any order, member by member.</summary>
    public static void Same(IEnumerable<FollowUpSignal> expected, IEnumerable<FollowUpSignal> actual) =>
        Assert.Equal(expected.Select(SaKit.Line).Order(StringComparer.Ordinal), actual.Select(SaKit.Line).Order(StringComparer.Ordinal));

    public static FeedbackFact Dismissed(FollowUpKind kind, DateOnly on, Guid? subject = null, string? subjectKey = null) =>
        new(kind, subject, subjectKey, FollowUpCloseReason.NotRelevant, on);

    public static FeedbackFact Done(FollowUpKind kind, DateOnly on, Guid? subject = null, string? subjectKey = null) =>
        new(kind, subject, subjectKey, FollowUpCloseReason.Done, on);
}
