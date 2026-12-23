using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Projects;
using NewDay.Modules.Reporting;

namespace NewDay.DemoData;

/// <summary>
/// <c>verify</c> (docs/specs/demo-data.md 7) on the <c>memory</c> and <c>local</c> targets: V1–V10, V11–V15 for a
/// scenario that moves stock (D2), the home key figures and the smoke list, read in process from the kernel (<see cref="DemoSnapshot"/>). It writes nothing: the WIP check of V8 simulates. Every check is computed from
/// the kernel alone, so a verify after the run gives the same findings as the one the run ends with.
/// </summary>
internal static partial class DemoVerifier
{
    /// <summary>The scenario company's country: a VAT number with another member state's prefix is an EU customer.</summary>
    private const string HomeCountry = "EE";

    public static async Task<DemoVerifyReport> VerifyAsync(DemoRun run, DemoTarget target, Action<IReadOnlyList<string>>? onReplayRead, CancellationToken cancellationToken)
    {
        DemoSnapshot snapshot;
        switch (target)
        {
            case MemoryTarget memory:
                snapshot = DemoSnapshot.Of(memory, run);
                break;
            case LocalTarget local when local.Prepared:
                snapshot = await DemoSnapshot.OfAsync(local, run, onReplayRead, cancellationToken).ConfigureAwait(false);
                break;
            default:
                return new DemoVerifyReport([new DemoCheckResult("target", false, ["This target cannot be verified in process; verify on memory or local."])]);
        }

        return await VerifyAsync(run, snapshot, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Verifies a snapshot of the target.</summary>
    /// <param name="run">The run.</param>
    /// <param name="snapshot">What the target holds.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <param name="model">
    /// The engine's live quantity model after <c>generate</c>, which V15 compares with <c>stock.on-hand</c>; null for a
    /// standalone <c>verify</c>, which rebuilds it from the log of the engine's own plans.
    /// </param>
    public static async Task<DemoVerifyReport> VerifyAsync(DemoRun run, DemoSnapshot snapshot, CancellationToken cancellationToken, StockModel? model = null)
    {
        var facts = new Facts(run, snapshot) { Model = model };
        var checks = new List<DemoCheckResult>
        {
            Check("V1", V1(facts)),
            Check("V2", await OpenItems(facts, receivables: true, cancellationToken).ConfigureAwait(false)),
            Check("V3", await OpenItems(facts, receivables: false, cancellationToken).ConfigureAwait(false)),
            Check("V4", await V4(facts, cancellationToken).ConfigureAwait(false)),
            Check("V5", await V5(facts, cancellationToken).ConfigureAwait(false)),
            Check("V6", V6(facts)),
            Check("V7", V7(facts)),
            Check("V8", await V8(facts, cancellationToken).ConfigureAwait(false)),
            Check("V9", V9(facts)),
            Check("V10", V10(facts)),
            Check("key-figures", await KeyFiguresCheck(facts, cancellationToken).ConfigureAwait(false)),
            Check("smoke", await Smoke(facts, cancellationToken).ConfigureAwait(false)),
        };
        if (DemoAccess.MovesStock(run))
        {
            checks.Insert(checks.Count - 2, Check("V11", await V11(facts, cancellationToken).ConfigureAwait(false)));
            checks.Insert(checks.Count - 2, Check("V12", await NotInvoiced(facts, received: true, cancellationToken).ConfigureAwait(false)));
            checks.Insert(checks.Count - 2, Check("V13", await NotInvoiced(facts, received: false, cancellationToken).ConfigureAwait(false)));
            checks.Insert(checks.Count - 2, Check("V14", await V14(facts, cancellationToken).ConfigureAwait(false)));
            checks.Insert(checks.Count - 2, Check("V15", await V15(facts, cancellationToken).ConfigureAwait(false)));
        }

        if (DemoAccess.Makes(run))
        {
            checks.Insert(checks.Count - 2, Check("V16", await V16(facts, cancellationToken).ConfigureAwait(false)));
            checks.Insert(checks.Count - 2, Check("V17", await V17(facts, cancellationToken).ConfigureAwait(false)));
            checks.Insert(checks.Count - 2, Check("V18", await V18(facts, cancellationToken).ConfigureAwait(false)));
            checks.Insert(checks.Count - 2, Check("V19", await V19(facts, cancellationToken).ConfigureAwait(false)));
        }

        return new DemoVerifyReport(checks);
    }

    private static DemoCheckResult Check(string id, List<string> findings) => new(id, findings.Count == 0, findings);

    /// <summary>The product's costing workers (2.5, decision 24): their commands carry no demo source and are not the demo actors'.</summary>
    private static bool IsCostingWorker(Actor actor) => actor == CostingWorker.Actor || actor == ProductionCostingWorker.Actor;

    /// <summary>What every check reads: the company's audit trail, log and journal, and the run's calendar.</summary>
    private sealed class Facts
    {
        public Facts(DemoRun run, DemoSnapshot target)
        {
            Run = run;
            Target = target;
            Audit = [.. target.Audit];
            Commands = Audit.Select(a => a.CommandId).ToHashSet();
            Log = target.Log;
            Journal = target.Journal;
            Order = new Dictionary<Guid, int>();
            for (var i = 0; i < Audit.Length; i++)
            {
                Order.TryAdd(Audit[i].CommandId, i);
            }

            for (var year = run.Start.Year - 1; year <= run.Today.Year + 1; year++)
            {
                foreach (var h in EstonianHolidays.For(year))
                {
                    Holidays.Add(h.Date);
                }
            }
        }

        public DemoRun Run { get; }

        /// <summary>The engine's live quantity model (after <c>generate</c>), or null.</summary>
        public StockModel? Model { get; init; }

        public DemoSnapshot Target { get; }

        public AuditRecord[] Audit { get; }

        public HashSet<Guid> Commands { get; }

        public IReadOnlyList<RecordedEvent> Log { get; }

        public IReadOnlyList<PostedEntry> Journal { get; }

        public Dictionary<Guid, int> Order { get; }

        public HashSet<DateOnly> Holidays { get; } = [];

        public bool IsWorkingDay(DateOnly d) => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !Holidays.Contains(d);

        public DateOnly NextWorkingDay(DateOnly d)
        {
            while (!IsWorkingDay(d))
            {
                d = d.AddDays(1);
            }

            return d;
        }

        /// <summary>The filing day of month <paramref name="m"/>: the 20th of the next month, or the next working day.</summary>
        public DateOnly FilingDay(DateOnly m) => NextWorkingDay(new DateOnly(m.AddMonths(1).Year, m.AddMonths(1).Month, 20));

        /// <summary>The months of the run whose returns are due by Today.</summary>
        public IReadOnlyList<DateOnly> FiledMonths
        {
            get
            {
                var months = new List<DateOnly>();
                for (var m = MonthStart(Run.Start); FilingDay(m) <= Run.Today; m = m.AddMonths(1))
                {
                    months.Add(m);
                }

                return months;
            }
        }

        public DateOnly ReopenedMonth
        {
            get
            {
                var r = MonthStart(Run.Today).AddMonths(-4);
                return r < Run.Start ? MonthStart(Run.Start) : r;
            }
        }

        public DateOnly ReopenDay
        {
            get
            {
                var m = MonthStart(Run.Today).AddMonths(-2);
                return NextWorkingDay(new DateOnly(m.Year, m.Month, 25));
            }
        }

        public bool ReopenDue => FilingDay(ReopenedMonth) < ReopenDay && ReopenDay <= Run.Today;

        public IEnumerable<JsonElement> Events(string contract) => Log.Where(e => e.ContractName == contract).Select(e => Json(e.Event));

        public CommandContext Context => new(
            Run.Tenant,
            Run.Company,
            DemoActors.Agent,
            OnBehalfOf: DemoActors.Accountant,
            Provenance: new Provenance("Verify the demo data", [new SourceReference("demo", $"{Run.Scenario}/verify")]) { Vouched = true });
    }

    private static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);

    private static DateOnly MonthEnd(DateOnly d) => MonthStart(d).AddMonths(1).AddDays(-1);

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static JsonElement Json(object value) => JsonDocument.Parse(KernelJson.Serialize(value)).RootElement.Clone();

    private static DateOnly Date(JsonElement e, string name) => DateOnly.ParseExact(e.GetProperty(name).GetString()![..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DateOnly TallinnDate(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, DemoRun.TallinnZone).DateTime);

    /// <summary>V1: every entry balances, the trial balance is zero for every month, every entry is audited.</summary>
    private static List<string> V1(Facts f)
    {
        var findings = new List<string>();
        foreach (var posted in f.Journal)
        {
            var sum = posted.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount);
            if (sum != 0)
            {
                findings.Add($"Entry {posted.Sequence} ({posted.Entry.DocumentNo}) does not balance: {sum}.");
            }
        }

        foreach (var month in f.Journal.GroupBy(p => MonthStart(p.Entry.PostingDate)))
        {
            var sum = month.SelectMany(p => p.Entry.Lines).Where(l => l.Ledger is null).Sum(l => l.Amount.Amount);
            if (sum != 0)
            {
                findings.Add($"The trial balance of {month.Key:yyyy-MM} is {sum}, not 0.");
            }
        }

        var unaudited = f.Target.Unaudited;
        if (unaudited > 0)
        {
            findings.Add($"{unaudited} journal entries have no audit record.");
        }

        return findings;
    }

    /// <summary>V2 and V3: the aged receivables (payables) total equals the open items and the control accounts' balance.</summary>
    private static async Task<List<string>> OpenItems(Facts f, bool receivables, CancellationToken cancellationToken)
    {
        var figures = await ReadKeyFigures(f, cancellationToken).ConfigureAwait(false);
        var items = receivables ? figures.Receivables : figures.Payables;
        var what = receivables ? "receivables" : "payables";
        if (items is null)
        {
            return [$"The key figures have no {what}."];
        }

        var ledger = items.Ledger;
        if (!receivables)
        {
            // V3 (spec 7): the payables control accounts' balance is taken without the entries of revaluation.* commands,
            // because the open items stay at their booking rate while the month-end revaluation moves the ledger.
            var controls = await PayablesAccounts(f, cancellationToken).ConfigureAwait(false);
            var revaluations = f.Audit.Where(a => a.CommandName.StartsWith("revaluation.", StringComparison.Ordinal)).Select(a => a.CommandId).ToHashSet();
            var revalued = f.Journal
                .Where(p => revaluations.Contains(p.CommandId) && p.Entry.PostingDate <= f.Run.Today)
                .SelectMany(p => p.Entry.Lines)
                .Where(l => l.Ledger is null && controls.Contains(l.Account))
                .Sum(l => l.Amount.Amount);
            ledger += revalued;
        }

        return items.Open == ledger
            ? []
            : [string.Create(CultureInfo.InvariantCulture, $"Open {what} {items.Open} differ from the control accounts' {ledger} by {ledger - items.Open}.")];
    }

    /// <summary>The payables control accounts: those of the company's vendor posting groups.</summary>
    private static async Task<HashSet<string>> PayablesAccounts(Facts f, CancellationToken cancellationToken)
    {
        var scope = Scope(f);
        var groups = await scope.AllStatesWithinCapAsync(FinanceStreams.VendorPostingGroupCategory, scope.CompanyPrefix, 1000, cancellationToken).ConfigureAwait(false);
        return [.. groups.Select(g => g.State).OfType<VendorPostingGroupState>().Select(g => g.PayablesAccount).OfType<string>()];
    }

    /// <summary>V4: KMD every filed month (VD with EU sales), channel manual, filed on the filing day; R's amendment.</summary>
    private static async Task<List<string>> V4(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var filed = f.Log.Where(e => e.ContractName == "vat.return-filed").Select(e => (Json: Json(e.Event), e.CommittedAt)).ToArray();
        var expected = f.FiledMonths;
        foreach (var m in expected)
        {
            var kmd = filed.Where(x => Str(x.Json, "returnCode") == "KMD" && Date(x.Json, "periodStart") == m).ToArray();
            if (kmd.Length != 1)
            {
                findings.Add($"KMD for {m:yyyy-MM} filed {kmd.Length} times, expected once.");
            }
            else if (TallinnDate(kmd[0].CommittedAt) != f.FilingDay(m))
            {
                findings.Add($"KMD for {m:yyyy-MM} was filed on {Iso(TallinnDate(kmd[0].CommittedAt))}, not on {Iso(f.FilingDay(m))}.");
            }
        }

        foreach (var x in filed)
        {
            var m = Date(x.Json, "periodStart");
            if (!expected.Contains(m))
            {
                findings.Add($"{Str(x.Json, "returnCode")} filed for {m:yyyy-MM}, which is not due yet or before Start.");
            }

            if (Str(x.Json, "channel") != "manual")
            {
                findings.Add($"{Str(x.Json, "returnCode")} for {m:yyyy-MM} was filed through {Str(x.Json, "channel")}, not manual.");
            }
        }

        var amended = f.Events("vat.return-amended").ToArray();
        if (f.ReopenDue)
        {
            if (amended.Length != 1 || Str(amended[0], "returnCode") != "KMD" || Date(amended[0], "periodStart") != f.ReopenedMonth)
            {
                findings.Add($"Expected one KMD amendment for {f.ReopenedMonth:yyyy-MM}, found {amended.Length}.");
            }
        }
        else if (amended.Length > 0)
        {
            findings.Add("A return was amended though no month was reopened.");
        }

        if (expected.Count == 0 && f.Run.Today >= f.FilingDay(MonthStart(f.Run.Start)))
        {
            findings.Add("No VAT return was due.");
        }

        // VD: filed for exactly the due months with EU sales (customers whose VAT number has another member state's prefix).
        var euMonths = f.Events("sales.invoice-posted")
            .Where(e => e.TryGetProperty("customer", out var c) && c.ValueKind == JsonValueKind.Object && Str(c, "vatNumber") is { Length: > 2 } vat
                && vat[..2] != HomeCountry && EuVatNumbers.MemberStatePrefixes.Contains(vat[..2]))
            .Select(e => MonthStart(Date(e, "vatDate")))
            .Where(expected.Contains)
            .ToHashSet();
        var vdMonths = filed.Where(x => Str(x.Json, "returnCode") == "VD").Select(x => Date(x.Json, "periodStart")).ToArray();
        foreach (var m in euMonths.Where(m => vdMonths.Count(v => v == m) != 1).Order())
        {
            findings.Add($"VD for {m:yyyy-MM}, a month with EU sales, filed {vdMonths.Count(v => v == m)} times, expected once.");
        }

        foreach (var m in vdMonths.Where(m => !euMonths.Contains(m)).Distinct().Order())
        {
            findings.Add($"VD filed for {m:yyyy-MM}, a month without EU sales.");
        }

        findings.AddRange(await VatEquality(f, expected, cancellationToken).ConfigureAwait(false));
        return findings;
    }

    /// <summary>
    /// V4's equality half: per KMD month, the output and input tax the return settled (its settlement lines on the tax
    /// accounts, net of reversed settlements, amendments included) equal the movements of the tax categories' payable and
    /// deductible accounts with tax dates in that month, settlement entries (vat.* commands) excluded.
    /// </summary>
    private static async Task<List<string>> VatEquality(Facts f, IReadOnlyList<DateOnly> months, CancellationToken cancellationToken)
    {
        var scope = Scope(f);
        var categories = (await scope.AllStatesWithinCapAsync(FinanceStreams.TaxCategoryCategory, scope.CompanyPrefix, 1000, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State).OfType<TaxCategoryState>().ToArray();
        var output = categories.SelectMany(c => new[] { c.PayableAccount, c.ReverseChargePayableAccount }).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var input = categories.Select(c => c.DeductibleAccount).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var vatCommands = f.Audit.Where(a => a.CommandName.StartsWith("vat.", StringComparison.Ordinal)).Select(a => a.CommandId).ToHashSet();

        var booked = f.Journal
            .Where(p => !vatCommands.Contains(p.CommandId))
            .SelectMany(p => p.Entry.Lines.Select(l => (Line: l, p.Entry.PostingDate)))
            .Where(x => x.Line.Ledger is null && (output.Contains(x.Line.Account) || input.Contains(x.Line.Account)))
            .GroupBy(x => MonthStart(x.Line.TaxDate ?? x.PostingDate))
            .ToDictionary(g => g.Key, g => (
                Output: -g.Where(x => output.Contains(x.Line.Account)).Sum(x => x.Line.Amount.Amount),
                Input: g.Where(x => input.Contains(x.Line.Account)).Sum(x => x.Line.Amount.Amount)));

        // The settlement moves the booked tax off the tax accounts: a debit of the output tax, a credit of the input tax.
        var settled = new Dictionary<DateOnly, (decimal Output, decimal Input)>();
        foreach (var e in f.Log.Where(e => e.ContractName is "vat.return-settled" or "vat.settlement-reversed"))
        {
            var json = Json(e.Event);
            if (Str(json, "returnCode") != "KMD")
            {
                continue;
            }

            var m = Date(json, "periodStart");
            var (o, i) = settled.GetValueOrDefault(m);
            foreach (var line in json.GetProperty("lines").EnumerateArray())
            {
                var account = Str(line, "account")!;
                var amount = line.GetProperty("amount").GetDecimal();
                if (output.Contains(account))
                {
                    o += amount;
                }
                else if (input.Contains(account))
                {
                    i -= amount;
                }
            }

            settled[m] = (o, i);
        }

        var findings = new List<string>();
        foreach (var m in months)
        {
            var b = booked.GetValueOrDefault(m);
            var r = settled.GetValueOrDefault(m);
            if (b.Output != r.Output)
            {
                findings.Add(string.Create(CultureInfo.InvariantCulture, $"Output tax of {m:yyyy-MM}: the KMD settled {r.Output}, the VAT accounts moved {b.Output}."));
            }

            if (b.Input != r.Input)
            {
                findings.Add(string.Create(CultureInfo.InvariantCulture, $"Input tax of {m:yyyy-MM}: the KMD settled {r.Input}, the VAT accounts moved {b.Input}."));
            }
        }

        return findings;
    }

    /// <summary>V5: replaying the event log rebuilds identical state.</summary>
    private static async Task<List<string>> V5(Facts f, CancellationToken cancellationToken)
    {
        using var at = f.Target.Clock.Set(DemoRun.Tallinn(f.Run.Today, 18));
        var problem = await f.Target.ReplayProblemAsync(cancellationToken).ConfigureAwait(false);
        return problem is null ? [] : [problem.Length > 500 ? problem[..500] : problem];
    }

    /// <summary>
    /// V6: statements chain (opening = previous closing); the bank G/L balance is the last closing balance less the lines
    /// still open; every open line is of the last two statement days or a receipt without a reference (unidentified).
    /// </summary>
    private static List<string> V6(Facts f)
    {
        var findings = new List<string>();
        var statements = f.Events("bank.statement-imported").OrderBy(e => Date(e, "toDate")).ToArray();
        for (var i = 1; i < statements.Length; i++)
        {
            if (statements[i].GetProperty("openingBalance").GetDecimal() != statements[i - 1].GetProperty("closingBalance").GetDecimal())
            {
                findings.Add($"The statement of {Iso(Date(statements[i], "toDate"))} does not open with the previous closing balance.");
            }
        }

        var imported = f.Events("bank.entry-imported").ToDictionary(e => e.GetProperty("entryId").GetGuid());
        var cleared = new HashSet<Guid>();
        foreach (var e in f.Log)
        {
            switch (e.ContractName)
            {
                case "bank.entry-matched" or "bank.entry-posted-to-account":
                    cleared.Add(Json(e.Event).GetProperty("entryId").GetGuid());
                    break;
                case "bank.entry-unmatched" or "bank.entry-posting-reversed":
                    cleared.Remove(Json(e.Event).GetProperty("entryId").GetGuid());
                    break;
                default:
                    break;
            }
        }

        var open = imported.Where(i => !cleared.Contains(i.Key)).ToArray();
        if (statements.Length > 0)
        {
            var glAccount = f.Events("bank.account-created").Select(e => Str(e, "glAccount")).FirstOrDefault() ?? EstonianAccounts.Bank;
            var gl = f.Journal.SelectMany(p => p.Entry.Lines).Where(l => l.Account == glAccount && l.Ledger is null).Sum(l => l.Amount.Amount);
            var expected = statements[^1].GetProperty("closingBalance").GetDecimal() - open.Sum(o => o.Value.GetProperty("amount").GetDecimal());
            if (gl != expected)
            {
                findings.Add(string.Create(CultureInfo.InvariantCulture, $"The bank G/L balance {gl} is not the last closing balance less the open lines, {expected}."));
            }

            var lastTwo = statements.TakeLast(2).Select(s => Str(s, "statementId")).ToHashSet(StringComparer.Ordinal);
            foreach (var (id, line) in open)
            {
                var recent = lastTwo.Contains(Str(line, "statementId"));
                var unidentified = line.GetProperty("amount").GetDecimal() > 0 && string.IsNullOrEmpty(Str(line, "reference"));
                if (!recent && !unidentified)
                {
                    findings.Add($"Bank line {id} of {Str(line, "statementId")} is open but neither recent nor unidentified.");
                }
            }
        }

        var expectedDays = new List<DateOnly>();
        for (var d = f.Run.Start; d < f.Run.Today; d = d.AddDays(1))
        {
            if (f.IsWorkingDay(d))
            {
                expectedDays.Add(d);
            }
        }

        var days = statements.Select(s => Date(s, "toDate")).ToArray();
        if (!days.SequenceEqual(expectedDays))
        {
            findings.Add($"Statements cover {days.Length} days, expected one for each of the {expectedDays.Count} working days from Start to the day before Today.");
        }

        return findings;
    }

    /// <summary>V7: the months closed at Today are those of 2.4; R was reopened once, on its day, and closed again that day.</summary>
    private static List<string> V7(Facts f)
    {
        var findings = new List<string>();
        var closed = new HashSet<DateOnly>();
        var reopened = new List<(DateOnly Month, DateTimeOffset At)>();
        foreach (var e in f.Log)
        {
            if (e.ContractName == "period.closed")
            {
                closed.Add(Date(Json(e.Event), "start"));
            }
            else if (e.ContractName == "period.reopened")
            {
                var m = Date(Json(e.Event), "start");
                closed.Remove(m);
                reopened.Add((m, e.CommittedAt));
            }
        }

        var expected = new HashSet<DateOnly>();
        for (var m = new DateOnly(f.Run.Start.Year, 1, 1); m < MonthStart(f.Run.Start); m = m.AddMonths(1))
        {
            expected.Add(m);
        }

        foreach (var m in f.FiledMonths)
        {
            expected.Add(m);
        }

        foreach (var m in expected.Except(closed).Order())
        {
            findings.Add($"{m:yyyy-MM} is open; it should be closed.");
        }

        foreach (var m in closed.Except(expected).Order())
        {
            findings.Add($"{m:yyyy-MM} is closed; it should be open.");
        }

        if (f.ReopenDue)
        {
            if (reopened.Count != 1 || reopened[0].Month != f.ReopenedMonth || TallinnDate(reopened[0].At) != f.ReopenDay)
            {
                findings.Add($"Expected {f.ReopenedMonth:yyyy-MM} reopened once on {Iso(f.ReopenDay)}; found {reopened.Count} reopenings.");
            }
        }
        else if (reopened.Count > 0)
        {
            findings.Add($"{reopened.Count} months were reopened before the reopening is due.");
        }

        return findings;
    }

    /// <summary>
    /// V8: every close of a month of the run was preceded the same day by WIP as of its end for every project with time in
    /// it; and posting WIP again as of the last closed month's end (simulated) gives no entry.
    /// </summary>
    private static async Task<List<string>> V8(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var time = f.Events("project-entry.time-recorded").Select(e => (Project: Str(e, "projectCode")!, Date: Date(e, "date"))).Where(t => t.Project != "INTERNAL").ToArray();
        DateOnly? lastClosed = null;
        foreach (var close in f.Audit.Where(a => a.CommandName == "period.close"))
        {
            var month = Date(Json(close.Command), "start");
            if (month < MonthStart(f.Run.Start))
            {
                continue;
            }

            lastClosed = lastClosed is { } l && l > month ? l : month;
            var day = TallinnDate(close.CommittedAt);
            var active = time.Where(t => MonthStart(t.Date) == month).Select(t => t.Project).ToHashSet(StringComparer.Ordinal);
            var posted = f.Audit
                .Where(a => a.CommandName == "project.post-wip" && TallinnDate(a.CommittedAt) == day && f.Order[a.CommandId] < f.Order[close.CommandId])
                .Select(a => Json(a.Command))
                .Where(c => Date(c, "asOf") == MonthEnd(month))
                .Select(c => Str(c, "projectCode")!)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var missing in active.Except(posted).Order(StringComparer.Ordinal))
            {
                findings.Add($"The close of {month:yyyy-MM} on {Iso(day)} had no WIP for {missing}.");
            }
        }

        if (lastClosed is { } last)
        {
            using var at = f.Target.Clock.Set(DemoRun.Tallinn(f.Run.Today, 18));
            foreach (var project in time.Where(t => MonthStart(t.Date) == last).Select(t => t.Project).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var simulated = await f.Target.Kernel.SimulateAsync(f.Context, new PostProjectWip(Guid.Empty, project, MonthEnd(last)), cancellationToken).ConfigureAwait(false);
                if (simulated.JournalEntries.Count > 0)
                {
                    findings.Add($"WIP of {project} as of {Iso(MonthEnd(last))} is not fully posted: posting it again gives an entry.");
                }
                else if (!simulated.Succeeded && simulated.Errors.Any(e => e.Rule != "wip-as-of-not-before-last"))
                {
                    findings.Add($"WIP of {project} as of {Iso(MonthEnd(last))} cannot be simulated: {string.Join("; ", simulated.Errors.Select(e => e.Code))}.");
                }
            }
        }

        return findings;
    }

    /// <summary>
    /// V9: every audit record of the company has an actor, a reason and exactly one demo source of the scenario; the
    /// costing workers' records are exempt (DD86).
    /// </summary>
    private static List<string> V9(Facts f)
    {
        var findings = new List<string>();
        foreach (var a in f.Audit.Where(a => !IsCostingWorker(a.Actor)))
        {
            var demo = a.Provenance.Sources.Where(s => s.Kind == "demo").ToArray();
            if (string.IsNullOrWhiteSpace(a.Provenance.Reason))
            {
                findings.Add($"{a.CommandName} ({a.CommandId}) has no reason.");
            }

            if (demo.Length != 1 || a.Provenance.Sources.Count != 1 || !demo[0].Id.StartsWith(f.Run.Scenario + "/", StringComparison.Ordinal))
            {
                findings.Add($"{a.CommandName} ({a.CommandId}) does not have exactly one demo source of {f.Run.Scenario}.");
            }

            if (a.Actor.Kind == ActorKind.Agent && a.OnBehalfOf != DemoActors.Accountant)
            {
                findings.Add($"{a.CommandName} ({a.CommandId}) by the agent is not on behalf of the accountant.");
            }

            if (a.Actor != DemoActors.Owner && a.Actor != DemoActors.Accountant && a.Actor != DemoActors.Agent)
            {
                findings.Add($"{a.CommandName} ({a.CommandId}) was sent by {a.Actor.Id}, not by a demo actor.");
            }
        }

        if (f.Audit.Length == 0)
        {
            findings.Add("The company has no audit records.");
        }

        return findings;
    }

    /// <summary>
    /// V10: <c>ecb-rates</c> was paused in the plan that applied the packs, and no schedule ran for the company; no system
    /// actor wrote to it but the costing workers (2.5).
    /// </summary>
    private static List<string> V10(Facts f)
    {
        var findings = new List<string>();
        var pause = f.Audit.Where(a => a.CommandName == "schedule.pause" && Str(Json(a.Command), "code") == EuLocalizationModule.EcbScheduleCode).ToArray();
        if (pause.Length != 1)
        {
            findings.Add($"ecb-rates was paused {pause.Length} times, expected once.");
        }
        else if (!f.Audit.Any(a => a.PlanId == pause[0].PlanId && a.CommandName == "countrypack.apply"))
        {
            findings.Add("ecb-rates was not paused in the plan that applied the packs.");
        }

        if (f.Log.Any(e => e.ContractName == "schedule.run-recorded") || f.Audit.Any(a => a.Actor.Kind == ActorKind.System && !IsCostingWorker(a.Actor)))
        {
            findings.Add("A schedule or the system wrote to the demo company.");
        }

        return findings;
    }

    private static Task<KeyFigures> ReadKeyFigures(Facts f, CancellationToken cancellationToken)
    {
        var scope = Scope(f);
        using var at = f.Target.Clock.Set(DemoRun.Tallinn(f.Run.Today, 18));
        return new KeyFiguresService(f.Target.Catalog, scope).ReadAsync(new KeyFiguresRequest(f.Run.Today), cancellationToken);
    }

    private static ReadScope Scope(Facts f) => f.Target.Scope(f.Run, f.Run.Today);

    /// <summary>The home key figures (DD43): every section is there and not zero.</summary>
    private static async Task<List<string>> KeyFiguresCheck(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var k = await ReadKeyFigures(f, cancellationToken).ConfigureAwait(false);
        if (k.Cash is not { Total: not 0 })
        {
            findings.Add("Cash is zero.");
        }

        if (k.Receivables is not { Open: not 0 })
        {
            findings.Add("Receivables are zero.");
        }

        if (k.Payables is not { Open: not 0 })
        {
            findings.Add("Payables are zero.");
        }

        if (k.BalanceSheet is not { Assets: not 0 })
        {
            findings.Add("The balance sheet is empty.");
        }

        if (k.ProfitAndLoss?.YearToDate is not { Revenue: not 0 })
        {
            findings.Add("Revenue this year is zero.");
        }

        if (k.Vat is null)
        {
            findings.Add("The VAT section is missing.");
        }

        if (!k.Work.Any(w => w.Count > 0))
        {
            findings.Add("The work queue is empty.");
        }

        return findings;
    }

    /// <summary>The smoke lists every scenario has (DD44).</summary>
    private static readonly (string List, string Event)[] SmokeLists =
    [
        ("customers", "customer.create"),
        ("vendors", "vendor.create"),
        ("contacts", "contact.create"),
        ("resources", "resource.create"),
        ("sales invoices", "sales.invoice-posted"),
        ("purchase invoices", "purchase.invoice-posted"),
        ("bank statements", "bank.statement-imported"),
        ("journals", "ledger.journal-posted"),
        ("recurring journals", "journal.create-recurring"),
        ("currencies", "currency.created"),
        ("VAT returns", "vat.return-filed"),
    ];

    /// <summary>The smoke lists of the projects company (D1) only: the trading company has no projects or CRM pipeline.</summary>
    private static readonly (string List, string Event)[] ProjectSmokeLists =
    [
        ("projects", "project.create"),
        ("time entries", "project-entry.time-recorded"),
        ("expense entries", "project-entry.expense-recorded"),
        ("contracts", "contract.created"),
        ("opportunities", "crm.opportunity-created"),
        ("interactions", "crm.interaction-logged"),
        ("quotes", "sales.quote-created"),
    ];

    /// <summary>D2's additions to the smoke list (7): items, locations, stock documents, orders, returns and costing.</summary>
    private static readonly (string List, string Event)[] StockSmokeLists =
    [
        ("items", "item.create"),
        ("locations", "location.create"),
        ("stock ledger", "stock.movement-posted"),
        ("stock transfers", "stock.transfer-posted"),
        ("stock issues", "stock.issue-posted"),
        ("stock counts", "stock.count-posted"),
        ("bin moves", "stock.bins-moved"),
        ("purchase orders", "purchase.order-created"),
        ("issued purchase orders", "purchase.order-issued"),
        ("purchase receipts", "purchase.receipt-posted"),
        ("purchase returns", "purchase.return-shipment-posted"),
        ("sales orders", "sales.order-created"),
        ("released sales orders", "sales.order-released"),
        ("sales shipments", "sales.shipment-posted"),
        ("sales returns", "sales.return-receipt-posted"),
        ("cost adjustments", "cost.applied"),
    ];

    /// <summary>
    /// The smoke list (DD44, DD90): every list a person opens first has rows. A stock scenario has D2's lists instead of the
    /// projects company's, its received- and shipped-not-invoiced lists are not empty, and <c>cost.pending</c> is.
    /// </summary>
    private static async Task<List<string>> Smoke(Facts f, CancellationToken cancellationToken)
    {
        // Records (customers, vendors, contacts, resources, projects) have no creation event: their command's audit record
        // stands for the row.
        var names = f.Log.Select(e => e.ContractName).Concat(f.Audit.Select(a => a.CommandName)).ToHashSet(StringComparer.Ordinal);
        var stock = DemoAccess.MovesStock(f.Run);
        // The manufacturing company has no SHOP, so no transfers (4b.5: T8 not used; erratum DME22).
        var lists = SmokeLists.Concat(stock ? StockSmokeLists.Where(s => !DemoAccess.Makes(f.Run) || s.Event != "stock.transfer-posted") : ProjectSmokeLists);
        var findings = lists.Where(s => !names.Contains(s.Event)).Select(s => $"The {s.List} list is empty ({s.Event}).").ToList();
        if (stock)
        {
            if ((await ReadAllAsync<ReceivedNotInvoicedRow>(f, OrderReadNames.ReceivedNotInvoiced, cancellationToken).ConfigureAwait(false)).Count == 0)
            {
                findings.Add($"The {OrderReadNames.ReceivedNotInvoiced} list is empty.");
            }

            if ((await ReadAllAsync<ShippedNotInvoicedRow>(f, OrderReadNames.ShippedNotInvoiced, cancellationToken).ConfigureAwait(false)).Count == 0)
            {
                findings.Add($"The {OrderReadNames.ShippedNotInvoiced} list is empty.");
            }

            if ((await ReadAllAsync<CostPendingRow>(f, InventoryReadNames.CostPending, cancellationToken).ConfigureAwait(false)).Count > 0)
            {
                findings.Add($"The {InventoryReadNames.CostPending} list is not empty.");
            }

            findings.AddRange(await StockSmoke(f, cancellationToken).ConfigureAwait(false));
            if (DemoAccess.Makes(f.Run))
            {
                findings.AddRange(await ManufacturingSmoke(f, cancellationToken).ConfigureAwait(false));
            }
        }

        return findings;
    }

    /// <summary>The movement kinds <c>stock.ledger</c> shows (7, D2): receipt, shipment, price difference, transfer, bin move, issue, count, return in and out.</summary>
    private static readonly (string Name, StockMovementKind[] Kinds)[] LedgerKinds =
    [
        ("purchase receipt", [StockMovementKind.PurchaseReceipt]),
        ("shipment", [StockMovementKind.Shipment]),
        ("price difference", [StockMovementKind.PriceDifference]),
        ("transfer", [StockMovementKind.TransferOut, StockMovementKind.TransferIn]),
        ("bin move", [StockMovementKind.BinMove, StockMovementKind.BinMoveOut, StockMovementKind.BinMoveIn]),
        ("issue", [StockMovementKind.Issue]),
        ("count", [StockMovementKind.Count, StockMovementKind.CountSurplus, StockMovementKind.CountShortage]),
        ("customer return", [StockMovementKind.SalesReturn]),
        ("return to vendor", [StockMovementKind.PurchaseReturn]),
    ];

    /// <summary>
    /// D2's smoke list beyond the lists' events (7): <c>stock.on-hand</c> in an <c>A-</c> and a <c>B-</c> bin, the movement
    /// kinds of <c>stock.ledger</c>, a back order in <c>sales.open-order-lines</c>, <c>lot.trace</c> of a <c>CON</c> lot
    /// (received and shipped), and <c>BS</c> and <c>IS</c> with inventory, GRNI, SNI and the cost of goods sold not zero.
    /// </summary>
    private static async Task<List<string>> StockSmoke(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var onHand = await ReadAllAsync<StockOnHandRow>(f, InventoryReadNames.OnHand, cancellationToken).ConfigureAwait(false);
        // The manufacturing company's accessories all cost under 50, so none has a B- home bin (4.3; erratum DME22).
        foreach (var prefix in DemoAccess.Makes(f.Run) ? new[] { "A-" } : ["A-", "B-"])
        {
            if (!onHand.Any(r => r.Quantity > 0m && r.Bin?.StartsWith(prefix, StringComparison.Ordinal) == true))
            {
                findings.Add($"{InventoryReadNames.OnHand} has no stock in a {prefix}… bin.");
            }
        }

        var movements = f.Log.Select(e => e.Event).OfType<StockMovementPosted>().ToArray();
        var kinds = movements.Select(m => m.Kind).ToHashSet();
        findings.AddRange(LedgerKinds.Where(k => !k.Kinds.Any(kinds.Contains) && !(DemoAccess.Makes(f.Run) && k.Name == "transfer"))
            .Select(k => $"{InventoryReadNames.Ledger} has no {k.Name} movement."));

        // A back order: a line shipped in part, the rest still to ship.
        var open = await ReadAllAsync<OpenSalesOrderLineRow>(f, OrderReadNames.SalesOpenOrderLines, cancellationToken).ConfigureAwait(false);
        if (!open.Any(r => r.Shipped > 0m && r.Outstanding > 0m))
        {
            findings.Add($"{OrderReadNames.SalesOpenOrderLines} has no back order (a line shipped in part).");
        }

        // A CON lot that was received and shipped: traced back to its receipt and forward to its shipment. The manufacturing
        // company sells no lot item: a component lot that was received and consumed instead (erratum DME22).
        var makes = DemoAccess.Makes(f.Run);
        var outKind = makes ? StockMovementKind.Consumption : StockMovementKind.Shipment;
        var shipped = movements.Where(m => m.Kind == outKind && (makes || m.ItemNo.StartsWith("CON-", StringComparison.Ordinal)))
            .SelectMany(m => m.Lines.Where(l => l.Lot is not null).Select(l => (Item: m.ItemNo, Lot: l.Lot!)))
            .Distinct()
            .OrderBy(x => x.Item, StringComparer.Ordinal).ThenBy(x => x.Lot, StringComparer.Ordinal)
            .FirstOrDefault();
        if (shipped.Item is null)
        {
            findings.Add(makes ? "No component lot was consumed, so lot.trace has nothing to show." : "No CON lot was shipped, so lot.trace has nothing to show.");
        }
        else
        {
            var forward = await Trace(f, shipped.Item, shipped.Lot, "forward", cancellationToken).ConfigureAwait(false);
            var backward = await Trace(f, shipped.Item, shipped.Lot, "backward", cancellationToken).ConfigureAwait(false);
            if (!forward.Any(r => r.Kind == (makes ? TraceEdgeKind.Consumption : TraceEdgeKind.Shipment)))
            {
                findings.Add($"{InventoryTraceReadNames.Trace} of {shipped.Item} lot {shipped.Lot} shows no {(makes ? "consumption" : "shipment")}.");
            }

            if (!backward.Any(r => r.Kind is TraceEdgeKind.PurchaseReceipt or TraceEdgeKind.StockReceipt or TraceEdgeKind.OpeningReceipt))
            {
                findings.Add($"{InventoryTraceReadNames.Trace} of {shipped.Item} lot {shipped.Lot} shows no receipt.");
            }
        }

        // The reports: the balance sheet at Today, the income statement of the year to Today.
        var scope = Scope(f);
        using var at = f.Target.Clock.Set(DemoRun.Tallinn(f.Run.Today, 18));
        var reports = new ReportService(scope, f.Target.Clock);
        var bs = await reports.RunAsync(StandardReports.BalanceSheet, new ReportParameters(null, f.Run.Today), cancellationToken).ConfigureAwait(false);
        var income = await reports.RunAsync(StandardReports.IncomeStatement, new ReportParameters(new DateOnly(f.Run.Today.Year, 1, 1), f.Run.Today), cancellationToken).ConfigureAwait(false);
        foreach (var (report, account, name) in new[]
        {
            (bs, EstonianAccounts.Inventory, "inventory"),
            (bs, EstonianAccounts.GoodsReceivedNotInvoiced, "goods received not invoiced"),
            (bs, EstonianAccounts.ShippedNotInvoiced, "shipped not invoiced"),
            (income, EstonianAccounts.Purchases, "the cost of goods sold"),
        })
        {
            if (!report.Rows.Any(r => r.Account == account && r.Cells.Any(c => c.Amount is { } amount && amount != 0m)))
            {
                findings.Add($"{report.Code} shows no {name} ({account}).");
            }
        }

        return findings;
    }

    private static Task<List<LotTraceRow>> Trace(Facts f, string item, string lot, string direction, CancellationToken cancellationToken) =>
        ReadAllAsync<LotTraceRow>(f, InventoryTraceReadNames.Trace, cancellationToken, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["itemNo"] = item,
            ["lot"] = lot,
            ["direction"] = direction,
            ["maxDepth"] = "1",
        });

