using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Orders;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>
/// The test data of docs/specs/sales-assistant.md ("Test data"): company A (EUR, Europe/Tallinn, fiscal years 2025 to
/// 2027 open) with CRM, Orders and Payments; salespersons Anna and Mart (<c>crm.write</c>), sales manager Juhan
/// (<c>crm.write</c>, <c>crm.manage</c>), administrator Eva (<c>setup.admin</c>, <c>crm.manage</c>); customers Kask OÜ
/// (K), Tamm AS (T), Lepp OÜ (L), Saar OÜ (S); company contact Kask linked to K with person Mari Kask in it, company
/// contact Tamm linked to T, company contact Uus Ehitus linked to no customer. Sales accounts K and T owned by Anna, S by
/// Mart, L none. Settings: the built-in defaults with <c>enabled</c> true. The quote series is at SQ-11, so the next
/// quote issued is SQ-12. Every given runs through commands (design rule 1); invoices of the history are due far ahead
/// so they never trigger the overdue suppressor unless a scenario says so.
/// </summary>
public static class SaKit
{
    public static readonly TenantId Tenant = TestContexts.Default.Tenant;
    public static readonly CompanyId Company = TestContexts.Default.Company;
    public const string Zone = "Europe/Tallinn";

    public const string Anna = "p-anna";
    public const string Mart = "p-mart";
    public const string Juhan = "p-juhan";
    public const string Eva = "p-eva";
    public const string Nobody = "p-nobody";

    public const string CrmWrite = "crm.write";
    public const string CrmManage = "crm.manage";
    public const string SetupAdmin = "setup.admin";
    public const string BuiltIn = "built-in";

    public static readonly Guid K = new("00000000-0000-4000-8000-00000000c0a1");
    public static readonly Guid T = new("00000000-0000-4000-8000-00000000c0a2");
    public static readonly Guid L = new("00000000-0000-4000-8000-00000000c0a3");
    public static readonly Guid S = new("00000000-0000-4000-8000-00000000c0a4");
    public const string KName = "Kask OÜ";
    public const string TName = "Tamm AS";
    public const string LName = "Lepp OÜ";
    public const string SName = "Saar OÜ";

    public static readonly Guid KaskContact = new("00000000-0000-4000-8000-0000000000b1");
    public static readonly Guid MariKask = new("00000000-0000-4000-8000-0000000000b2");
    public static readonly Guid TammContact = new("00000000-0000-4000-8000-0000000000b3");
    public static readonly Guid UusEhitus = new("00000000-0000-4000-8000-0000000000b4");

    public static readonly Guid Sq12 = new("00000000-0000-4000-8000-0000000000e1");
    public static readonly Guid Sq13 = new("00000000-0000-4000-8000-0000000000e2");
    public static readonly Guid O1 = new("00000000-0000-4000-8000-0000000000d1");
    public static readonly Guid O2 = new("00000000-0000-4000-8000-0000000000d2");
    public const string O1Name = "Warehouse fit-out";
    public const string O2Name = "Office move";

    public const string Widget = "WIDGET";
    public const string Main = "MAIN";
    public const string Services = EstonianPostingGroups.Services;
    public const string Goods = EstonianPostingGroups.Goods;

    /// <summary>Due date of every history invoice unless a scenario gives one: far ahead, so nothing is overdue.</summary>
    public static readonly DateOnly FarDue = new(2028, 12, 31);

    public static CommandContext Person(string id, params string[] scopes) =>
        TestContexts.Default with { Actor = new Actor(id, ActorKind.Person), Scopes = scopes, Provenance = new Provenance("test") };

    public static readonly CommandContext AnnaCtx = Person(Anna, CrmWrite);
    public static readonly CommandContext MartCtx = Person(Mart, CrmWrite);
    public static readonly CommandContext JuhanCtx = Person(Juhan, CrmWrite, CrmManage);
    public static readonly CommandContext EvaCtx = Person(Eva, SetupAdmin, CrmManage);

