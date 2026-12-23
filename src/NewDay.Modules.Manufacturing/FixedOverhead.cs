using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// Fixed overhead at normal capacity (docs/specs/manufacturing.md, "Fixed overhead at normal capacity, abnormal loss";
/// IAS 2.13, decision 56): the hours each time posting absorbs on a <c>fixed</c> rule, kept per rule, month and order,
/// and <c>production.settle-fixed-overhead</c>, which caps what the month's units carry at
/// A = min(rate × H, F_actual × H / max(H, N)) and takes the excess back from the orders by their hours.
/// </summary>
internal static class FixedOverhead
{
    /// <summary>The first day of the month of <paramref name="date"/>.</summary>
    public static DateOnly Month(DateOnly date) => new(date.Year, date.Month, 1);

    /// <summary>The month as <c>yyyy-MM</c>.</summary>
    public static string Text(DateOnly period) => period.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>
    /// Adds a time posting's fixed hours (or, with <paramref name="sign"/> −1, takes a reversal's off) to the rows of the
    /// month of <paramref name="date"/>.
    /// </summary>
    public static Decision AddHours(CompanyId company, string orderNo, DateOnly date, IReadOnlyList<FixedOverheadHours> hours, decimal sign, Decision decision, IReadContext reads)
    {
        foreach (var group in hours.GroupBy(h => h.RuleCode, StringComparer.Ordinal))
        {
            var stream = ProductionStreamsM2.FixedOverheadHours(company, group.Key, date);
            var row = reads.Get<FixedOverheadHoursRow>(stream) ?? new FixedOverheadHoursRow(group.Key, Month(date), 0m, []);
            var added = sign * group.Sum(h => h.Hours);
            var amount = sign * group.Sum(h => h.Amount);
            var orders = row.Orders.ToList();
            var index = orders.FindIndex(o => o.OrderNo == orderNo);
            if (index >= 0)
            {
                orders[index] = orders[index] with { Hours = orders[index].Hours + added, Amount = orders[index].Amount + amount };
            }
            else
            {
                orders.Add(new FixedOverheadReduction(orderNo, added, amount));
            }

            orders.Sort((a, b) => string.CompareOrdinal(a.OrderNo, b.OrderNo));
            var total = orders.Sum(o => o.Hours);
            var rate = total == 0m ? row.Rate : ManufacturingRules.Round(orders.Sum(o => o.Amount) / total, 6);
            decision = decision.AndSave(stream, row with { Rate = rate, Orders = orders });
        }

        return decision;
    }

    /// <summary>
    /// Records a reversal of fixed hours posted in an earlier month as a correction on the rows of the month of
    /// <paramref name="date"/> (#623, decision 97): per order and original month, with positive hours and amount, apart
    /// from the month's own hours. The original month's row is not touched.
    /// </summary>
    public static Decision AddCorrection(CompanyId company, string orderNo, DateOnly date, DateOnly original, IReadOnlyList<FixedOverheadHours> hours, Decision decision, IReadContext reads)
    {
        var originalMonth = Month(original);
        foreach (var group in hours.GroupBy(h => h.RuleCode, StringComparer.Ordinal))
        {
            var stream = ProductionStreamsM2.FixedOverheadHours(company, group.Key, date);
            var row = reads.Get<FixedOverheadHoursRow>(stream) ?? new FixedOverheadHoursRow(group.Key, Month(date), 0m, []);
            var corrections = (row.Corrections ?? []).ToList();
            var added = group.Sum(h => h.Hours);
            var amount = group.Sum(h => h.Amount);
            var index = corrections.FindIndex(x => x.OrderNo == orderNo && x.OriginalPeriod == originalMonth);
            if (index >= 0)
            {
                corrections[index] = corrections[index] with { Hours = corrections[index].Hours + added, Amount = corrections[index].Amount + amount };
            }
            else
            {
                corrections.Add(new FixedOverheadCorrection(orderNo, originalMonth, added, amount));
            }

            corrections.Sort((a, b) => string.CompareOrdinal(a.OrderNo, b.OrderNo) is var byOrder and not 0 ? byOrder : a.OriginalPeriod.CompareTo(b.OriginalPeriod));
            decision = decision.AndSave(stream, row with { Corrections = corrections });
        }

        return decision;
    }

