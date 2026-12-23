namespace NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost;

/// <summary>
/// The rule of #932 written out for one late cost, without rounding and without a look at the code: where the money of a late cost on
/// the one purchase receipt ends up. Costs are additive, so it follows this money alone and nothing else. Checked against the
/// ruling's worked cases in <see cref="MethodChangeTests"/>.
/// </summary>
internal static class MethodChangeOracle
{
    internal enum What
    {
        /// <summary>Goods in that are not the receipt's.</summary>
        Other,

        /// <summary>The receipt the late cost is for.</summary>
        Receipt,

        /// <summary>Goods out to an account.</summary>
        Take,
        Move,

        /// <summary>A taking (or transfer) reversed.</summary>
        Undo,
        Change,

        /// <summary>The change reversed.</summary>
        ChangeBack,
    }

    /// <param name="What">What was booked.</param>
    /// <param name="At">The location goods come into (<see cref="What.Other"/>, <see cref="What.Receipt"/>) or leave.</param>
    /// <param name="Quantity">The units.</param>
    /// <param name="To">The account of a taking, the other location of a transfer.</param>
    /// <param name="Of">The index of the booking that is undone.</param>
    internal sealed record Booking(What What, string At = "", decimal Quantity = 0m, string To = "", int Of = -1);

    private sealed class Layer(decimal quantity, decimal money, int of)
    {
        /// <summary>The booking that opened it.</summary>
        public int Of { get; } = of;

        public decimal Quantity { get; set; } = quantity;

        public decimal Money { get; set; } = money;
    }