    /// <summary>Every row of a query of the company, page by page, as of Today.</summary>
    private static async Task<List<T>> ReadAllAsync<T>(Facts f, string name, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? filters = null)
    {
        var query = f.Target.Catalog.Queries.Single(q => q.Name == name);
        var scope = Scope(f);
        using var at = f.Target.Clock.Set(DemoRun.Tallinn(f.Run.Today, 18));
        var rows = new List<T>();
        string? after = null;
        do
        {
            var page = await query.Read(scope, new QueryRequest(filters ?? new Dictionary<string, string>(StringComparer.Ordinal), after, QueryDefinition.MaxLimit), cancellationToken).ConfigureAwait(false);
            rows.AddRange(page.Rows.Cast<T>());
            after = page.Next;
        }
        while (after is not null);

        return rows;
    }

    /// <summary>The main-ledger lines of an account in the company's journal, posted on or before Today.</summary>
    private static IEnumerable<JournalLine> AccountLines(Facts f, string account) =>
        f.Journal.Where(p => p.Entry.PostingDate <= f.Run.Today).SelectMany(p => p.Entry.Lines).Where(l => l.Ledger is null && l.Account == account);

    private static string Money(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>
    /// V11 (DD80): the inventory account equals the value of <c>stock.position</c>, in total and per item and location (the
    /// account's lines by stock reference), with no unreferenced balance; nothing is cost-pending; the open FIFO layers of
    /// every FIFO item and location hold its position's value.
    /// </summary>
    private static async Task<List<string>> V11(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var allPositions = await ReadAllAsync<StockPositionRow>(f, InventoryReadNames.Position, cancellationToken).ConfigureAwait(false);

        // D2: every item on 1500. D3 also 1530, the made items' (PRODUCTS) inventory account: each account against the
        // positions of its product group's items.
        var groups = f.Audit.Where(a => a.Command is CreateItem).Select(a => (CreateItem)a.Command).ToDictionary(i => i.No, i => i.ProductGroup, StringComparer.Ordinal);
        (string Account, Func<string, bool> Holds)[] accounts = DemoAccess.Makes(f.Run)
            ?
            [
                (EstonianAccounts.Inventory, item => groups.GetValueOrDefault(item) != EstonianPostingGroups.Products),
                (EstonianAccounts.FinishedGoods, item => groups.GetValueOrDefault(item) == EstonianPostingGroups.Products),
            ]
            : [(EstonianAccounts.Inventory, _ => true)];
        foreach (var (inventory, holds) in accounts)
        {
            var positions = allPositions.Where(p => holds(p.ItemNo)).ToArray();
            var lines = AccountLines(f, inventory).ToArray();
            var balance = lines.Sum(l => l.Amount.Amount);
            var value = positions.Sum(p => p.Value);
            if (balance != value)
            {
                findings.Add($"{inventory} is {Money(balance)}, stock.position's value {Money(value)}.");
            }

            var unreferenced = lines.Where(l => l.Stock is null).Sum(l => l.Amount.Amount);
            if (unreferenced != 0m)
            {
                findings.Add($"{inventory} has an unreferenced balance of {Money(unreferenced)}.");
            }

            var byStock = lines.Where(l => l.Stock is not null).GroupBy(l => (l.Stock!.Item, l.Stock.Location)).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount));
            var byPosition = positions.GroupBy(p => (p.ItemNo, p.LocationCode)).ToDictionary(g => g.Key, g => g.Sum(p => p.Value));
            foreach (var key in byStock.Keys.Union(byPosition.Keys).Order())
            {
                var account = byStock.GetValueOrDefault(key);
                var position = byPosition.GetValueOrDefault(key);
                if (account != position)
                {
                    findings.Add($"{key.Item1}/{key.Item2}: {inventory} is {Money(account)}, its position's value {Money(position)}.");
                }
            }
        }