    /// <summary>Adds time lines (signed; a reversal's are negated) to their work centers' absorption rows of the month.</summary>
    public static Decision AddAbsorption(CompanyId company, ProductionOrderState order, DateOnly date, IReadOnlyList<ProductionPostedLine> lines, Decision decision, IReadContext reads)
    {
        var month = Month(date);
        var byCenter = lines
            .Select(l => (Center: order.Operations.FirstOrDefault(o => o.OperationNo == l.OperationNo)?.WorkCenterCode, Line: l))
            .Where(x => x.Center is not null)
            .GroupBy(x => x.Center!, StringComparer.Ordinal);
        foreach (var group in byCenter)
        {
            var stream = ProductionStreamsM2.Absorption(company, month, group.Key);
            var row = reads.Get<WorkCenterAbsorptionRow>(stream) ?? new WorkCenterAbsorptionRow(group.Key, month, 0m, 0m, 0m, 0m);
            decision = decision.AndSave(stream, row with
            {
                Hours = row.Hours + group.Sum(x => x.Line.Hours),
                Labour = row.Labour + group.Sum(x => x.Line.Value.Labour),
                Machine = row.Machine + group.Sum(x => x.Line.Value.Machine),
                Overhead = row.Overhead + group.Sum(x => x.Line.Value.ManufacturingOverhead),
            });
        }

        return decision;
    }

    /// <summary>The fixed rule version that governs a month: the one valid on its last day.</summary>
    public static OverheadRuleVersion? Version(OverheadRuleState? rule, DateOnly period) =>
        rule?.Versions.Where(v => v.ValidFrom <= period.AddMonths(1).AddDays(-1)).MaxBy(v => v.ValidFrom);

    /// <summary>
    /// H, the absorbed amount at the rule's rate and the orders' hours of a month. An order below 0 hours (a row written
    /// before #623, decision 97) counts as 0 hours and 0 amount: no share of the excess and no return.
    /// </summary>
    public static (decimal Hours, decimal AtRate, IReadOnlyList<FixedOverheadReduction> Orders) Hours(FixedOverheadHoursRow? row)
    {
        IReadOnlyList<FixedOverheadReduction> orders = [.. (row?.Orders ?? []).Select(o => o.Hours < 0m ? o with { Hours = 0m, Amount = 0m } : o)];
        return (orders.Sum(o => o.Hours), orders.Sum(o => o.Amount), orders);
    }

    /// <summary>
    /// The returns a month's settlement makes for its corrections (#623, decision 97), per order and original month:
    /// f(C) − f(C_before), f(x) = round(R × min(x, h_o) / h_o), where R and h_o are the order's reduction and hours in
    /// the original month's settlement, C_before the order's corrected hours of that original month in the months between
    /// (settled or not) and C = C_before + this month's. Only non-zero returns are listed. Pure: <paramref name="rowOf"/>
    /// and <paramref name="settlementOf"/> read the rule's rows and settlements by month.
    /// </summary>
    public static IReadOnlyList<FixedOverheadReturn> Returns(
        FixedOverheadHoursRow? row, Func<DateOnly, FixedOverheadHoursRow?> rowOf, Func<DateOnly, FixedOverheadSettlementState?> settlementOf, int decimals)
    {
        if (row?.Corrections is not { Count: > 0 } corrections)
        {
            return [];
        }

        var result = new List<FixedOverheadReturn>();
        var keys = corrections
            .Where(c => c.OriginalPeriod < row.Period)
            .GroupBy(c => (c.OrderNo, c.OriginalPeriod))
            .OrderBy(g => g.Key.OrderNo, StringComparer.Ordinal)
            .ThenBy(g => g.Key.OriginalPeriod);
        foreach (var group in keys)
        {
            var (order, original) = group.Key;
            var corrected = group.Sum(c => c.Hours);
            var reduction = settlementOf(original)?.Reductions.FirstOrDefault(r => r.OrderNo == order);
            var before = 0m;
            for (var month = original.AddMonths(1); month < row.Period; month = month.AddMonths(1))
            {
                before += rowOf(month)?.Corrections?.Where(c => c.OrderNo == order && c.OriginalPeriod == original).Sum(c => c.Hours) ?? 0m;
            }

            // A slice of one cumulative curve f(x) = round(R × min(x, h_o) / h_o): the months' returns add up to f(C_total)
            // ≤ R whatever order they are settled in, and cents never drift.
            decimal Curve(decimal x) => reduction is { Hours: > 0m, Amount: not 0m }
                ? ManufacturingRules.Round(reduction.Amount * Math.Min(x, reduction.Hours) / reduction.Hours, decimals)
                : 0m;
            var amount = Curve(before + corrected) - Curve(before);
            if (amount != 0m)
            {
                result.Add(new FixedOverheadReturn(order, original, corrected, amount));
            }
        }

        return result;
    }

