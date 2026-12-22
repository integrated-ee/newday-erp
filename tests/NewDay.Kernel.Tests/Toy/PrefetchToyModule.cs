namespace NewDay.Kernel.Tests.Toy;

// The toy module of the prefetch hint tests (#786, docs/adr/0047-prefetch-hint.md). A command carries a small program of
// reads, writes and hints, so a test says exactly what a handler names ahead and what it then reads. Installed with
// `hints: false` the same command runs without the hints: whatever differs between the two is the hint's doing.

/// <summary>One instruction of <see cref="RunCells"/>.</summary>
public enum CellOpKind
{
    /// <summary>Names the keys ahead (skipped by a module without hints).</summary>
    Hint,

    /// <summary>Calls the hint with null, and refuses with the exception's type (skipped by a module without hints).</summary>
    HintNull,

    /// <summary>Reads each key with <see cref="IReadContext.Get{TState}"/>.</summary>
    Get,

    /// <summary>Reads each key's sum with <see cref="IReadContext.Use{TState,TValue}"/>.</summary>
    Use,

    /// <summary>Reads each key with <see cref="IReadContext.GetWithVersion{TState}"/>.</summary>
    GetWithVersion,

    /// <summary>Appends the amount to each key, without reading it.</summary>
    Add,

    /// <summary>Reads each key and refuses the command when its sum is below the amount.</summary>
    Require,
}

/// <summary>An instruction and the cells it is about; see <see cref="PrefetchToyModule.StreamOf"/> for the special keys.</summary>
public sealed record CellOp(CellOpKind Kind, IReadOnlyList<string> Keys, decimal Amount = 0m);

/// <summary>Runs the instructions in order and reports everything it read in one event.</summary>
[ContractName("prefetch-toy.run-cells")]
public sealed record RunCells(Guid CommandId, IReadOnlyList<CellOp> Ops) : Command(CommandId);

[ContractName("prefetch-toy.cell-added")]
public sealed record CellAdded(string Key, decimal Amount) : Event;

[ContractName("prefetch-toy.cells-read")]
public sealed record CellsRead(IReadOnlyList<CellReading> Readings) : Event;

/// <summary>What one read answered: null sum and count when the stream did not exist, the version for a versioned read.</summary>
public sealed record CellReading(string Key, decimal? Sum, int? Count, long? Version);

/// <summary>A cell: the sum and the number of its additions.</summary>
public sealed record ToyPrefetchCell(decimal Sum, int Count);

/// <summary>The readings of one command.</summary>
public sealed record ToyCellReport(int Readings);

/// <summary>The prefetch toy module.</summary>
/// <param name="hints">False: the hints of a command are skipped, everything else runs the same.</param>
public sealed class PrefetchToyModule(bool hints) : IModule
{
    public const string CellCategory = "prefetch-toy.cell";

    /// <summary>A category no module registers a projection for.</summary>
    public const string UnknownCategory = "prefetch-toy.unregistered";

    /// <summary>The cell the validator reads before the handler runs.</summary>
    public const string Guard = "guard";

    /// <summary>The key of <c>default(StreamId)</c>.</summary>
    public const string DefaultKey = "";

    /// <summary>The key of a stream in <see cref="UnknownCategory"/>.</summary>
    public const string UnknownKey = "?";

    public string Name => "prefetch-toy";

    public static StreamId Cell(string key) => StreamId.For(CellCategory, key);

    public static StreamId Report(Guid commandId) => StreamId.For("prefetch-toy.report", commandId);

    public static StreamId StreamOf(string key) => key switch
    {
        DefaultKey => default,
        UnknownKey => StreamId.For(UnknownCategory, "x"),
        _ => Cell(key),
    };

    public static CellOp Hint(params string[] keys) => new(CellOpKind.Hint, keys);

    public static CellOp Get(params string[] keys) => new(CellOpKind.Get, keys);

    public static CellOp Use(params string[] keys) => new(CellOpKind.Use, keys);