    /// <summary>An agent acting for <paramref name="person"/>, with the scopes given.</summary>
    public static CommandContext AgentFor(string person, params string[] scopes) =>
        Person(person, scopes) with { Actor = new Actor("agent-1", ActorKind.Agent), OnBehalfOf = new Actor(person, ActorKind.Person) };

    /// <summary>A plugin running a command.</summary>
    public static CommandContext Plugin(params string[] scopes) => Person("acme.plugin", scopes) with { Actor = new Actor("acme.plugin", ActorKind.Plugin) };

    public static Guid Id() => Guid.NewGuid();

    public static DateOnly Day(int year, int month, int day) => new(year, month, day);

    public static DateOnly Dec(int day) => new(2026, 12, day);

    public static DateOnly Nov(int day) => new(2026, 11, day);

    public static DateOnly Oct(int day) => new(2026, 10, day);

    public static DateTimeOffset Utc(DateOnly day, int hour, int minute = 0) => new(day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.Zero);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string Json(object? value) => KernelJson.Canonical(value);

    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The contract name of an enum value (kebab case, as the JSON has it), e.g. <c>quote-follow-up</c>.</summary>
    public static string Name<TEnum>(TEnum value)
        where TEnum : struct, Enum => KernelJson.Serialize(value).Trim('"');

    /// <summary>The built-in defaults of spec "Settings", written out (not read from the module), with <paramref name="enabled"/>.</summary>
    public static FollowUpSettings Defaults(bool enabled = true) => new(
        Enabled: enabled,
        RecordSource: BuiltIn,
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

    // --- streams and ids of the spec's "Records and streams" and "Key" -------------------------------------------------

    private static string C => Company.Value.ToString("D");

    public static StreamId AccountStream(Guid customer) => StreamId.For("sales-assistant.account", $"{C}:{customer:D}");

    public static StreamId SettingsStream() => StreamId.For("sales-assistant.settings", C);

    public static StreamId RunStream() => StreamId.For("sales-assistant.run", C);

    public static StreamId FollowUpStream(Guid followUpId) => StreamId.For("sales-assistant.follow-up", $"{C}:{followUpId:D}");

    public static StreamId KeyStream(Guid keyId) => StreamId.For("sales-assistant.key", $"{C}:{keyId:D}");

    public static StreamId FeedbackStream(Guid targetId, FollowUpKind kind) => StreamId.For("sales-assistant.feedback", $"{C}:{targetId:D}:{Name(kind)}");

    public static StreamId OpenStream(char bucket) => StreamId.For("sales-assistant.open", $"{C}:{bucket}");

    /// <summary>The bucket of a key: the first hex digit of its <c>D</c> form.</summary>
    public static char Bucket(Guid keyId) => keyId.ToString("D")[0];

    /// <summary><c>keyId = DerivedIds.For(tenant, "follow-up-key", company, target kind, target id, kind, subject)</c>.</summary>
    public static Guid KeyId(TargetKind targetKind, Guid target, FollowUpKind kind, string subject = "") =>
        DerivedIds.For(Tenant, "follow-up-key", C, Name(targetKind), target.ToString("D"), Name(kind), subject);

    public static Guid KeyId(Guid customer, FollowUpKind kind, Guid subject) => KeyId(TargetKind.Customer, customer, kind, subject.ToString("D"));

    public static Guid KeyId(Guid customer, FollowUpKind kind) => KeyId(TargetKind.Customer, customer, kind);

    /// <summary><c>DerivedIds.For(tenant, "follow-up", company, keyId, episode)</c>.</summary>
    public static Guid FollowUpId(Guid keyId, int episode) =>
        DerivedIds.For(Tenant, "follow-up", C, keyId.ToString("D"), episode.ToString(CultureInfo.InvariantCulture));

    // --- result helpers ------------------------------------------------------------------------------------------------

    /// <summary>The one error with this code (and field, when given); fails when the plan committed.</summary>
    public static TypedError Refused(ExecutionResult result, string code, string? field = null)
    {
        Assert.False(result.Committed, $"Expected refusal {code}, but the plan committed.");
        var errors = result.Errors;
        Assert.True(errors.Any(e => e.Code == code && (field is null || e.Field == field)), $"Expected {code} ({field}), got {Json(errors.Select(e => new { e.Code, e.Field, e.Rule }))}");
        return errors.First(e => e.Code == code && (field is null || e.Field == field));
    }

    public static T[] EventsOf<T>(ExecutionResult result) => [.. result.Events.Select(e => e.Event).OfType<T>()];

    public static T[] Log<T>(InMemoryKernel kernel) => [.. kernel.Log.Select(e => e.Event).OfType<T>()];

    public static StoredRecordVersion[] Versions(InMemoryKernel kernel, StreamId record) =>
        [.. kernel.RecordVersions.Where(v => v.Record == record).OrderBy(v => v.Version)];

    /// <summary>A signal as one comparable line: target, kind, subject, owner, score and facts (canonical JSON).</summary>
    public static string Line(FollowUpSignal s) =>
        $"{Name(s.Target.Kind)}:{s.Target.Id:D} {Name(s.Kind)} {s.SubjectId?.ToString("D") ?? s.SubjectKey ?? "-"} owner={s.OwnerId ?? "-"} score={s.Score} {Json(s.Facts)}";
}

/// <summary>A clock the test moves by hand: it gives commit times (<c>RecordedEvent.CommittedAt</c>) and the kernel's date.</summary>
/// <param name="start">The first instant.</param>
public sealed class SaClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>
/// The <c>company.member</c> provider of the test data over a member list the test can change (SA5: Mart leaves).
/// Chained, so anyone not listed falls through to the previous answer (not a member).
/// </summary>
public sealed class TestMembers : IModule, IHostModule
{
    public HashSet<string> Active { get; } = new(StringComparer.Ordinal) { SaKit.Anna, SaKit.Mart, SaKit.Juhan, SaKit.Eva, TestContexts.Default.Actor.Id };

