using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Finance.Tests;

// docs/specs/auto-pack-updates.md, Scenarios: the toy pack XL (country XL, module toy.localization.xl). Written from the
// spec and the public signatures only (#505). The toy commands stand in for setup commands of other modules: a group with
// a default (as a product posting group and its tax default), a setup that names an account (as the GOODS inventory setup
// naming 1500) and commands that post, draw a number or write to the pack stream (the add-only backstop, AP26).

/// <summary>Creates toy group <paramref name="Code"/> without a default.</summary>
[ContractName("toy.create-group")]
[Label("en", "Create toy group"), Label("et", "Loo mängugrupp")]
public sealed record CreateToyGroup(Guid CommandId, string Code) : Command(CommandId);

/// <summary>Sets (or, with null, clears) the default of an existing toy group, as <c>posting.update-product-group</c>.</summary>
[ContractName("toy.set-group-default")]
public sealed record SetToyGroupDefault(Guid CommandId, string Code, string? Default) : Command(CommandId);

/// <summary>Creates toy setup <paramref name="Code"/> naming <paramref name="Account"/>; refused while the account allows direct posting.</summary>
[ContractName("toy.create-setup")]
public sealed record CreateToySetup(Guid CommandId, string Code, string Account) : Command(CommandId);

/// <summary>Posts a journal entry of 10.00 between 1000 and 9000 (an Additive step that is not: AP26).</summary>
[ContractName("toy.post")]
public sealed record PostToyEntry(Guid CommandId, string Code) : Command(CommandId);

/// <summary>Draws a number of series INV (an Additive step that is not: AP26).</summary>
[ContractName("toy.draw")]
public sealed record DrawToyNumber(Guid CommandId, string Code) : Command(CommandId);

/// <summary>Writes an event to the XL pack stream (a follow-up that is not exempt: AP26).</summary>
[ContractName("toy.touch-pack")]
public sealed record TouchToyPack(Guid CommandId) : Command(CommandId);

[ContractName("toy.group-created")]
public sealed record ToyGroupCreated(string Code) : Event;

[ContractName("toy.group-default-set")]
public sealed record ToyGroupDefaultSet(string Code, string? Default) : Event;

[ContractName("toy.setup-created")]
public sealed record ToySetupCreated(string Code, string Account) : Event;

[ContractName("toy.posted")]
public sealed record ToyPosted(string Code) : Event;

[ContractName("toy.drawn")]
public sealed record ToyDrawn(string Code, string Number) : Event;

[ContractName("toy.pack-touched")]
public sealed record ToyPackTouched : Event;

public sealed record ToyGroupState(string Code, string? Default);

public sealed record ToySetupState(string Code, string Account);

/// <summary>The toy pack contents and the ids and contexts of the scenarios.</summary>
public static class Xl
{
    public const string Code = "XL";

    /// <summary>The regional toy pack XL depends on in AP49.</summary>
    public const string RegionalCode = "XR";

    public const string Module = "toy.localization.xl";

    public static readonly DateOnly Jul2025 = new(2025, 7, 1);

    public static readonly TaxRate Std2024 = new(new DateOnly(2024, 1, 1), 20m);

    public const string AccountUpdateKey = "account-update:1000:no-direct";

    public const string SetupKey = "setup:X";

    public const string GroupKey = "group:G";

    public const string GroupDefaultKey = "group-default:G";

    public const string RateKey = "rate:STD:2025-07-01";

    public const string ScheduleKey = "schedule:R";

    /// <summary>The code of the toy schedule R (schedule codes are lowercase).</summary>
    public const string ScheduleCode = "toy-r";

    /// <summary>The held keys of AP10 / AP20, in pack order.</summary>
    public static readonly string[] HeldOfC1 = [AccountUpdateKey, SetupKey, RateKey, ScheduleKey];

    /// <summary>The Auto keys of AP10 / AP20, in pack order.</summary>
    public static readonly string[] AutoOfC1 = ["account:2000", GroupKey, GroupDefaultKey];

    public static StreamId Group(CompanyId company, string code) => StreamId.For("toy.group", company.Value.ToString("D") + ":" + code);

    public static StreamId Setup(CompanyId company, string code) => StreamId.For("toy.setup", company.Value.ToString("D") + ":" + code);

