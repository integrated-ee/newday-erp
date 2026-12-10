using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NewDay.DemoData;

/// <summary>
/// SplitMix64 per named stream (docs/specs/demo-data.md 2.2), pinned by test vectors (DD16). Not
/// <see cref="System.Random"/>, whose algorithm may change between .NET versions.
/// </summary>
public sealed class DemoRandom
{
    private ulong _state;

    private DemoRandom(ulong state) => _state = state;

    /// <summary>
    /// A stream whose state is the first 8 bytes, little-endian, of SHA-256 of the UTF-8 text <c>{seed}\n{stream}</c>
    /// (seed in invariant decimal).
    /// </summary>
    /// <param name="seed">The run's seed.</param>
    /// <param name="stream">The stream's name, <c>{module}/{name}</c>, e.g. <c>projects/time</c>.</param>
    public static DemoRandom For(long seed, string stream)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{seed}\n{stream}")));
        return new DemoRandom(BinaryPrimitives.ReadUInt64LittleEndian(hash));
    }

    /// <summary>The next SplitMix64 value.</summary>
    public ulong NextUInt64()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>A value in [0, <paramref name="n"/>) by rejection sampling (no modulo bias); always at least one draw.</summary>
    /// <param name="n">At least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="n"/> is below 1.</exception>
    public long NextInt(long n)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(n, 1);
        var bound = (ulong)n;

        // limit = 2^64 − (2^64 mod n); 2^64 mod n = (2^64 − n) mod n in 64-bit arithmetic.
        var remainder = unchecked(0UL - bound) % bound;
        while (true)
        {
            var x = NextUInt64();
            if (remainder == 0 || x < unchecked(0UL - remainder))
            {
                return (long)(x % bound);
            }
        }
    }

    /// <summary><paramref name="min"/> + <see cref="NextInt(long)"/> of (<paramref name="max"/> − <paramref name="min"/>): a value in [min, max).</summary>
    /// <param name="min">The smallest value.</param>
    /// <param name="max">One more than the largest value; greater than <paramref name="min"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="max"/> is not greater than <paramref name="min"/>.</exception>
    public long NextInt(long min, long max)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(max, min);
        return min + NextInt(max - min);
    }

    /// <summary>
    /// Weighted choice: r = <see cref="NextInt(long)"/> of the total; the first index whose running total exceeds r.
    /// </summary>
    /// <param name="weights">Non-negative integer weights with a positive total.</param>
    /// <exception cref="ArgumentException">No weights, a negative weight, or a total of zero.</exception>
    public int Choose(params ReadOnlySpan<int> weights)
    {
        long total = 0;
        foreach (var w in weights)
        {
            if (w < 0)
            {
                throw new ArgumentException("A weight cannot be negative.", nameof(weights));
            }

            total += w;
        }

        if (total == 0)
        {
            throw new ArgumentException("The weights need a positive total.", nameof(weights));
        }

        var r = NextInt(total);
        long running = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            running += weights[i];
            if (running > r)
            {
                return i;
            }
        }

        throw new InvalidOperationException("Unreachable: the running total reaches the total.");
    }

    /// <summary>Fisher–Yates from the end: for i = n−1 down to 1, swap i with <see cref="NextInt(long)"/> of (i + 1).</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="list">The list, shuffled in place.</param>
    public void Shuffle<T>(IList<T> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        for (var i = list.Count - 1; i >= 1; i--)
        {
            var j = (int)NextInt(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
