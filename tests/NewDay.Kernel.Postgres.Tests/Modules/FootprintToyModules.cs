using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Postgres.Tests;

// #318, docs/specs/slice-4/period-close.md §6 (PC70–PC76, PC92): the toy module of the plan footprint scenarios. Its
// commands read and write numbered streams so a test knows exactly which names a plan touches.

/// <summary>Reads <c>toy.s/{From}</c> … <c>toy.s/{From + N − 1}</c> (each <paramref name="Repeat"/> times) and appends one event to <c>toy.out/{command id}</c>.</summary>
[ContractName("toy.read-many")]
public sealed record ReadMany(Guid CommandId, int N, int From = 1, int Repeat = 1) : Command(CommandId);

/// <summary>Appends one event to each of <c>toy.w/1</c> … <c>toy.w/N</c>.</summary>
[ContractName("toy.write-many")]
public sealed record WriteMany(Guid CommandId, int N) : Command(CommandId);

/// <summary>Reads <c>toy.s/1</c> … <c>toy.s/N</c> and appends an event to each of them.</summary>
[ContractName("toy.read-write-many")]
public sealed record ReadWriteMany(Guid CommandId, int N) : Command(CommandId);

/// <summary>Draws <paramref name="Count"/> numbers from the series <see cref="FootprintToyModule.Series"/> and appends them to <c>toy.out/{command id}</c>.</summary>
[ContractName("toy.draw-many")]
public sealed record DrawMany(Guid CommandId, int Count) : Command(CommandId);

/// <summary>Reads <c>toy.s/1</c> … <c>toy.s/N</c>, appends to <c>toy.out/{command id}</c> and posts a balanced journal entry dated <paramref name="Date"/>.</summary>
[ContractName("toy.post-many")]
public sealed record PostMany(Guid CommandId, int N, DateOnly Date) : Command(CommandId);

/// <summary>Appends <c>toy.chained</c> to <c>toy.chain/{command id}</c>; the sync reactor follows it with <c>toy.read-many</c> of <paramref name="N"/>.</summary>
[ContractName("toy.chain")]
public sealed record Chain(Guid CommandId, int N) : Command(CommandId);

/// <summary>Reads the list <c>toy.list/{List}</c>, then <c>toy.s/{i}</c> for each item, and appends to <c>toy.out/{command id}</c>.</summary>
[ContractName("toy.read-listed")]
public sealed record ReadListed(Guid CommandId, string List) : Command(CommandId);

/// <summary>Adds items to the list <c>toy.list/{List}</c>.</summary>
[ContractName("toy.list-add")]
public sealed record ListAdd(Guid CommandId, string List, IReadOnlyList<int> Items) : Command(CommandId);

/// <summary>Appends one event to <c>toy.s/{I}</c> (makes the stream exist, or hot).</summary>
[ContractName("toy.touch")]
public sealed record Touch(Guid CommandId, int I) : Command(CommandId);

[ContractName("toy.read-done")]
public sealed record ReadDone(int Read) : Event;

[ContractName("toy.written")]
public sealed record Written(int I) : Event;

[ContractName("toy.drawn")]
public sealed record Drawn(IReadOnlyList<string> Numbers) : Event;

[ContractName("toy.chained")]
public sealed record Chained(Guid CommandId, int N) : Event;

[ContractName("toy.listed")]
public sealed record Listed(IReadOnlyList<int> Items) : Event;

/// <summary>A numbered toy stream's state: how many events it has.</summary>
public sealed record ToyCell(int Events);

/// <summary>A toy list's items.</summary>
public sealed record ToyList(IReadOnlyList<int> Items);

/// <summary>The plan footprint toy module (PC70–PC76).</summary>
public sealed class FootprintToyModule : IModule
{
    /// <summary>The number series <c>toy.draw-many</c> draws from.</summary>
    public const string Series = "TOYFP";

    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "toy-footprint";