    public static StreamId Touched(CompanyId company, string code) => StreamId.For("toy.posted", company.Value.ToString("D") + ":" + code);

    /// <summary>The person who applies packs by hand (setup.admin), in the default company.</summary>
    public static CommandContext Person => TestContexts.Default;

    /// <summary>The worker's context: <see cref="SetupPacks.UpdateActor"/>, a reason and the vouched country-pack source.</summary>
    public static CommandContext System(int version = 2, CompanyId? company = null, int from = 1) => TestContexts.Default with
    {
        Company = company ?? TestContexts.Default.Company,
        Actor = SetupPacks.UpdateActor,
        OnBehalfOf = null,
        Provenance = new Provenance(
            FormattableString.Invariant($"Country pack {Code} {from} → {version}: automatic additions."),
            [new SourceReference("country-pack", FormattableString.Invariant($"{Code}@{version}"))]) { Vouched = true },
    };

    /// <summary>An add-only plan of the given commands.</summary>
    public static CommandPlan AddOnly(params Command[] commands) => new(Guid.NewGuid(), commands) { AddOnly = true };

    /// <summary>One <c>countrypack.apply-additions</c> of XL as an add-only plan.</summary>
    public static CommandPlan Additions(string pack = Code) => AddOnly(new ApplyCountryPackAdditions(Guid.NewGuid(), pack));

    private static SetupStep Only(SetupPackBuilder builder) => Assert.Single(builder.Build().Steps);

    private static SetupPackBuilder New(int version) => new(Code, version, Code);

    /// <summary>The steps of v1: account 1000 (pack name Cash, direct posting), series INV, category STD without the 2025-07-01 row.</summary>
    public static IEnumerable<SetupStep> V1Steps()
    {
        yield return Only(New(1).Account("1000", "Cash", AccountCategory.Asset)) with { Kind = PackStepKind.Additive };
        yield return Only(New(1).NumberSeries("INV", "INV-")) with { Key = "series:INV", Kind = PackStepKind.Additive };
        var category = New(1)
            .TaxCategory("STD", "Standard", TaxTreatment.Normal, [Std2024], new TaxPointRule(TaxPointBasis.SupplyDate))
            .Build().Steps.First(s => s.Key == "tax-category:STD");
        yield return category with { Key = "category:STD", Kind = PackStepKind.Additive };
    }