    /// <param name="bookings">Everything booked for the item, in order.</param>
    /// <param name="amount">The late cost, for the whole receipt.</param>
    /// <param name="at">How many of the bookings were there when it was booked.</param>
    /// <param name="fifoOpening">The change's opening value is <c>fifo</c>.</param>
    /// <returns>The money on each location and account.</returns>
    public static Dictionary<string, decimal> Spread(IReadOnlyList<Booking> bookings, decimal amount, int at, bool fifoOpening = false)
    {
        // A change that was reversed is no change (the reversal needs that nothing was booked in between).
        var change = Enumerable.Range(0, bookings.Count).FirstOrDefault(i => bookings[i].What == What.Change && bookings.ElementAtOrDefault(i + 1)?.What != What.ChangeBack, int.MaxValue);
        var opensAtFifo = fifoOpening && change < at;
        var shared = Math.Min(at, change);
        var receipt = Enumerable.Range(0, bookings.Count).Single(i => bookings[i].What == What.Receipt);

        Dictionary<string, decimal> pool = [], onHand = [], opening = [], accounts = [];
        Dictionary<string, List<Layer>> layers = [];
        var given = new decimal[bookings.Count];
        var carried = new decimal[bookings.Count];
        var named = new decimal[bookings.Count];

        // Point 1: the oldest takings after the goods came, up to so many units, each by quantity. Returns what nobody took.
        decimal Give(int arrival, decimal quantity, decimal money, int until, decimal units)
        {
            var location = Place(bookings[arrival])!;
            var left = units;
            for (var i = arrival + 1; i < until && left > 0m; i++)
            {
                if (Leaves(i, location, until))
                {
                    // Two arrivals never name the same units: the earlier one names its own first.
                    var taken = Math.Min(left, bookings[i].Quantity - named[i]);
                    named[i] += taken;
                    given[i] += money * taken / quantity;
                    left -= taken;
                }
            }

            return money * (quantity - units + left) / quantity;
        }

        bool Leaves(int i, string location, int until) => bookings[i].What is What.Take or What.Move && bookings[i].At == location && !CameBack(i, until);

        // Goods that came back before the late cost and the change are as if they had never left.
        bool CameBack(int i, int until) => Enumerable.Range(0, Math.Min(until, bookings.Count)).Any(u => bookings[u].What == What.Undo && bookings[u].Of == i);

        // Point 3: the layer holds the last units that came; only the others can have left.
        void GiveAtFifo(int arrival, decimal quantity, decimal money)
        {
            var location = Place(bookings[arrival])!;
            decimal Came(int from) => Enumerable.Range(from, change - from).Where(i => Place(bookings[i]) == location && !CameBack(i, change)).Sum(i => bookings[i].Quantity);
            var there = Came(0) - Enumerable.Range(0, change).Where(i => Leaves(i, location, change)).Sum(i => bookings[i].Quantity);
            var counted = Math.Clamp(there - Came(arrival + 1), 0m, quantity);
            opening[location] = opening.GetValueOrDefault(location) + Give(arrival, quantity, money, change, quantity - counted);
        }

        var rest = opensAtFifo ? 0m : Give(receipt, bookings[receipt].Quantity, amount, shared, bookings[receipt].Quantity);
        for (var i = 0; i <= bookings.Count; i++)
        {
            if (i == shared)
            {
                Add(pool, bookings[receipt].At, rest);
            }

            if (i == bookings.Count)
            {
                break;
            }

            var b = bookings[i];
            switch (b.What)
            {
                case What.Other:
                    In(b.At, b.Quantity, 0m, i);
                    break;
                case What.Receipt:
                    In(b.At, b.Quantity, 0m, i);
                    if (opensAtFifo)
                    {
                        GiveAtFifo(i, b.Quantity, amount);
                    }

                    break;
                case What.Take or What.Move:
                    carried[i] = given[i] + Out(b.At, b.Quantity, i);
                    if (b.What == What.Take)
                    {
                        Add(accounts, b.To, carried[i]);
                        break;
                    }

                    In(b.To, b.Quantity, carried[i], i);
                    if (opensAtFifo && i < change && !CameBack(i, change))
                    {
                        GiveAtFifo(i, b.Quantity, carried[i]);
                    }

                    break;
                case What.Undo:
                    var taking = bookings[b.Of];
                    if (taking.What == What.Take)
                    {
                        Add(accounts, taking.To, -carried[b.Of]);
                        In(taking.At, taking.Quantity, carried[b.Of], i);
                    }
                    else
                    {
                        // What the goods that go back have on them. What was issued meanwhile keeps its own.
                        In(taking.At, taking.Quantity, Out(taking.To, taking.Quantity, i, sentBack: b.Of), i);
                    }

                    break;
                case What.Change when i == change:
                    foreach (var (location, quantity) in onHand)
                    {
                        layers[location] = [new Layer(quantity, (opensAtFifo ? opening : pool).GetValueOrDefault(location), i)];
                    }

                    pool.Clear();
                    break;
            }
        }

        foreach (var (location, open) in layers)
        {
            pool[location] = open.Sum(l => l.Money);
        }

        return pool.Concat(accounts).ToDictionary();

        void In(string location, decimal quantity, decimal money, int i)
        {
            Add(onHand, location, quantity);
            if (i > change)
            {
                (layers.TryGetValue(location, out var open) ? open : layers[location] = []).Add(new Layer(quantity, money, i));
            }
            else if (!opensAtFifo)
            {
                Add(pool, location, money);
            }
        }

        // An average item's transfer sent back takes the late part of its own line, at most what is left, and the last units all of it. A
        // FIFO item's takes its own layer first.
        decimal Out(string location, decimal quantity, int i, int? sentBack = null)
        {
            var (money, left) = (0m, quantity);
            if (i > change)
            {
                foreach (var layer in layers[location].Where(l => l.Quantity > 0m).OrderBy(l => l.Of == sentBack ? 0 : 1))
                {
                    var units = Math.Min(left, layer.Quantity);
                    var share = layer.Money * units / layer.Quantity;
                    (layer.Quantity, layer.Money, money, left) = (layer.Quantity - units, layer.Money - share, money + share, left - units);
                    if (left == 0m)
                    {
                        break;
                    }
                }
            }
            else if (!opensAtFifo)
            {
                var there = pool.GetValueOrDefault(location);
                money = sentBack is { } line && quantity < onHand[location] ? Math.Min(carried[line], there) : there * quantity / onHand[location];
                Add(pool, location, -money);
            }

            onHand[location] -= quantity;
            return money;
        }
    }

    /// <summary>Where a booking brings goods in, or null. Goods that come back are not among them: they are as if they had never left.</summary>
    private static string? Place(Booking b) => b.What switch
    {
        What.Other or What.Receipt => b.At,
        What.Move => b.To,
        _ => null,
    };

    private static void Add(Dictionary<string, decimal> to, string key, decimal money) => to[key] = to.GetValueOrDefault(key) + money;
}
