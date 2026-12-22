namespace NewDay.Kernel.Tests.Toy;

// #407: a toy module whose handler asks IReadContext.Exists of any stream, so the kernel tests see how the existence
// read is recorded: a predicate on the stream, its committed version when an earlier step of the plan wrote the stream,
// and nothing for a category no module stores state under. An accepted check writes to its own log stream.

/// <summary>Asks whether stream <paramref name="Stream"/> (<c>category/key</c>) exists; refused when it does not.</summary>
[ContractName("toy-exists.check")]
public sealed record CheckExists(Guid CommandId, string Stream) : Command(CommandId);

/// <summary>A check found <paramref name="Stream"/>.</summary>
[ContractName("toy-exists.found")]
public sealed record StreamFound(string Stream) : Event;

/// <summary>How many checks found their stream.</summary>
public sealed record ExistsLog(int Found);

public sealed class ExistsToyModule : IModule
{
    /// <summary>A category no module stores state under.</summary>
    public const string UnknownCategory = "toy-exists.unknown";

    /// <summary>The refusal of a check whose stream does not exist.</summary>
    public const string Missing = "toy-exists.missing";

    public string Name => "toy-exists";

    /// <summary>The log accepted checks write to.</summary>
    public static StreamId Log => StreamId.For("toy-exists.log", "all");

    /// <summary>A stream of <see cref="UnknownCategory"/>.</summary>
    public static StreamId Unknown(string key) => StreamId.For(UnknownCategory, key);

    public void Register(IModuleBuilder builder) => builder
        .Event<StreamFound>()
        .Projection<ExistsLog>(Log.Category, (state, e) => e is StreamFound ? new ExistsLog((state?.Found ?? 0) + 1) : state)
        .Handle<CheckExists>((c, reads) => reads.Exists(StreamId.Parse(c.Stream))
            ? Decision.Emit(Log, new StreamFound(c.Stream))
            : Decision.Refuse(new TypedError(Missing, $"There is no stream {c.Stream}.", "stream", "stream-exists")));
}