    /// <summary>
    /// The steps v2 adds, in pack order: 2000 (A), the guarded update of 1000 (M), setup X (A, requires the update), group
    /// G (A), its default (A, completes G), the STD row of 1 Jul 2025 (M), schedule R (Delegating).
    /// </summary>
    public static IEnumerable<SetupStep> V2Steps(bool withSchedule = true)
    {
        yield return Only(New(2).Account("2000", "Bank", AccountCategory.Asset)) with { Kind = PackStepKind.Additive };
        yield return Only(New(2).AccountUpdate("1000", "Cash", AccountCategory.Asset, directPosting: false)) with { Key = AccountUpdateKey, Kind = PackStepKind.Modifying };
        yield return new SetupStep(SetupKey, PackStepKind.Additive, id => new CreateToySetup(id, "X", "1000"), SetupMoot) { Requires = [AccountUpdateKey] };
        yield return new SetupStep(GroupKey, PackStepKind.Additive, id => new CreateToyGroup(id, "G"), (c, r) => r.Get<ToyGroupState>(Group(c, "G")) is not null);
        yield return new SetupStep(GroupDefaultKey, PackStepKind.Additive, id => new SetToyGroupDefault(id, "G", "STD"), (c, r) => r.Get<ToyGroupState>(Group(c, "G"))?.Default is not null)
        {
            Completes = GroupKey,
        };
        yield return Only(New(2).TaxRate("STD", Jul2025, 24m)) with { Key = RateKey, Kind = PackStepKind.Modifying };
        if (withSchedule)
        {
            var step = new ScheduledStep("toy.create-group", JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["code"] = "Z" }));
            yield return new SetupStep(
                ScheduleKey,
                PackStepKind.Delegating,
                id => new CreateSchedule(id, ScheduleCode, "Toy schedule", [step], new Recurrence("0 6 * * 1-5", "UTC")),
                (c, r) => r.Get<ScheduleState>(Schedules.Record(c, ScheduleCode)) is not null);
        }
    }

    /// <summary>Setup X is moot when it exists, or when 1000 is not as the pack made it (another name or category): its own guard.</summary>
    private static bool SetupMoot(CompanyId company, IReadContext reads)
    {
        if (reads.Get<ToySetupState>(Setup(company, "X")) is not null)
        {
            return true;
        }

        var account = reads.Get<AccountState>(FinanceStreams.Account(company, "1000"));
        return account is null || account.Name != "Cash" || account.Category != AccountCategory.Asset;
    }

    public static SetupPack V1() => new(Code, 1, Code, [.. V1Steps()]);

    public static SetupPack V2(bool withSchedule = true) => new(Code, 2, Code, [.. V1Steps(), .. V2Steps(withSchedule)]);

    /// <summary>v3 adds account 3000 (A) to v2.</summary>
    public static SetupPack V3() => new(Code, 3, Code, [.. V1Steps(), .. V2Steps(), Only(New(3).Account("3000", "Revenue", AccountCategory.Income)) with { Kind = PackStepKind.Additive }]);

    /// <summary>v2 with one extra step at the end.</summary>
    public static SetupPack V2With(params SetupStep[] more) => new(Code, 2, Code, [.. V1Steps(), .. V2Steps(), .. more]);

    /// <summary>A regional pack XR with one account (AP49).</summary>
    public static SetupPack Regional(int version)
    {
        var builder = new SetupPackBuilder(RegionalCode, version, null).Account("1900", "Clearing", AccountCategory.Liability);
        return (version >= 2 ? builder.Account("1910", "Clearing 2", AccountCategory.Liability) : builder).Build();
    }

    /// <summary>The applied pack state of XL in the default company.</summary>
    public static AppliedSetupPackState? Applied(InMemoryKernel kernel, CompanyId? company = null, string pack = Code) =>
        kernel.State<AppliedSetupPackState>(FinanceStreams.SetupPack(company ?? TestContexts.Default.Company, pack));
}

/// <summary>
/// The localization module of toy XL (and, when given, XR): declares the pack (installed version and dependencies) in the
/// catalog, supplies its content through <see cref="SetupPacks.Content"/> and owns the toy commands. <see cref="Content"/>
/// chooses which version the provider answers, so a company can apply v1 and then meet v2 on the same kernel.
/// </summary>
public sealed class ToyXlModule : IModule
{
    private readonly Dictionary<int, SetupPack> _versions;
    private readonly Dictionary<int, SetupPack> _regional;

    /// <param name="installed">The XL version the catalog declares (the worker's "installed" version) and the provider answers at first.</param>
    /// <param name="versions">The content of each XL version; null for v1 and v2 of the spec.</param>
    /// <param name="regional">The XR versions, or null for no XR; when given, XL depends on XR.</param>
    /// <param name="regionalInstalled">The XR version the catalog declares.</param>
    public ToyXlModule(int installed = 2, IReadOnlyDictionary<int, SetupPack>? versions = null, IReadOnlyDictionary<int, SetupPack>? regional = null, int regionalInstalled = 2)
    {
        Installed = installed;
        Content = installed;
        _versions = new Dictionary<int, SetupPack>(versions ?? new Dictionary<int, SetupPack> { [1] = Xl.V1(), [2] = Xl.V2() });
        _regional = regional is null ? [] : new Dictionary<int, SetupPack>(regional);
        RegionalInstalled = regionalInstalled;
        RegionalContent = regionalInstalled;
    }

    public int Installed { get; }

    public int RegionalInstalled { get; }

    /// <summary>The XL version the provider answers now.</summary>
    public int Content { get; set; }

    /// <summary>The XR version the provider answers now.</summary>
    public int RegionalContent { get; set; }

    public string Name => Xl.Module;