    public static CellOp Versioned(params string[] keys) => new(CellOpKind.GetWithVersion, keys);

    public static CellOp Add(decimal amount, params string[] keys) => new(CellOpKind.Add, keys, amount);

    public static CellOp Require(decimal amount, params string[] keys) => new(CellOpKind.Require, keys, amount);

    public void Register(IModuleBuilder builder) => builder
        .Event<CellAdded>()
        .Event<CellsRead>()
        .Projection<ToyPrefetchCell>(CellCategory, (state, e) => e is CellAdded a ? new ToyPrefetchCell((state?.Sum ?? 0m) + a.Amount, (state?.Count ?? 0) + 1) : state)
        .Projection<ToyCellReport>("prefetch-toy.report", (state, e) => e is CellsRead r ? new ToyCellReport(r.Readings.Count) : state)
        .Validate<RunCells>(new GuardValidator(hints))
        .Handle<RunCells>(Run);

    private Decision Run(RunCells command, IReadContext reads)
    {
        var readings = new List<CellReading>();
        var added = new List<CellAdded>();
        foreach (var op in command.Ops)
        {
            switch (op.Kind)
            {
                case CellOpKind.Hint:
                    if (hints)
                    {
                        reads.Prefetch([.. op.Keys.Select(StreamOf)]);
                    }

                    break;
                case CellOpKind.HintNull:
                    if (hints)
                    {
                        try
                        {
                            reads.Prefetch(null!);
                        }
                        catch (ArgumentNullException failure)
                        {
                            return Decision.Refuse(new TypedError("prefetch-toy.null-refused", "Null was refused.", failure.ParamName, "not-null"));
                        }
                    }

                    break;
                case CellOpKind.Get:
                    readings.AddRange(op.Keys.Select(k => Reading(k, reads.Get<ToyPrefetchCell>(StreamOf(k)), null)));
                    break;
                case CellOpKind.Use:
                    readings.AddRange(op.Keys.Select(k => new CellReading(k, reads.Use<ToyPrefetchCell, decimal>(StreamOf(k), s => s?.Sum ?? 0m), null, null)));
                    break;
                case CellOpKind.GetWithVersion:
                    foreach (var key in op.Keys)
                    {
                        var (state, version) = reads.GetWithVersion<ToyPrefetchCell>(StreamOf(key));
                        readings.Add(Reading(key, state, version));
                    }

                    break;
                case CellOpKind.Add:
                    added.AddRange(op.Keys.Select(k => new CellAdded(k, op.Amount)));
                    break;
                default:
                    foreach (var key in op.Keys)
                    {
                        var sum = reads.Get<ToyPrefetchCell>(StreamOf(key))?.Sum ?? 0m;
                        if (sum < op.Amount)
                        {
                            return Decision.Refuse(new TypedError("prefetch-toy.too-little", FormattableString.Invariant($"Cell {key} holds {sum}, {op.Amount} is needed."), "ops", "cell-holds-amount"));
                        }
                    }

                    break;
            }
        }

        return added.Aggregate(
            Decision.Emit(Report(command.CommandId), new CellsRead(readings)),
            (decision, a) => decision.AndEmit(Cell(a.Key), a));
    }

    private static CellReading Reading(string key, ToyPrefetchCell? state, long? version) => new(key, state?.Sum, state?.Count, version);

    /// <summary>A validator that hints too (a trusted hook gets the same read context), then reads only the guard cell.</summary>
    private sealed class GuardValidator(bool hints) : ICommandValidator<RunCells>
    {
        public IEnumerable<TypedError> Validate(RunCells command, IReadContext reads)
        {
            if (hints)
            {
                reads.Prefetch([Cell(Guard), Cell("k0"), Cell("k1")]);
            }

            return reads.Use<ToyPrefetchCell, bool>(Cell(Guard), s => s?.Sum < 0m)
                ? [new TypedError("prefetch-toy.guarded", "The guard cell is negative.", null, "guard")]
                : [];
        }
    }
}