    public string Name => "test-members";

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Provide(KernelSlots.CompanyMember, new Provider(this));
    }

    private sealed class Provider(TestMembers members) : IChainedProvider<CompanyMemberRequest, CompanyMembership?>
    {
        public CompanyMembership? Provide(CompanyMemberRequest request, CompanyMembership? previous, IReadContext reads) =>
            members.Active.Contains(request.PersonId) ? new CompanyMembership(request.PersonId, MembershipStatus.Active) : previous;
    }
}

/// <summary>
/// Rule providers of <c>follow-up.signals</c> for SA35 and SA35a, installed in process (design rule 6: a partner's
/// WebAssembly provider uses the same hook). Each starts from the built-in answer (<c>previous</c>).
/// </summary>
public sealed class ToyFollowUpRules : IModule
{
    public const string Score80 = "acme.score";
    public const string Score1500 = "acme.score-1500";
    public const string OtherTarget = "acme.other-target";
    public const string WrongQuoteNo = "acme.wrong-quote-no";

    public string Name => "toy.follow-up-rules";

    private static RuleProviderDefinition Def(string name) => new(name, ModuleTexts.Of(name, name), ModuleTexts.Of(name + ".", name + "."));

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Rule(FollowUpSlots.Signals, Def(Score80), new Provider((_, p) => p with { Signals = [.. p.Signals.Select(s => s with { Score = 80 })] }))
            .Rule(FollowUpSlots.Signals, Def(Score1500), new Provider((_, p) => p with { Signals = [.. p.Signals.Select(s => s with { Score = 1500 })] }))
            .Rule(FollowUpSlots.Signals, Def(OtherTarget), new Provider((_, p) => p with { Signals = [.. p.Signals.Select(s => s with { Target = new FollowUpTarget(TargetKind.Customer, SaKit.T) })] }))
            .Rule(FollowUpSlots.Signals, Def(WrongQuoteNo), new Provider((_, p) => p with
            {
                Signals = [.. p.Signals.Select(s => s.Facts.QuoteNo is null ? s : s with { Facts = s.Facts with { QuoteNo = "SQ-99" } })],
            }));
    }

    private sealed class Provider(Func<FollowUpSignalsRequest, FollowUpSignalsResult, FollowUpSignalsResult> answer) : IChainedProvider<FollowUpSignalsRequest, FollowUpSignalsResult>
    {
        public FollowUpSignalsResult Provide(FollowUpSignalsRequest request, FollowUpSignalsResult previous, IReadContext reads) => answer(request, previous);
    }
}