    public static StreamId S(int i) => StreamId.For("toy.s", i.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static StreamId W(int i) => StreamId.For("toy.w", i.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public static StreamId Out(Guid commandId) => StreamId.For("toy.out", commandId);

    public static StreamId ChainStream(Guid commandId) => StreamId.For("toy.chain", commandId);

    public static StreamId List(string list) => StreamId.For("toy.list", list);

    /// <summary>The id of the <c>toy.read-many</c> follow-up of a <c>toy.chain</c>.</summary>
    public static Guid FollowUpId(Guid chainCommandId) =>
        new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("toy-chain/" + chainCommandId.ToString("D"))).AsSpan(0, 16));

    public void Register(IModuleBuilder builder) => builder
        .Event<ReadDone>()
        .Event<Written>()
        .Event<Drawn>()
        .Event<Chained>()
        .Event<Listed>()
        .Projection<ToyCell>("toy.s", (s, _) => new ToyCell((s?.Events ?? 0) + 1))
        .Projection<ToyCell>("toy.w", (s, _) => new ToyCell((s?.Events ?? 0) + 1))
        .Projection<ToyCell>("toy.out", (s, _) => new ToyCell((s?.Events ?? 0) + 1))
        .Projection<ToyCell>("toy.chain", (s, _) => new ToyCell((s?.Events ?? 0) + 1))
        .Projection<ToyList>("toy.list", (s, e) => e is Listed l ? new ToyList([.. (s?.Items ?? []), .. l.Items]) : s)
        .Handle<ReadMany>((c, reads) =>
        {
            for (var i = c.From; i < c.From + c.N; i++)
            {
                for (var r = 0; r < c.Repeat; r++)
                {
                    _ = reads.Get<ToyCell>(S(i));
                }
            }

            return Decision.Emit(Out(c.CommandId), new ReadDone(c.N));
        })
        .Handle<WriteMany>((c, _) =>
        {
            var decision = Decision.None;
            for (var i = 1; i <= c.N; i++)
            {
                decision = decision.AndEmit(W(i), new Written(i));
            }

            return decision;
        })
        .Handle<ReadWriteMany>((c, reads) =>
        {
            var decision = Decision.None;
            for (var i = 1; i <= c.N; i++)
            {
                _ = reads.Get<ToyCell>(S(i));
                decision = decision.AndEmit(S(i), new Written(i));
            }

            return decision;
        })
        .Handle<DrawMany>((c, _) => Decision.WithNumbers(
            [.. Enumerable.Repeat(Series, c.Count)],
            numbers => Decision.Emit(Out(c.CommandId), new Drawn([.. numbers.Select(n => n.Value)]))))
        .Handle<PostMany>((c, reads) =>
        {
            for (var i = 1; i <= c.N; i++)
            {
                _ = reads.Get<ToyCell>(S(i));
            }

            var entry = new JournalEntryBuilder(c.Date, Eur).Debit("1000", 1m).Credit("2000", 1m).Build();
            return Decision.Emit(Out(c.CommandId), new ReadDone(c.N)).AndPost(entry);
        })
        .Handle<Chain>((c, _) => Decision.Emit(ChainStream(c.CommandId), new Chained(c.CommandId, c.N)))
        .React<Chained>(new FollowWithReadMany())
        .Handle<ReadListed>((c, reads) =>
        {
            var items = reads.Get<ToyList>(List(c.List))?.Items ?? [];
            foreach (var i in items)
            {
                _ = reads.Get<ToyCell>(S(i));
            }

            return Decision.Emit(Out(c.CommandId), new ReadDone(items.Count));
        })
        .Handle<ListAdd>((c, _) => Decision.Emit(List(c.List), new Listed(c.Items)))
        .Handle<Touch>((c, _) => Decision.Emit(S(c.I), new Written(c.I)));

    private sealed class FollowWithReadMany : ISyncReactor<Chained>
    {
        public IEnumerable<Command> React(Chained @event, IReadContext reads) => [new ReadMany(FollowUpId(@event.CommandId), @event.N)];
    }
}

/// <summary>Asks the decision rule <see cref="FootprintRuleToyModule.Slot"/> for the context's company.</summary>
[ContractName("toy.ask-rule")]
public sealed record AskRule(Guid CommandId) : Command(CommandId);

[ContractName("toy.rule-answered")]
public sealed record RuleAnswered(int Answer) : Event;

[ContractName("toy.footprint-rule-request")]
public sealed record FootprintRuleRequest(CompanyId Company) : IRuleRequest;

