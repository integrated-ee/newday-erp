using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// A read model row that System.Text.Json writes but cannot read back: its only constructor parameter
/// (<c>seed</c>) matches no property, so deserializing throws.
/// </summary>
/// <param name="seed">Half of <see cref="Doubled"/>.</param>
public sealed class OneWayRow(int seed)
{
    public int Doubled { get; } = seed * 2;
}

/// <summary>A read model row whose property throws when System.Text.Json writes it.</summary>
public sealed class ExplodingRow
{
    private readonly bool _broken = true;

    public int Value => _broken ? throw new InvalidOperationException("This row cannot be written.") : 0;
}

/// <summary>Read model <see cref="Model"/>: puts a <see cref="OneWayRow"/> per deposit, which cannot be read back.</summary>
public sealed class ToyOneWayModule : IModule
{
    public const string Model = "toy-one-way.rows";

    public string Name => "toy-one-way";

    public void Register(IModuleBuilder builder) => builder.ReadModel<OneWayRow>(Model, 1, (recorded, rows) =>
    {
        if (recorded.Event is Deposited d)
        {
            rows.Put(d.AccountNo, new OneWayRow(1));
        }
    });
}

/// <summary>Read model <see cref="Model"/>: puts an <see cref="ExplodingRow"/> per deposit, which cannot even be written.</summary>
public sealed class ToyExplodingModule : IModule
{
    public const string Model = "toy-exploding.rows";

    public string Name => "toy-exploding";

    public void Register(IModuleBuilder builder) => builder.ReadModel<ExplodingRow>(Model, 1, (recorded, rows) =>
    {
        if (recorded.Event is Deposited d)
        {
            rows.Put(d.AccountNo, new ExplodingRow());
        }
    });
}