/// <summary>
/// A kernel with the test data, its clock and its member list. Commands run through <see cref="Run"/> (must commit) or
/// <see cref="Try"/> (simulated first; the simulation must agree with the execution and write nothing, design rule 3).
/// </summary>
public sealed class SaWorld
{
    private SaWorld(InMemoryKernel kernel, SaClock clock, TestMembers members)
    {
        Kernel = kernel;
        Clock = clock;
        Members = members;
    }

    public InMemoryKernel Kernel { get; }

    public SaClock Clock { get; }

    public TestMembers Members { get; }

    /// <summary>The kernel's UTC date: what <c>[ClockDate] On</c> becomes.</summary>
    public DateOnly Today => DateOnly.FromDateTime(Clock.Now.UtcDateTime);

    /// <summary>The modules, in hook order.</summary>
    public static IModule[] Modules(TestMembers members, params IModule[] extra) =>
    [
        new FinanceModule(), new LedgerModule(), new PaymentsModule(), new PurchasePaymentsModule(), new PurchasingModule(), new SalesModule(),
        new InventoryModule(), new OrdersModule(), new CrmModule(), new SalesAssistantModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
        members, .. extra,
    ];

    /// <summary>The books of company A: company, pack, fiscal years, the item and location orders need, the customers and contacts.</summary>
    public static Command[] Books() =>
    [
        new CreateCompany(SaKit.Id(), SaKit.Company.Value, "Firma A OÜ", "12345678", "EUR", "EE", SaKit.Day(2025, 1, 1), TimeZone: SaKit.Zone),
        new ApplyCountryPack(SaKit.Id(), EstonianLocalizationModule.PackCode),
        new OpenFiscalYear(SaKit.Id(), SaKit.Day(2026, 1, 1)),
        new OpenFiscalYear(SaKit.Id(), SaKit.Day(2027, 1, 1)),
        new CreateAccount(SaKit.Id(), "4010", "Müüdud kaupade kulu", AccountCategory.Expense),
        new CreateAccount(SaKit.Id(), "4020", "Hinnavahed", AccountCategory.Expense),
        new SetOrderPostingSetup(SaKit.Id(), SaKit.Goods, "2110", "1510", "4010", "4020"),
        new CreateItem(SaKit.Id(), SaKit.Widget, "Widget", "PCS", SaKit.Goods),
        new CreateLocation(SaKit.Id(), SaKit.Main, "Main warehouse"),
        Customer(SaKit.K, SaKit.KName, "10000011"),
        Customer(SaKit.T, SaKit.TName, "10000012"),
        Customer(SaKit.L, SaKit.LName, "10000013"),
        Customer(SaKit.S, SaKit.SName, "10000014"),
        new CreateContact(SaKit.Id(), SaKit.KaskContact, ContactKind.Company, "Kask"),
        new LinkContactParty(SaKit.Id(), SaKit.KaskContact, CrmPartyKinds.Customer, SaKit.K),
        new CreateContact(SaKit.Id(), SaKit.MariKask, ContactKind.Person, "Mari Kask", SaKit.KaskContact),
        new CreateContact(SaKit.Id(), SaKit.TammContact, ContactKind.Company, "Tamm"),
        new LinkContactParty(SaKit.Id(), SaKit.TammContact, CrmPartyKinds.Customer, SaKit.T),
        new CreateContact(SaKit.Id(), SaKit.UusEhitus, ContactKind.Company, "Uus Ehitus"),
    ];

    public static CreateCustomer Customer(Guid id, string name, string registration) =>
        new(SaKit.Id(), id, name, EstonianPostingGroups.Domestic, 14, registration, VatTreatment: PartyVatTreatment.Domestic);