    public void Register(IModuleBuilder builder)
    {
        builder.Provide(CountryCodes.Added, new MadeUpCountries.Adding(Xl.Code, "XQ"));
        builder.CountryPack(new CountryPack(Xl.Code, "Toyland", _regional.Count > 0 ? [Xl.RegionalCode] : []) { Version = Installed });
        if (_regional.Count > 0)
        {
            builder.CountryPack(new CountryPack(Xl.RegionalCode, "Toy region", []) { Version = RegionalInstalled });
        }

        builder
            .Provide(SetupPacks.Content, new Supplier(this))
            .Event<ToyGroupCreated>()
            .Event<ToyGroupDefaultSet>()
            .Event<ToySetupCreated>()
            .Event<ToyPosted>()
            .Event<ToyDrawn>()
            .Event<ToyPackTouched>()
            .Projection<ToyGroupState>("toy.group", (state, e) => e switch
            {
                ToyGroupCreated c => new ToyGroupState(c.Code, null),
                ToyGroupDefaultSet d => state! with { Default = d.Default },
                _ => state,
            })
            .Projection<ToySetupState>("toy.setup", (state, e) => e is ToySetupCreated c ? new ToySetupState(c.Code, c.Account) : state)
            .Projection<string>("toy.posted", (state, e) => e switch
            {
                ToyPosted p => p.Code,
                ToyDrawn d => d.Number,
                _ => state,
            })
            .Handle<CreateToyGroup>((c, reads) => reads.Get<ToyGroupState>(Xl.Group(reads.Context.Company, c.Code)) is not null
                ? Decision.Refuse(new TypedError("toy.group-exists", "The group exists.", "code", "group-unique"))
                : Decision.Emit(Xl.Group(reads.Context.Company, c.Code), new ToyGroupCreated(c.Code)))
            .Handle<SetToyGroupDefault>((c, reads) => reads.Get<ToyGroupState>(Xl.Group(reads.Context.Company, c.Code)) is null
                ? Decision.Refuse(new TypedError("toy.group-not-found", "No such group.", "code", "group-exists"))
                : Decision.Emit(Xl.Group(reads.Context.Company, c.Code), new ToyGroupDefaultSet(c.Code, c.Default)))
            .Handle<CreateToySetup>(CreateSetup)
            .Handle<PostToyEntry>((c, reads) => Decision
                .Emit(Xl.Touched(reads.Context.Company, c.Code), new ToyPosted(c.Code))
                .AndPost(new JournalEntryBuilder(new DateOnly(2026, 1, 15), new Currency("EUR", 2)).Debit("1000", 10m).Credit("9000", 10m).Build()))
            .Handle<DrawToyNumber>((c, reads) => Decision.WithNumber("INV", n => Decision.Emit(Xl.Touched(reads.Context.Company, c.Code), new ToyDrawn(c.Code, n.Value))))
            .Handle<TouchToyPack>((_, reads) => Decision.Emit(FinanceStreams.SetupPack(reads.Context.Company, Xl.Code), new ToyPackTouched()));
    }

    private static Decision CreateSetup(CreateToySetup c, IReadContext reads)
    {
        var account = reads.Get<AccountState>(FinanceStreams.Account(reads.Context.Company, c.Account));
        if (account is null)
        {
            return Decision.Refuse(new TypedError("account.not-found", "No such account.", "account", "account-exists"));
        }

        return account.DirectPosting
            ? Decision.Refuse(new TypedError("toy.account-allows-direct-posting", "The account allows direct posting.", "account", "no-direct-posting"))
            : Decision.Emit(Xl.Setup(reads.Context.Company, c.Code), new ToySetupCreated(c.Code, c.Account));
    }

    private sealed class Supplier(ToyXlModule owner) : IChainedProvider<SetupPackRequest, SetupPack?>
    {
        public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) => request.PackCode switch
        {
            Xl.Code => owner._versions.GetValueOrDefault(owner.Content) ?? previous,
            Xl.RegionalCode when owner._regional.Count > 0 => owner._regional.GetValueOrDefault(owner.RegionalContent) ?? previous,
            _ => previous,
        };
    }
}

/// <summary>Refuses <c>account.create</c> of 2000 with <c>toy.blocked</c> (AP42).</summary>
public sealed class ToyBlockerModule : IModule
{
    public string Name => "toy.blocker";

    public void Register(IModuleBuilder builder) => builder.Validate(new Blocker());

    private sealed class Blocker : ICommandValidator<CreateAccount>
    {
        public IEnumerable<TypedError> Validate(CreateAccount command, IReadContext reads)
        {
            if (command.No == "2000")
            {
                yield return new TypedError("toy.blocked", "Account 2000 is blocked in this test.", "no", "toy-blocked");
            }
        }
    }
}
