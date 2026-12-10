using CsCheck;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD16, the random half (docs/specs/demo-data.md 2.2). The vectors were computed by an independent Python script from
/// the spec's algorithm (state = first 8 bytes little-endian of SHA-256("406\nx"), SplitMix64, rejection sampling,
/// weighted choice, Fisher–Yates from the end), not by the generator. Each sequence starts from a fresh
/// <c>DemoRandom.For(406, "x")</c>; one test runs them one after another on a single stream.
/// </summary>
public sealed class DemoRandomTests
{
    private static DemoRandom X() => DemoRandom.For(406, "x");

    [Fact]
    public void DD16_NextUInt64_five_times()
    {
        var r = X();

        Assert.Equal(
            [13794240935953256032UL, 18187246495732326667UL, 15910604198317210720UL, 224777536235258980UL, 6199280423421754724UL],
            Enumerable.Range(0, 5).Select(_ => r.NextUInt64()).ToArray());
    }

    [Fact]
    public void DD16_NextInt_7_five_times()
    {
        var r = X();

        Assert.Equal([2L, 4, 2, 1, 6], Enumerable.Range(0, 5).Select(_ => r.NextInt(7)).ToArray());
    }

    [Fact]
    public void DD16_NextInt_10_20_five_times()
    {
        var r = X();

        Assert.Equal([12L, 17, 10, 10, 14], Enumerable.Range(0, 5).Select(_ => r.NextInt(10, 20)).ToArray());
    }

    [Fact]
    public void DD16_Choose_70_25_5_five_times()
    {
        var r = X();

        Assert.Equal([0, 0, 0, 1, 0], Enumerable.Range(0, 5).Select(_ => r.Choose(70, 25, 5)).ToArray());
    }

    [Fact]
    public void DD16_Shuffle_of_0_to_9()
    {
        var list = Enumerable.Range(0, 10).ToList();

        X().Shuffle(list);

        Assert.Equal([3, 4, 5, 6, 8, 9, 1, 0, 7, 2], list);
    }

    [Fact]
    public void DD16_the_five_operations_one_after_another_on_one_stream()
    {
        // The state carries across operations: every draw comes from the same SplitMix64 sequence.
        var r = X();
        _ = Enumerable.Range(0, 5).Select(_ => r.NextUInt64()).ToArray();
        var ints = Enumerable.Range(0, 5).Select(_ => r.NextInt(7)).ToArray();
        var between = Enumerable.Range(0, 5).Select(_ => r.NextInt(10, 20)).ToArray();
        var chosen = Enumerable.Range(0, 5).Select(_ => r.Choose(70, 25, 5)).ToArray();
        var list = Enumerable.Range(0, 10).ToList();
        r.Shuffle(list);

        Assert.Equal([4L, 2, 5, 3, 0], ints);
        Assert.Equal([14L, 19, 15, 12, 16], between);
        Assert.Equal([0, 1, 0, 0, 0], chosen);
        Assert.Equal([5, 0, 8, 3, 6, 2, 7, 1, 4, 9], list);
    }

    [Fact]
    public void DD16_NextInt_rejects_draws_above_the_limit_instead_of_taking_the_modulo()
    {
        // n ≈ 2^64 / 3: limit = 2^64 − (2^64 mod n) = 2n, so about a third of draws are rejected. The first five values
        // take nine draws. A plain modulo would give 1496411553480221620, 5889417113259292255, ... instead.
        const long n = 6148914691236517206;
        var r = X();

        Assert.Equal(
            [224777536235258980L, 50365732185237518, 2684030581591964099, 3997729674152768969, 5910793458122639832],
            Enumerable.Range(0, 5).Select(_ => r.NextInt(n)).ToArray());
    }

    [Fact]
    public void DD16_NextInt_1_is_zero_and_still_takes_one_draw()
    {
        // limit = 2^64 for n = 1 (and any power of two): every draw is accepted, but one is always taken.
        var r = X();

        Assert.Equal(0, r.NextInt(1));
        Assert.Equal(18187246495732326667UL, r.NextUInt64());
    }

    [Fact]
    public void DD16_the_largest_long_bound_is_accepted()
    {
        var r = X();

        var value = r.NextInt(long.MaxValue);

        Assert.InRange(value, 0, long.MaxValue - 1);
    }

    [Fact]
    public void Streams_are_independent_and_seeded_by_name()
    {
        // projects/time and the negative seed -1 are vectors of the same script.
        var time = DemoRandom.For(406, "projects/time");
        Assert.Equal([259168073795544818UL, 17533272866612892911UL], new[] { time.NextUInt64(), time.NextUInt64() });
        Assert.Equal(17930293797334701390UL, DemoRandom.For(-1, "x").NextUInt64());

        // Drawing from one stream never shifts another.
        var a = X();
        var b = DemoRandom.For(406, "bank/payers");
        var interleaved = new List<ulong>();
        for (var i = 0; i < 5; i++)
        {
            interleaved.Add(a.NextUInt64());
            _ = b.NextUInt64();
            _ = b.NextInt(3);
        }

        var alone = X();
        Assert.Equal(Enumerable.Range(0, 5).Select(_ => alone.NextUInt64()), interleaved);
    }

    [Fact]
    public void Two_instances_of_one_stream_give_the_same_sequence()
    {
        Gen.Select(Gen.Long, Gen.String[1, 30]).Sample(
            (seed, stream) =>
            {
                var a = DemoRandom.For(seed, stream);
                var b = DemoRandom.For(seed, stream);
                return Enumerable.Range(0, 20).All(_ => a.NextUInt64() == b.NextUInt64());
            },
            iter: 200);
    }

    [Fact]
    public void Bounded_draws_stay_in_range_and_a_shuffle_is_a_permutation()
    {
        Gen.Select(Gen.Long, Gen.Long[-1_000_000, 1_000_000], Gen.Long[1, 1_000_000], Gen.Int[0, 60]).Sample(
            (seed, min, width, count) =>
            {
                var r = DemoRandom.For(seed, "range");
                var inRange = Enumerable.Range(0, 50).All(_ => r.NextInt(min, min + width) is var v && v >= min && v < min + width);
                var list = Enumerable.Range(0, count).ToList();
                r.Shuffle(list);
                return inRange && list.Order().SequenceEqual(Enumerable.Range(0, count));
            },
            iter: 300);
    }

    [Fact]
    public void Choose_never_picks_a_zero_weight_and_follows_the_weights()
    {
        var r = DemoRandom.For(406, "choose");
        Assert.All(Enumerable.Range(0, 200), _ => Assert.Equal(1, r.Choose(0, 1, 0)));

        var counts = new int[3];
        for (var i = 0; i < 20_000; i++)
        {
            counts[r.Choose(70, 25, 5)]++;
        }

        Assert.InRange(counts[0], 13_600, 14_400);
        Assert.InRange(counts[1], 4_600, 5_400);
        Assert.InRange(counts[2], 800, 1_200);
    }

    [Fact]
    public void Invalid_bounds_and_weights_are_refused()
    {
        var r = X();

        Assert.Throws<ArgumentOutOfRangeException>(() => r.NextInt(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.NextInt(-7));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.NextInt(5, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => r.NextInt(6, 5));
        Assert.ThrowsAny<ArgumentException>(() => r.Choose());
        Assert.ThrowsAny<ArgumentException>(() => r.Choose(-1, 2));
        Assert.ThrowsAny<ArgumentException>(() => r.Choose(0, 0));
    }
}
