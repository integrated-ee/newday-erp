namespace NewDay.Kernel.Postgres.Tests;

// A toy module for docs/specs/kernel-event-command-index.md (#378): one command appends any number of events, each on a
// stream the command names, in the order given. So a scenario controls the size of a command and where its first
// record-type event sits among its events.

/// <summary>Appends one <see cref="EcAppended"/> per target, in order.</summary>
[ContractName("ec-test.append")]
public sealed record AppendEcEvents(Guid CommandId, IReadOnlyList<EcTarget> Targets) : Command(CommandId);

/// <summary>A stream to append to: a category of <see cref="EventCommandIndexModule"/> and a key.</summary>
public sealed record EcTarget(string Category, string Key);

/// <summary>An appended event; the note pads the row to a realistic size.</summary>
[ContractName("ec-test.appended")]
public sealed record EcAppended(string Key, string Note) : Event;

/// <summary>How many events a stream holds.</summary>
public sealed record EcStreamState(int Events);

public sealed class EventCommandIndexModule : IModule
{
    /// <summary>The revaluation's lines: not a record type.</summary>
    public const string Line = "ec-test.line";

    /// <summary>A record type.</summary>
    public const string Invoice = "ec-test.invoice";

    /// <summary>A record type.</summary>
    public const string Memo = "ec-test.memo";

    /// <summary>A record type no scenario appends to.</summary>
    public const string Journal = "ec-test.journal";

    /// <summary>The record categories the source lookup asks for.</summary>
    public static readonly string[] RecordCategories = [Invoice, Memo];

    private const string Padding = "Revaluation of an open item at the month-end rate; the difference is posted to unrealised exchange gains or losses.";

    public string Name => "ec-test";

    public static EcTarget L(string key) => new(Line, key);

    public static EcTarget I(string key) => new(Invoice, key);

    public static EcTarget M(string key) => new(Memo, key);

    public void Register(IModuleBuilder builder)
    {
        builder.Event<EcAppended>();
        foreach (var category in new[] { Line, Invoice, Memo, Journal })
        {
            builder.Projection<EcStreamState>(category, (state, _) => new EcStreamState((state?.Events ?? 0) + 1));
        }

        builder.Handle<AppendEcEvents>((c, _) =>
        {
            var decision = Decision.None;
            foreach (var target in c.Targets)
            {
                decision = decision.AndEmit(StreamId.For(target.Category, target.Key), new EcAppended(target.Key, Padding));
            }

            return decision;
        });
    }
}