        findings.AddRange(allPositions.Where(p => p.CostPending).Select(p => $"{p.ItemNo}/{p.LocationCode} is cost-pending."));
        var pending = await ReadAllAsync<CostPendingRow>(f, InventoryReadNames.CostPending, cancellationToken).ConfigureAwait(false);
        findings.AddRange(pending.Select(p => $"cost.pending lists {p.ItemNo}/{p.LocationCode} from version {p.Version}."));

        var fifo = f.Audit.Where(a => a.Command is CreateItem { CostingMethod: CostingMethod.Fifo }).Select(a => ((CreateItem)a.Command).No).ToHashSet(StringComparer.Ordinal);
        foreach (var position in allPositions.Where(p => fifo.Contains(p.ItemNo)).OrderBy(p => p.ItemNo, StringComparer.Ordinal).ThenBy(p => p.LocationCode, StringComparer.Ordinal))
        {
            var filters = new Dictionary<string, string>(StringComparer.Ordinal) { ["itemNo"] = position.ItemNo, ["locationCode"] = position.LocationCode };
            var layers = await ReadAllAsync<CostLayerRow>(f, InventoryReadNames.CostLayers, cancellationToken, filters).ConfigureAwait(false);
            var left = layers.Sum(l => l.ValueLeft);
            if (left != position.Value)
            {
                findings.Add($"{position.ItemNo}/{position.LocationCode}: the open FIFO layers hold {Money(left)}, the position {Money(position.Value)}.");
            }
        }