[ContractName("toy.footprint-rule-result")]
public sealed record FootprintRuleResult(int Answer);

/// <summary>
/// PC92 (i): a decision rule <c>toy.footprint-rule</c> (built-in answer 0) and a named provider <c>toy.read-25</c> that
/// reads <c>toy.s/1</c> … <c>toy.s/25</c>, asked by <c>toy.ask-rule</c>.
/// </summary>
public sealed class FootprintRuleToyModule : IModule
{
    public const string SlotName = "toy.footprint-rule";

    public const string ReadingProvider = "toy.read-25";

    public static readonly ProviderSlot<FootprintRuleRequest, FootprintRuleResult> Slot =
        ProviderSlot.Chained<FootprintRuleRequest, FootprintRuleResult>(SlotName, _ => new(0));

    public string Name => "toy-footprint-rule";

    private static IReadOnlyDictionary<string, string> T(string en) => ModuleTexts.Of(en, en);

    public void Register(IModuleBuilder builder) => builder
        .DecisionRule(Slot, T("Footprint rule"), T("A rule whose provider reads many streams."))
        .Event<RuleAnswered>()
        .Projection<ToyCell>("toy.rule-out", (s, _) => new ToyCell((s?.Events ?? 0) + 1))
        .Handle<AskRule>((c, reads) =>
        {
            var answer = reads.Provide(Slot, new FootprintRuleRequest(reads.Context.Company));
            return Decision.Emit(StreamId.For("toy.rule-out", c.CommandId), new RuleAnswered(answer.Answer));
        })
        .Rule(Slot, new RuleProviderDefinition(ReadingProvider, T("Reads 25"), T("Reads toy.s/1 to toy.s/25.")), new ReadsTwentyFive());

    private sealed class ReadsTwentyFive : IChainedProvider<FootprintRuleRequest, FootprintRuleResult>
    {
        public FootprintRuleResult Provide(FootprintRuleRequest request, FootprintRuleResult previous, IReadContext reads)
        {
            var seen = 0;
            for (var i = 1; i <= 25; i++)
            {
                seen += reads.Get<ToyCell>(FootprintToyModule.S(i)) is null ? 0 : 1;
            }

            return new FootprintRuleResult(previous.Answer + seen);
        }
    }
}

// ---- The state-aware keyed synchronous projection (decision 20's kernel overload) --------------------------------------

/// <summary>Opens item <paramref name="Item"/> in group <paramref name="Group"/>.</summary>
[ContractName("toy-kf.open")]
public sealed record OpenKfItem(Guid CommandId, string Item, string Group) : Command(CommandId);

/// <summary>Closes an item: the event names only the item, not its group.</summary>
[ContractName("toy-kf.close")]
public sealed record CloseKfItem(Guid CommandId, string Item) : Command(CommandId);

/// <summary>Reopens a closed item: the event names only the item.</summary>
[ContractName("toy-kf.reopen")]
public sealed record ReopenKfItem(Guid CommandId, string Item) : Command(CommandId);

/// <summary>Moves an open item to another group.</summary>
[ContractName("toy-kf.move")]
public sealed record MoveKfItem(Guid CommandId, string Item, string Group) : Command(CommandId);

/// <summary>Adds a note to an item: changes nothing a group row stores.</summary>
[ContractName("toy-kf.note")]
public sealed record NoteKfItem(Guid CommandId, string Item) : Command(CommandId);

/// <summary>Reads the row of a group and records how many items it lists.</summary>
[ContractName("toy-kf.count")]
public sealed record CountKfGroup(Guid CommandId, string Group) : Command(CommandId);

[ContractName("toy-kf.opened")]
public sealed record KfItemOpened(string Item, string Group) : Event;

[ContractName("toy-kf.closed")]
public sealed record KfItemClosed(string Item) : Event;

[ContractName("toy-kf.reopened")]
public sealed record KfItemReopened(string Item) : Event;

[ContractName("toy-kf.moved")]
public sealed record KfItemMoved(string Item, string Group) : Event;

[ContractName("toy-kf.noted")]
public sealed record KfItemNoted(string Item) : Event;

[ContractName("toy-kf.counted")]
public sealed record KfGroupCounted(string Group, int Items) : Event;