    /// <summary>
    /// A world with the books, then (unless left out) the sales accounts K, T → Anna and S → Mart set by Juhan, and the
    /// settings (defaults, enabled as given) saved by Eva. The clock stands at 13 Dec 2026 06:00 UTC.
    /// </summary>
    public static SaWorld Create(bool accounts = true, bool? enabled = true, IModule[]? extra = null, DateTimeOffset? start = null)
    {
        var members = new TestMembers();
        var clock = new SaClock(start ?? SaKit.Utc(SaKit.Dec(13), 6));
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules(members, extra ?? [])), clock);
        var world = new SaWorld(kernel, clock, members);
        foreach (var command in Books())
        {
            world.Run(command);
        }

        kernel.DefineNumberSeries(new NumberSeriesDefinition(CrmNumberSeries.Quote, "SQ-", 0), 11, SaKit.Company);
        if (accounts)
        {
            world.Run(new SetSalesAccount(SaKit.Id(), SaKit.K, SaKit.Anna), SaKit.JuhanCtx);
            world.Run(new SetSalesAccount(SaKit.Id(), SaKit.T, SaKit.Anna), SaKit.JuhanCtx);
            world.Run(new SetSalesAccount(SaKit.Id(), SaKit.S, SaKit.Mart), SaKit.JuhanCtx);
        }

        if (enabled is { } on)
        {
            world.Run(new SetFollowUpSettings(SaKit.Id(), SaKit.Defaults(on)), SaKit.EvaCtx);
        }

        return world;
    }

    /// <summary>Sets the clock to <paramref name="day"/> at <paramref name="hour"/>:00 UTC.</summary>
    public SaWorld At(DateOnly day, int hour = 6)
    {
        Clock.Now = SaKit.Utc(day, hour);
        return this;
    }

    /// <summary>Executes one command as its own plan; fails unless it commits.</summary>
    public ExecutionResult Run(Command command, CommandContext? context = null)
    {
        var result = Kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {SaKit.Json(result.Errors.Select(e => new { e.Code, e.Field, e.Message }))}");
        return result;
    }

    /// <summary>Simulates, then executes one plan; the two must agree and the simulation must write nothing.</summary>
    public ExecutionResult Try(CommandContext context, params Command[] commands)
    {
        var before = Snapshot();
        var simulated = Kernel.Simulate(context, CommandPlan.Of(commands));
        Assert.Equal(before, Snapshot());
        var executed = Kernel.Execute(context, CommandPlan.Of(commands));
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    /// <summary><see cref="Try(CommandContext, Command[])"/> in the default context.</summary>
    public ExecutionResult Try(Command command) => Try(TestContexts.Default, command);

    private string Snapshot() => SaKit.Json(new { log = Kernel.Log.Count, records = Kernel.RecordVersions.Count, numbers = Kernel.NumberSeries().OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key}#{n.Value}").ToArray() });

    private static string Describe(ExecutionResult result) =>
        SaKit.Json(result.Steps.Select(s => new { s.Command, s.Events, s.Numbers, Errors = s.Errors.Select(e => new { e.Code, e.Field, e.Rule }), s.Records }).ToArray());

    /// <summary>The state of a stream or record, or null.</summary>
    public TState? State<TState>(StreamId stream)
        where TState : class => Kernel.State<TState>(stream);

    // --- givens of the scenarios ---------------------------------------------------------------------------------------

    public static SalesLine Line(decimal net, string group = SaKit.Services) => new("Work", 1m, net, group, EstonianTaxCategories.Standard);

    /// <summary>Creates and issues a quote to <paramref name="customer"/>; returns its number.</summary>
    public string Quote(Guid quoteId, Guid customer, DateOnly quoteDate, DateOnly validUntil, Guid? contact = null, Guid? opportunity = null)
    {
        Run(new CreateSalesQuote(SaKit.Id(), quoteId, customer, quoteDate, validUntil, [Line(1000m)], ContactId: contact, OpportunityId: opportunity));
        return Run(new IssueSalesQuote(SaKit.Id(), quoteId)).Numbers.Single().Value;
    }

    /// <summary>SA14's quote: SQ-12 to K, quote date 1 Dec 2026, issued, valid until 31 Dec.</summary>
    public string Sq12() => Quote(SaKit.Sq12, SaKit.K, SaKit.Dec(1), SaKit.Dec(31), SaKit.KaskContact);

    /// <summary>SA17's quote: SQ-13 to K, quote date 10 Dec, issued, valid until 15 Dec.</summary>
    public string Sq13() => Quote(SaKit.Sq13, SaKit.K, SaKit.Dec(10), SaKit.Dec(15), SaKit.KaskContact);

    /// <summary>Creates an opportunity committed at <paramref name="createdAt"/> (the clock is put back afterwards).</summary>
    public void Opportunity(Guid id, string name, Guid contact, string owner, DateOnly expectedClose, DateTimeOffset createdAt)
    {
        var now = Clock.Now;
        Clock.Now = createdAt;
        Run(new CreateOpportunity(SaKit.Id(), id, name, contact, 5000m, expectedClose, OwnerId: owner));
        Clock.Now = now;
    }

    /// <summary>SA18's O1 "Warehouse fit-out" on contact Kask, owner Mart, created 10 Dec, expected close 1 Dec.</summary>
    public void O1() => Opportunity(SaKit.O1, SaKit.O1Name, SaKit.KaskContact, SaKit.Mart, SaKit.Dec(1), SaKit.Utc(SaKit.Dec(10), 9));

    /// <summary>SA19's O2 on the prospect Uus Ehitus, owner Mart, committed 20 Nov 10:00 UTC, expected close 31 Jan 2027.</summary>
    public void O2() => Opportunity(SaKit.O2, SaKit.O2Name, SaKit.UusEhitus, SaKit.Mart, SaKit.Day(2027, 1, 31), SaKit.Utc(SaKit.Nov(20), 10));

    /// <summary>A sales order of <paramref name="customer"/> dated <paramref name="date"/>; returns its number.</summary>
    public string Order(Guid customer, DateOnly date) =>
        Run(new CreateSalesOrder(SaKit.Id(), customer, date, SaKit.Main, [new SalesOrderLineInput(SaKit.Widget, 1m, 10m)])).Numbers.Single().Value;

    /// <summary>SA21's orders of T: 8, 17, 26 Oct, 4, 13 and 19 Nov 2026.</summary>
    public string[] TOrders() => [.. new[] { SaKit.Oct(8), SaKit.Oct(17), SaKit.Oct(26), SaKit.Nov(4), SaKit.Nov(13), SaKit.Nov(19) }.Select(d => Order(SaKit.T, d))];

    /// <summary>A posted invoice of one line of <paramref name="net"/> (24 % VAT); returns its number.</summary>
    public string Invoice(Guid customer, DateOnly postingDate, decimal net, string group = SaKit.Services, DateOnly? due = null) =>
        Run(new PostSalesInvoice(SaKit.Id(), customer, postingDate, [Line(net, group)], DueDate: due ?? SaKit.FarDue)).Numbers.First(n => n.Series == "SI").Value;

    /// <summary>Logs an interaction (as <paramref name="context"/>, the default person otherwise); returns its id.</summary>
    public Guid Interaction(InteractionKind kind, DateTimeOffset at, Guid? contact = null, Guid? opportunity = null, CommandContext? context = null, string subject = "Call")
    {
        var id = SaKit.Id();
        Run(new LogInteraction(SaKit.Id(), id, kind, subject, at, contact, opportunity), context);
        return id;
    }

    /// <summary>SA43's givens: SQ-12 (SA14) and T's orders (SA21).</summary>
    public SaWorld Sa43Givens()
    {
        Sq12();
        TOrders();
        return this;
    }

    // --- reads ---------------------------------------------------------------------------------------------------------

    /// <summary>A read scope of company A on <paramref name="today"/>, its decision rules over the kernel.</summary>
    public ReadScope Scope(DateOnly today, string? reader = null, CommandContext? context = null, IReadModelStore? readModels = null) =>
        new(SaKit.Tenant, SaKit.Company, Kernel, readModels ?? Kernel, Kernel.Explainer())
        {
            Today = today,
            TimeZone = SaKit.Zone,
            Reader = reader is null ? null : new Actor(reader, ActorKind.Person),
            Committed = Kernel,
            Rules = ReadSideRules.For(Kernel.Catalog, Kernel, context ?? SaKit.JuhanCtx),
        };

    /// <summary>The reader <paramref name="person"/>, permitted <c>follow-up.manage-all</c> or not.</summary>
    public static FollowUpReader Reader(string? person, bool manageAll, string language = "en") =>
        new(person, op => manageAll || !string.Equals(op, SalesAssistantReadNames.ManageAll, StringComparison.Ordinal), language);

    public IReadOnlyList<FollowUpListRow> List(string person, bool manageAll, DateOnly today, IReadOnlyDictionary<string, string>? filters = null, string language = "en") =>
        FollowUpReads.ListAsync(Scope(today, person), Reader(person, manageAll, language), filters, SaKit.Ct).GetAwaiter().GetResult();

    public FollowUpPreviewResult Preview(DateOnly asOf, string? person = SaKit.Juhan, bool manageAll = true, FollowUpSettings? settings = null, DateOnly? today = null) =>
        FollowUpReads.PreviewAsync(Scope(today ?? asOf, person), Reader(person, manageAll), new FollowUpPreviewRequest(asOf, settings), SaKit.Ct).GetAwaiter().GetResult();

    /// <summary>The signals the preview gives for <paramref name="asOf"/> (as Juhan, every salesperson's), as lines.</summary>
    public string[] SignalLines(DateOnly asOf, FollowUpSettings? settings = null) => [.. Preview(asOf, settings: settings).Signals.Select(s => SaKit.Line(s.Signal))];

    /// <summary>The signals of one target and kind in the preview of <paramref name="asOf"/>.</summary>
    public FollowUpSignal[] Signals(DateOnly asOf, Guid target, FollowUpKind kind, FollowUpSettings? settings = null) =>
        [.. Preview(asOf, settings: settings).Signals.Select(s => s.Signal).Where(s => s.Target.Id == target && s.Kind == kind)];

    /// <summary>The scheduled input's command for <paramref name="day"/> (as Juhan's schedule), with a fresh command id.</summary>
    public ScheduledInputResult Prepare(DateOnly day, CommandContext? context = null, IReadModelStore? readModels = null)
    {
        var step = new RecordFollowUps(SaKit.Id(), day, [], SaKit.BuiltIn);
        var input = new FollowUpRecordInput(_ => Scope(day, context: context, readModels: readModels));
        return input.PrepareAsync(new ScheduledInputRequest(context ?? SaKit.JuhanCtx, "follow-ups", 0, SaKit.Utc(day, 3), day, step, Kernel), SaKit.Ct).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Juhan records <paramref name="day"/> on <paramref name="day"/> with the scheduled input's signals and source
    /// <c>built-in</c> (simulated, then executed).
    /// </summary>
    public ExecutionResult RecordDay(DateOnly day, CommandContext? context = null)
    {
        At(day);
        var prepared = Prepare(day, context);
        Assert.True(prepared.Errors.Count == 0 && prepared.Skip is null, $"The input refused {SaKit.Iso(day)}: {SaKit.Json(prepared.Errors)} {SaKit.Json(prepared.Skip)}");
        var command = Assert.IsType<RecordFollowUps>(prepared.Command);
        return Try(context ?? SaKit.JuhanCtx, command);
    }

    /// <summary>The follow-up opened (in any record) for this target, kind and subject, newest episode last.</summary>
    public FollowUpOpened[] OpenedFor(Guid target, FollowUpKind kind, Guid? subject = null) =>
        [.. SaKit.Log<FollowUpOpened>(Kernel).Where(o => o.Target.Id == target && o.Kind == kind && (subject is null || o.SubjectId == subject))];

    public Guid OpenId(Guid target, FollowUpKind kind, Guid? subject = null) => OpenedFor(target, kind, subject).Last().FollowUpId;

    public FollowUpState FollowUp(Guid id) => State<FollowUpState>(SaKit.FollowUpStream(id)) ?? throw new Xunit.Sdk.XunitException($"No follow-up {id:D}.");
}