    /// <summary>The returns of a month as its settlement will compute them now, from the reads.</summary>
    internal static IReadOnlyList<FixedOverheadReturn> Returns(CompanyId company, string rule, FixedOverheadHoursRow? row, IReadContext reads) =>
        row?.Corrections is not { Count: > 0 }
            ? []
            : Returns(
                row,
                month => reads.Get<FixedOverheadHoursRow>(ProductionStreamsM2.FixedOverheadHours(company, rule, month)),
                month => reads.Get<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverhead(company, rule, month)),
                ManufacturingRules.AccountingCurrency(reads).Decimals);

    /// <summary>
    /// The returns with each order that has no posting setup kept at what <paramref name="recorded"/> holds for it: it
    /// posts nothing, so its next settlement measures from what was posted, and it never keeps a month unsettled.
    /// </summary>
    internal static IReadOnlyList<FixedOverheadReturn> KeepRecorded(CompanyId company, IReadOnlyList<FixedOverheadReturn> returns, IReadOnlyList<FixedOverheadReturn>? recorded, IReadContext reads)
    {
        var orders = returns.Select(r => r.OrderNo).Concat(recorded?.Select(r => r.OrderNo) ?? []).Distinct(StringComparer.Ordinal).ToArray();
        var noSetup = orders.Where(o => Detail(company, o, reads) is not { Setup: not null }).ToHashSet(StringComparer.Ordinal);
        if (noSetup.Count == 0)
        {
            return returns;
        }

        return [.. returns.Where(r => !noSetup.Contains(r.OrderNo))
            .Concat(recorded?.Where(r => noSetup.Contains(r.OrderNo)) ?? [])
            .OrderBy(r => r.OrderNo, StringComparer.Ordinal)
            .ThenBy(r => r.OriginalPeriod)];
    }

    /// <summary>The orders a month's settlement can move: those with hours and those with corrections, in ordinal order.</summary>
    internal static string[] AffectedOrders(FixedOverheadHoursRow? row) =>
        [.. (row?.Orders.Select(o => o.OrderNo) ?? []).Concat(row?.Corrections?.Select(c => c.OrderNo) ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The orders with a notice of a fixed overhead settlement in their inbox that is not applied, in ordinal order: the
    /// settlement is in the ledger, and the costing of the order after it failed, was refused or has not come yet.
    /// </summary>
    internal static string[] OrdersLeft(CompanyId company, IReadContext reads) =>
        [.. ProductionCloseRows.Notified(company, reads).Where(order =>
        {
            var target = InventoryM2Streams.ProductionTarget(order);
            var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, target));
            for (var n = (inbox?.Applied ?? 0) + 1; n <= (inbox?.Counter ?? 0); n++)
            {
                if (reads.Get<CostNoticeState>(InventoryM2Streams.CostNotice(company, target, n))?.Source.StartsWith(SourcePrefix, StringComparison.Ordinal) == true)
                {
                    return true;
                }
            }

            return false;
        })];

    /// <summary>
    /// Refuses a reversal of an earlier month's fixed overhead time when a later, already-closed month has settled
    /// returns for the same order and original month (#650): inserting a correction before that closed month would
    /// shift its cumulative <c>C_before</c> while its closed period blocks re-settlement, losing or over-returning cents.
    /// </summary>
    public static TypedError? CheckReversalBeforeClosedReturnMonth(
        CompanyId company,
        string orderNo,
        DateOnly reversalDate,
        DateOnly originalDate,
        IReadOnlyList<FixedOverheadHours> hours,
        IReadContext reads)
    {
        var revMonth = Month(reversalDate);
        var origMonth = Month(originalDate);
        if (revMonth < origMonth || hours.Count == 0)
        {
            return null;
        }

        // A row's key is company, rule and month. Each row read counts for the plan's limit, so only those that matter are read (#922).
        var rules = hours.Select(h => h.RuleCode).ToHashSet(StringComparer.Ordinal);
        var keys = (reads.Get<RecordKeys>(ProductionStreamsM2.FixedOverheadHoursDirectory(company))?.Keys ?? [])
            .Where(k => k.Split(':') is [_, var rule, var month] && rules.Contains(rule) && string.CompareOrdinal(month, Text(revMonth)) > 0);
        foreach (var key in keys.Order(StringComparer.Ordinal))
        {
            var row = reads.Get<FixedOverheadHoursRow>(StreamId.For(ProductionStreamsM2.FixedOverheadHoursCategory, key));
            if (row is null)
            {
                continue;
            }

            var settled = reads.Get<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverhead(company, row.RuleCode, row.Period));
            var touchesOrderAndOrigin =
                (row.Corrections?.Any(c => c.OrderNo == orderNo && c.OriginalPeriod == origMonth) ?? false)
                || (settled?.Returns?.Any(r => r.OrderNo == orderNo && r.OriginalPeriod == origMonth) ?? false);
            if (!touchesOrderAndOrigin)
            {
                continue;
            }

            if (ManufacturingRules.CheckPeriod(company, row.Period.AddMonths(1).AddDays(-1), ManufacturingRules.Name<SettleFixedOverhead>(), reads) is not null)
            {
                return new TypedError(
                    ProductionErrors.ReversalBeforeClosedReturnMonth,
                    $"Cannot date the reversal of {Text(origMonth)} time for {orderNo} in {Text(revMonth)}: later month {Text(row.Period)} already has fixed overhead return corrections for {row.RuleCode} and is closed.",
                    "postingDate",
                    "no-reversal-before-closed-return-month",
                    new SuggestedCommand(ManufacturingRules.Name<ReopenPeriod>(), $"Reopen {Text(row.Period)} or date the reversal after {Text(row.Period)}."),
                    ErrorArgs.Of(("rule", row.RuleCode), ("order", orderNo), ("originalPeriod", Text(origMonth)), ("closedPeriod", Text(row.Period))));
            }
        }

        return null;
    }

    /// <summary>
    /// True when <paramref name="settled"/> carries the exact same per-order vector of positive counted hours as
    /// <paramref name="current"/> (#645). Pre-#645 zero-excess settlements (empty <c>Reductions</c> with matching total
    /// <c>Hours</c>) are treated as matching so historical closed months do not turn stale.
    /// </summary>
    public static bool SameOrderHours(FixedOverheadSettlementState? settled, IReadOnlyList<FixedOverheadReduction> current) =>
        settled is not null
        && ((settled.Excess == 0m && settled.Reductions.Count == 0 && settled.Hours == current.Where(r => r.Hours > 0m).Sum(r => r.Hours))
            || SameOrderHours(settled.Reductions, current));

    /// <summary>
    /// True when two reduction/order lists carry the exact same per-order vector of positive counted hours (#645).
    /// </summary>
    public static bool SameOrderHours(IReadOnlyList<FixedOverheadReduction>? settled, IReadOnlyList<FixedOverheadReduction> current)
    {
        static (string OrderNo, decimal Hours)[] Vector(IReadOnlyList<FixedOverheadReduction>? rows) =>
            [.. (rows ?? []).Where(r => r.Hours > 0m)
                .GroupBy(r => r.OrderNo, StringComparer.Ordinal)
                .Select(g => (g.Key, g.Sum(r => r.Hours)))
                .Where(x => x.Item2 > 0m)
                .OrderBy(x => x.Key, StringComparer.Ordinal)];

        return Vector(settled).SequenceEqual(Vector(current));
    }

    /// <summary>True when two lists of returns give the same amount per order and original month.</summary>
    public static bool SameReturns(IReadOnlyList<FixedOverheadReturn>? a, IReadOnlyList<FixedOverheadReturn>? b)
    {
        static (string, DateOnly, decimal)[] Key(IReadOnlyList<FixedOverheadReturn>? returns) =>
            [.. (returns ?? []).Where(r => r.Amount != 0m)
                .GroupBy(r => (r.OrderNo, r.OriginalPeriod))
                .Select(g => (g.Key.OrderNo, g.Key.OriginalPeriod, g.Sum(r => r.Amount)))
                .OrderBy(x => x.OrderNo, StringComparer.Ordinal)
                .ThenBy(x => x.OriginalPeriod)];

        return Key(a).SequenceEqual(Key(b));
    }

    /// <summary>A = min(rate × H, F_actual × H / max(H, N)), rounded to the currency.</summary>
    public static decimal Absorbed(decimal hours, decimal atRate, decimal actual, decimal normal, int decimals) =>
        hours <= 0m ? 0m : Math.Min(atRate, ManufacturingRules.Round(actual * hours / Math.Max(hours, normal), decimals));

    public static Decision Settle(SettleFixedOverhead c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var currency = ManufacturingRules.AccountingCurrency(reads);
        var errors = new List<TypedError>();
        var rule = ManufacturingRules.IsCode(c.RuleCode) ? reads.Get<OverheadRuleState>(ManufacturingStreams.OverheadRule(company, c.RuleCode)) : null;
        if (c.Period.Day != 1)
        {
            errors.Add(new TypedError(
                ProductionErrors.FixedOverheadActualInvalid,
                "The period is the first day of a month.",
                "period",
                "period-month-start",
                args: ErrorArgs.Of(("period", ManufacturingRules.Day(c.Period)))));
        }

        var version = Version(rule, Month(c.Period));
        var fixedMonth = version is { Behaviour: OverheadBehaviour.Fixed };
        var hoursRow = rule is null || c.Period.Day != 1 ? null : reads.Get<FixedOverheadHoursRow>(ProductionStreamsM2.FixedOverheadHours(company, rule.Code, c.Period));
        var previous = rule is null || c.Period.Day != 1 ? null : reads.Get<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverhead(company, rule.Code, c.Period));
        List<FixedOverheadReturn> returns = rule is null || hoursRow is null ? [] : KeepRecorded(company, Returns(company, rule.Code, hoursRow, reads), previous?.Returns, reads).ToList();

        // A month whose rule version is not fixed is still settled for the returns of its corrections (H 0) or to undo
        // earlier reductions if the rule version changed from fixed to non-fixed (#623 decision 97, #651).
        var hadPriorReductions = previous?.Reductions.Any(r => r.Amount != 0m) == true;
        if (!fixedMonth && (rule is null || (returns.Count == 0 && previous?.Returns is not { Count: > 0 } && !hadPriorReductions)))
        {
            errors.Add(new TypedError(
                ProductionErrors.OverheadRuleNotFixed,
                $"{c.RuleCode} is not a fixed overhead rule in {Text(Month(c.Period))}.",
                "ruleCode",
                "rule-fixed",
                args: ErrorArgs.Of(("rule", c.RuleCode ?? ""))));
        }

        if (c.ActualFixedOverhead < 0m || ManufacturingRules.Decimals(c.ActualFixedOverhead) > currency.Decimals)
        {
            errors.Add(new TypedError(
                ProductionErrors.FixedOverheadActualInvalid,
                "The actual fixed overhead must be at least 0 at the currency's precision.",
                "actualFixedOverhead",
                "amount-non-negative"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var code = rule!.Code;
        var period = c.Period;
        var monthEnd = period.AddMonths(1).AddDays(-1);
        var stream = ProductionStreamsM2.FixedOverhead(company, code, period);
        var (hours, atRate, orders) = fixedMonth ? Hours(hoursRow) : (0m, 0m, Array.Empty<FixedOverheadReduction>());
        var sameOrderHours = fixedMonth ? SameOrderHours(previous, orders) : !hadPriorReductions;
        if (previous is not null && previous.Hours == hours && sameOrderHours && previous.ActualFixedOverhead == c.ActualFixedOverhead && SameReturns(previous.Returns, returns))
        {
            return Decision.Refuse(new TypedError(
                ProductionErrors.CostUpToDate,
                $"{code} is settled for {Text(period)} on the same hours, actual fixed overhead and returns.",
                "period",
                "settlement-changes",
                args: ErrorArgs.Of(("rule", code), ("period", Text(period)))));
        }

        var normal = fixedMonth ? version!.NormalCapacityHours ?? 0m : 0m;
        var absorbed = Absorbed(hours, atRate, c.ActualFixedOverhead, normal, currency.Decimals);
        var excess = atRate - absorbed;

        // Record every order with positive counted hours (also with a 0 share when excess is 0) so the per-order hours
        // vector is part of the settlement's staleness fingerprint (#645).
        var reductions = new List<FixedOverheadReduction>();
        if (hours != 0m)
        {
            decimal cumulative = 0m, before = 0m;
            foreach (var order in orders.Where(o => o.Hours > 0m))
            {
                cumulative += order.Hours;
                var upTo = excess == 0m ? 0m : ManufacturingRules.Round(excess * cumulative / hours, currency.Decimals);
                reductions.Add(new FixedOverheadReduction(order.OrderNo, order.Hours, upTo - before));
                before = upTo;
            }
        }

        // Per order, what its WIP moves by: −(the change of its reduction) + (the change of its returns); per absorption
        // account the opposite (a reduction on the month's recorded/current account, a return on the original month's
        // recorded absorption account, #651).
        var wip = new SortedDictionary<string, (ProductionMovementDetail Detail, decimal Delta)>(StringComparer.Ordinal);
        var absorption = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        var unaccounted = false;
        void Absorb(string? account, decimal amount)
        {
            if (account is null)
            {
                // No version with an absorption account to post the change on: refused below, never an unbalanced entry.
                unaccounted |= amount != 0m;
                return;
            }

            absorption[account] = absorption.GetValueOrDefault(account) + amount;
        }

        var previousAccount = previous?.AbsorptionAccount ?? version?.AbsorptionAccount;
        var currentAccount = fixedMonth ? version?.AbsorptionAccount : null;
        var names = reductions.Select(r => r.OrderNo).Concat(previous?.Reductions.Select(r => r.OrderNo) ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        foreach (var name in names)
        {
            var before = previous?.Reductions.FirstOrDefault(r => r.OrderNo == name)?.Amount ?? 0m;
            var after = reductions.FirstOrDefault(r => r.OrderNo == name)?.Amount ?? 0m;
            var delta = after - before;
            var sameAccount = string.Equals(previousAccount, currentAccount, StringComparison.Ordinal);
            if (delta == 0m && (before == 0m || sameAccount))
            {
                continue;
            }

            if (Detail(company, name, reads) is { Setup: not null } detail)
            {
                if (delta != 0m)
                {
                    wip[name] = (detail, (wip.TryGetValue(name, out var had) ? had.Delta : 0m) - delta);
                }

                if (sameAccount)
                {
                    Absorb(currentAccount, delta);
                }
                else
                {
                    if (before != 0m)
                    {
                        Absorb(previousAccount, -before);
                    }

                    if (after != 0m)
                    {
                        Absorb(currentAccount, after);
                    }
                }

                continue;
            }

            // An order without a posting setup posts no reduction, so the settlement keeps its recorded amount (including
            // 0 when before == 0, preserving its counted hours for SameOrderHours so it never loops, #645).
            var at = reductions.FindIndex(r => r.OrderNo == name);
            if (at >= 0)
            {
                reductions[at] = reductions[at] with { Amount = before };
            }
            else if (previous?.Reductions.FirstOrDefault(r => r.OrderNo == name) is { } kept)
            {
                reductions.Add(kept);
            }
        }

        // The returns for the month's corrections (#623, decision 97): only the change since the last settlement posts,
        // against the original month's recorded absorption account (#651).
        var returnKeys = returns.Select(r => (r.OrderNo, r.OriginalPeriod))
            .Concat(previous?.Returns?.Select(r => (r.OrderNo, r.OriginalPeriod)) ?? [])
            .Distinct()
            .OrderBy(k => k.OrderNo, StringComparer.Ordinal)
            .ThenBy(k => k.OriginalPeriod)
            .ToArray();
        foreach (var (name, original) in returnKeys)
        {
            var kept = previous?.Returns?.FirstOrDefault(r => r.OrderNo == name && r.OriginalPeriod == original);
            var at = returns.FindIndex(r => r.OrderNo == name && r.OriginalPeriod == original);
            var delta = (at >= 0 ? returns[at].Amount : 0m) - (kept?.Amount ?? 0m);
            if (delta == 0m)
            {
                continue;
            }

            // KeepRecorded left an order without a posting setup at what was recorded, so it has no delta here.
            if (Detail(company, name, reads) is { Setup: not null } detail)
            {
                wip[name] = (detail, (wip.TryGetValue(name, out var had) ? had.Delta : 0m) + delta);
                var originalAccount = reads.Get<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverhead(company, code, original))?.AbsorptionAccount;
                Absorb(originalAccount ?? (Version(rule, original) ?? version)?.AbsorptionAccount, -delta);
            }
        }

        var deltas = wip.Where(w => w.Value.Delta != 0m).Select(w => (Order: w.Key, w.Value.Detail, w.Value.Delta)).ToArray();
        if (unaccounted)
        {
            return Decision.Refuse(new TypedError(
                ProductionErrors.OverheadRuleNotFixed,
                $"{code} has no version in {Text(period)} with an absorption account to post the settlement's changes on.",
                "ruleCode",
                "rule-absorption-account",
                args: ErrorArgs.Of(("rule", code), ("period", Text(period)))));
        }

        // A settlement posts whenever any line is non-zero: WIP changes that cancel can still leave absorption lines on two
        // accounts (a reduction on the month's, a return on the original month's), which are period-checked and numbered too.
        var posts = deltas.Length > 0 || absorption.Values.Any(v => v != 0m);
        if (posts && ManufacturingRules.CheckPeriod(company, monthEnd, ManufacturingRules.Name<SettleFixedOverhead>(), reads) is { } periodError)
        {
            return Decision.Refuse(periodError);
        }

        Decision Finish(string? no)
        {
            IReadOnlyList<FixedOverheadReturn>? recorded = returns.Count == 0
                ? null
                : [.. returns.OrderBy(r => r.OrderNo, StringComparer.Ordinal).ThenBy(r => r.OriginalPeriod)];
            var recordedAccount = reductions.Any(r => r.Amount != 0m) ? currentAccount : null;
            var decision = Decision.Emit(stream, new FixedOverheadSettled(code, period, hours, normal, c.ActualFixedOverhead, absorbed, excess, no, [.. reductions.OrderBy(r => r.OrderNo, StringComparer.Ordinal)], recorded, recordedAccount));
            var lines = new List<JournalLine>();
            foreach (var (order, detail, delta) in deltas)
            {
                // The order's cost stream takes the reduction or return as a notice (it reads no order, MF165).
                var notice = new CostNoticeLine(0, 0, new CostElements(ManufacturingOverhead: delta));
                decision = CostNotices.Send(company, InventoryM2Streams.ProductionTarget(order), Source(code, period), monthEnd, [notice], decision, reads)
                    .AndSave(ProductionStreams.Pending(company, order), new ProductionPendingRow(order, true));
                lines.Add(new JournalLine(detail.Setup!.WipAccount, new Money(delta, currency), detail.Dimensions, Description: $"{no} fixed overhead {code}", CostObject: new CostObjectRef(CostObjectKinds.ProductionOrder, order)));
            }

            foreach (var (account, amount) in absorption.Where(a => a.Value != 0m))
            {
                lines.Add(ProductionPostings.Line(account, amount, null, no ?? "", $"fixed overhead {code}", currency));
            }

            if (lines.Count > 0)
            {
                decision = decision.AndPost(new JournalEntry(monthEnd, lines, no));
            }

            return decision;
        }

        return !posts ? Finish(null) : Decision.WithNumber(
                InventoryNumberSeries.For(reads, InventoryNumberSeries.CostAdjustmentKind, InventoryNumberSeries.CostAdjustment, ManufacturingRules.Name<SettleFixedOverhead>(), c.Period, null, null),
                number => Finish(number.Value));
    }

    /// <summary>The source of a settlement's notices: <c>overhead:{rule}:{yyyy-MM}</c>.</summary>
    public static string Source(string rule, DateOnly period) => $"{SourcePrefix}{rule}:{Text(period)}";

    /// <summary>The prefix of a fixed overhead settlement's notice source.</summary>
    public const string SourcePrefix = "overhead:";

    /// <summary>An order's data from its cost stream, or its release row when the stream has not started.</summary>
    private static ProductionMovementDetail? Detail(CompanyId company, string order, IReadContext reads)
    {
        if (ProductionCostRows.Get(reads, company, order)?.Detail is { } detail)
        {
            return detail;
        }

        for (var version = 1L; version <= 1000; version++)
        {
            var row = reads.Get<ProductionMovementRow>(ProductionStreams.Movement(company, order, version));
            if (row is null)
            {
                return null;
            }

            if (row.Detail is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// <c>production.overhead-unsettled</c>: a fixed rule with hours or returns in a month of the period and no
    /// settlement on the current hours and returns.
    /// </summary>
    public static IEnumerable<(string Rule, DateOnly Period)> Unsettled(CompanyId company, DateOnly start, DateOnly end, IReadContext reads)
    {
        var keys = reads.Get<RecordKeys>(ManufacturingStreams.OverheadRuleDirectory(company))?.Keys ?? [];
        foreach (var key in keys)
        {
            var rule = reads.Get<OverheadRuleState>(StreamId.For(ManufacturingStreams.OverheadRuleCategory, key));
            if (rule is null || !rule.Versions.Any(v => v.Behaviour == OverheadBehaviour.Fixed))
            {
                continue;
            }

            for (var month = Month(start); month <= end; month = month.AddMonths(1))
            {
                if (UnsettledMonth(company, rule, month, reads))
                {
                    yield return (rule.Code, month);
                }
            }
        }
    }

    /// <summary>One rule and month of <see cref="Unsettled"/> (the blocker's rule; the period-end pass's too, #601).</summary>
    internal static bool UnsettledMonth(CompanyId company, string ruleCode, DateOnly month, IReadContext reads) =>
        reads.Get<OverheadRuleState>(ManufacturingStreams.OverheadRule(company, ruleCode)) is { } rule && UnsettledMonth(company, rule, month, reads);

    /// <summary>
    /// A month needs a settlement when it has none and its hours or a current return are not 0, or when its hours or its
    /// current returns differ from its settlement's (#623, decision 97). A month with only corrections whose returns
    /// are all 0 needs none.
    /// </summary>
    private static bool UnsettledMonth(CompanyId company, OverheadRuleState rule, DateOnly month, IReadContext reads)
    {
        var row = reads.Get<FixedOverheadHoursRow>(ProductionStreamsM2.FixedOverheadHours(company, rule.Code, month));
        if (row is null || (row.Orders.Count == 0 && row.Corrections is not { Count: > 0 }))
        {
            return false;
        }

        // A month whose version is not fixed counts only its returns (H 0) and any lingering reductions to undo (#651).
        var fixedMonth = Version(rule, month) is { Behaviour: OverheadBehaviour.Fixed };
        var settled = reads.Get<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverhead(company, rule.Code, month));
        var (hours, _, orders) = fixedMonth ? Hours(row) : (0m, 0m, Array.Empty<FixedOverheadReduction>());
        var returns = KeepRecorded(company, Returns(company, rule.Code, row, reads), settled?.Returns, reads);
        return settled is null
            ? hours != 0m || returns.Count > 0
            : (fixedMonth && (settled.Hours != hours || !SameOrderHours(settled, orders)))
                || (!fixedMonth && settled.Reductions.Any(r => r.Amount != 0m))
                || !SameReturns(settled.Returns, returns);
    }
}