        return findings;
    }

    /// <summary>
    /// V12 (DD81) and V13 (DD82): goods received not invoiced is minus the value of <c>purchase.received-not-invoiced</c>,
    /// shipped not invoiced the value of <c>sales.shipped-not-invoiced</c>, in total and per vendor (customer) by the
    /// lines' party; Today only.
    /// </summary>
    private static async Task<List<string>> NotInvoiced(Facts f, bool received, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        string account;
        Dictionary<string, decimal> expected;
        if (received)
        {
            account = EstonianAccounts.GoodsReceivedNotInvoiced;
            var rows = await ReadAllAsync<ReceivedNotInvoicedRow>(f, OrderReadNames.ReceivedNotInvoiced, cancellationToken).ConfigureAwait(false);
            expected = rows.GroupBy(r => r.VendorId.ToString("D")).ToDictionary(g => g.Key, g => -g.Sum(r => r.Value), StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            account = EstonianAccounts.ShippedNotInvoiced;
            var rows = await ReadAllAsync<ShippedNotInvoicedRow>(f, OrderReadNames.ShippedNotInvoiced, cancellationToken).ConfigureAwait(false);
            expected = rows.GroupBy(r => r.CustomerId.ToString("D")).ToDictionary(g => g.Key, g => g.Sum(r => r.Value), StringComparer.OrdinalIgnoreCase);
        }

        var lines = AccountLines(f, account).ToArray();
        var balance = lines.Sum(l => l.Amount.Amount);
        var total = expected.Values.Sum();
        if (balance != total)
        {
            findings.Add($"{account} is {Money(balance)}, the list's value {Money(total)}.");
        }

        var actual = lines.GroupBy(l => l.Party?.Id ?? "(no party)").ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount), StringComparer.OrdinalIgnoreCase);
        foreach (var party in actual.Keys.Union(expected.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var a = actual.GetValueOrDefault(party);
            var e = expected.GetValueOrDefault(party);
            if (a != e)
            {
                findings.Add($"{account} for {party} is {Money(a)}, the list's value {Money(e)}.");
            }
        }

        return findings;
    }

    /// <summary>
    /// V14 (DD83): simulating <c>cost.adjust</c> as <c>inventory.costing</c> for every item and location with movements, up
    /// to its newest movement (no <c>toVersion</c>: costing at the newest refuses a stated one as already passed), is refused
    /// <c>cost.up-to-date</c>.
    /// </summary>
    /// <remarks>
    /// This is the second costing pass of 7 on every target, <c>verify</c> on its own included: a pass decides per item and
    /// location exactly what this simulation decides (the worker's batch is one <c>cost.adjust</c> up to the newest
    /// movement), and the simulation commits nothing whatever it finds. Running the workers themselves on a standalone
    /// <c>verify</c> would write to the target whenever costing was behind, and <c>verify</c> never writes.
    /// </remarks>
    private static async Task<List<string>> V14(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var newest = f.Log.Select(e => e.Event).OfType<StockMovementPosted>()
            .GroupBy(m => (m.ItemNo, m.LocationCode))
            .Select(g => (g.Key.ItemNo, g.Key.LocationCode, Version: g.Max(m => m.Version)))
            .OrderBy(k => k.ItemNo, StringComparer.Ordinal).ThenBy(k => k.LocationCode, StringComparer.Ordinal)
            .ToArray();
        var context = new CommandContext(f.Run.Tenant, f.Run.Company, CostingWorker.Actor);
        using var at = f.Target.Clock.Set(DemoRun.Tallinn(f.Run.Today, 18));
        foreach (var (item, location, version) in newest)
        {
            var simulated = await f.Target.Kernel.SimulateAsync(context, new AdjustCost(Guid.Empty, item, location), cancellationToken).ConfigureAwait(false);
            if (simulated.Succeeded || !simulated.Errors.Any(e => e.Code == InventoryErrors.CostUpToDate))
            {
                var outcome = simulated.Succeeded ? "would commit" : string.Join("; ", simulated.Errors.Select(e => e.Code));
                findings.Add($"{item}/{location}: cost.adjust to version {version} is not up to date ({outcome}).");
            }
        }

        return findings;
    }

    /// <summary>
    /// V15 (DD84): command by command in log order, the running quantity per item, location, bin and lot never drops below
    /// 0 and every serial is on hand at most once (a command's lines and events are netted first, so a bin move or transfer
    /// of a serial is not counted twice whatever the order of its lines or events); the engine's quantity model equals
    /// <c>stock.on-hand</c> row for row, serials included. After <c>generate</c> the model is the engine's live one; a
    /// standalone <c>verify</c> rebuilds it from the stock movements of the engine's own plans (the commands with a demo
    /// source).
    /// </summary>
    private static async Task<List<string>> V15(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var running = new Dictionary<StockKey, decimal>();
        var serials = new Dictionary<(string Item, string Serial), int>();
        var moves = f.Log.Where(e => e.Event is StockMovementPosted).OrderBy(e => e.Position).ToArray();
        for (var i = 0; i < moves.Length;)
        {
            // One command's movements: netted before they are checked.
            var command = moves[i].CommandId;
            var quantities = new Dictionary<StockKey, decimal>();
            var units = new Dictionary<(string Item, string Serial), int>();
            var documents = new List<string>();
            for (; i < moves.Length && moves[i].CommandId == command; i++)
            {
                var moved = (StockMovementPosted)moves[i].Event;
                documents.Add(moved.DocumentNo);
                foreach (var line in moved.Lines)
                {
                    var key = new StockKey(moved.ItemNo, moved.LocationCode, line.Bin, line.Lot);
                    quantities[key] = quantities.GetValueOrDefault(key) + line.Quantity;
                    foreach (var serial in line.Serials ?? [])
                    {
                        units[(moved.ItemNo, serial)] = units.GetValueOrDefault((moved.ItemNo, serial)) + Math.Sign(line.Quantity);
                    }
                }
            }

            var after = string.Join(", ", documents.Distinct(StringComparer.Ordinal));
            foreach (var (key, change) in quantities.OrderBy(q => q.Key.Item, StringComparer.Ordinal).ThenBy(q => q.Key.Location, StringComparer.Ordinal)
                .ThenBy(q => q.Key.Bin, StringComparer.Ordinal).ThenBy(q => q.Key.Lot, StringComparer.Ordinal))
            {
                var now = running[key] = running.GetValueOrDefault(key) + change;
                if (now < 0m)
                {
                    findings.Add($"{key.Item}/{key.Location}/{key.Bin}/{key.Lot} drops to {now} after {after}.");
                }
            }

            foreach (var (unit, change) in units.OrderBy(u => u.Key.Item, StringComparer.Ordinal).ThenBy(u => u.Key.Serial, StringComparer.Ordinal))
            {
                var count = serials[unit] = serials.GetValueOrDefault(unit) + change;
                if (count is > 1 or < 0)
                {
                    findings.Add($"Serial {unit.Serial} of {unit.Item} is on hand {count} times after {after}.");
                }
            }
        }

        var model = f.Model;
        if (model is null)
        {
            var demo = f.Audit
                .Where(a => a.Provenance.Sources.Any(s => s.Kind == "demo" && s.Id.StartsWith(f.Run.Scenario + "/", StringComparison.Ordinal)))
                .Select(a => a.CommandId)
                .ToHashSet();
            model = new StockModel();
            model.Take(f.Log.Where(e => demo.Contains(e.CommandId)).OrderBy(e => e.Position).Select(e => e.Event));
        }

        var rows = await ReadAllAsync<StockOnHandRow>(f, InventoryReadNames.OnHand, cancellationToken).ConfigureAwait(false);
        var onHand = rows.GroupBy(r => new StockKey(r.ItemNo, r.LocationCode, r.Bin, r.Lot))
            .ToDictionary(g => g.Key, g => (Quantity: g.Sum(r => r.Quantity), Serials: g.Select(r => r.Serial).OfType<string>().Order(StringComparer.Ordinal).ToArray()));
        var expected = model.Rows.ToDictionary(r => r.Key, r => r.Value);
        foreach (var key in onHand.Where(r => r.Value.Quantity != 0m).Select(r => r.Key).Union(expected.Keys)
            .OrderBy(k => k.Item, StringComparer.Ordinal).ThenBy(k => k.Location, StringComparer.Ordinal)
            .ThenBy(k => k.Bin, StringComparer.Ordinal).ThenBy(k => k.Lot, StringComparer.Ordinal))
        {
            var read = onHand.TryGetValue(key, out var r) ? r : (Quantity: 0m, Serials: []);
            var mine = expected.GetValueOrDefault(key);
            if (read.Quantity != mine)
            {
                findings.Add($"{key.Item}/{key.Location}/{key.Bin}/{key.Lot}: stock.on-hand has {read.Quantity}, the engine's model {mine}.");
            }
            else if (!read.Serials.SequenceEqual(model.SerialsOf(key), StringComparer.Ordinal))
            {
                findings.Add($"{key.Item}/{key.Location}/{key.Bin}/{key.Lot}: stock.on-hand's serials differ from the engine's model.");
            }
        }

        return findings;
    }
}