/// <summary>An item's state.</summary>
public sealed record KfItem(string Item, string Group, bool Open, int Notes);

/// <summary>A group row: the open items of the group, in ordinal order.</summary>
public sealed record KfGroupRow(IReadOnlyList<string> Items);

/// <summary>
/// A toy of the state-aware keyed overload (<see cref="IModuleBuilder.SyncProjectionByKeys{TState}(string, IReadOnlyCollection{Type}, Func{SyncFoldInput, IReadOnlyList{string}}, Func{string, TState, SyncFoldInput, TState})"/>):
/// <c>toy-kf.group/{group}</c> lists a group's open items. Closing and reopening events carry no group, so the key comes
/// from the item's state before and after the event; a note changes no row and gives no key.
/// </summary>
public sealed class KeyedFoldToyModule : IModule
{
    public const string GroupCategory = "toy-kf.group";

    public string Name => "toy-kf";

    public static StreamId Item(string item) => StreamId.For("toy-kf.item", item);

    public static StreamId Group(string group) => StreamId.For(GroupCategory, group);

    private static bool Listed(object? state, out KfItem item)
    {
        item = (state as KfItem)!;
        return state is KfItem { Open: true };
    }

    /// <summary>The rows whose content the event changes: none when the item's group membership stays the same.</summary>
    public static IReadOnlyList<string> Keys(SyncFoldInput input)
    {
        var wasListed = Listed(input.Before, out var before);
        var isListed = Listed(input.After, out var after);
        var was = wasListed ? before.Group : null;
        var now = isListed ? after.Group : null;
        if (was == now)
        {
            return [];
        }

        return [.. new[] { was, now }.OfType<string>().Distinct(StringComparer.Ordinal)];
    }

    public static KfGroupRow? Fold(string key, KfGroupRow? row, SyncFoldInput input)
    {
        var items = new SortedSet<string>(row?.Items ?? [], StringComparer.Ordinal);
        if (Listed(input.Before, out var before) && before.Group == key)
        {
            items.Remove(before.Item);
        }

        if (Listed(input.After, out var after) && after.Group == key)
        {
            items.Add(after.Item);
        }

        return new KfGroupRow([.. items]);
    }

    public void Register(IModuleBuilder builder) => builder
        .Event<KfItemOpened>()
        .Event<KfItemClosed>()
        .Event<KfItemReopened>()
        .Event<KfItemMoved>()
        .Event<KfItemNoted>()
        .Event<KfGroupCounted>()
        .Projection<KfItem>("toy-kf.item", (s, e) => e switch
        {
            KfItemOpened o => new KfItem(o.Item, o.Group, true, 0),
            KfItemClosed => s! with { Open = false },
            KfItemReopened => s! with { Open = true },
            KfItemMoved m => s! with { Group = m.Group },
            KfItemNoted => s! with { Notes = s.Notes + 1 },
            _ => s,
        })
        .Projection<KfGroupCounted>("toy-kf.count", (_, e) => e as KfGroupCounted)
        .SyncProjectionByKeys<KfGroupRow>(
            GroupCategory,
            [typeof(KfItemOpened), typeof(KfItemClosed), typeof(KfItemReopened), typeof(KfItemMoved), typeof(KfItemNoted)],
            Keys,
            Fold)
        .Handle<OpenKfItem>((c, _) => Decision.Emit(Item(c.Item), new KfItemOpened(c.Item, c.Group)))
        .Handle<CloseKfItem>((c, _) => Decision.Emit(Item(c.Item), new KfItemClosed(c.Item)))
        .Handle<ReopenKfItem>((c, _) => Decision.Emit(Item(c.Item), new KfItemReopened(c.Item)))
        .Handle<MoveKfItem>((c, _) => Decision.Emit(Item(c.Item), new KfItemMoved(c.Item, c.Group)))
        .Handle<NoteKfItem>((c, _) => Decision.Emit(Item(c.Item), new KfItemNoted(c.Item)))
        .Handle<CountKfGroup>((c, reads) =>
            Decision.Emit(StreamId.For("toy-kf.count", c.CommandId), new KfGroupCounted(c.Group, reads.Get<KfGroupRow>(Group(c.Group))?.Items.Count ?? 0)));
}
