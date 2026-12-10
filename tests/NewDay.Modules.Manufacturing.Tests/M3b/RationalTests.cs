using System.Numerics;
using CsCheck;
using R = NewDay.Modules.Manufacturing.Rational;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The cycle settlement's exact arithmetic, <c>NewDay.Modules.Manufacturing.Rational</c> (decision 67; code review of #531,
/// erratum E80): reduced with a positive denominator, sign, <c>Round</c> half away from zero for negatives too, <c>Parse</c>
/// round-trips <c>ToString</c>, division by zero is refused, <c>default</c> behaves as zero, and <c>Solve</c> is exact.
/// Checked against the test oracle <see cref="Q"/>. <c>Rational</c> is internal; the tests see it through InternalsVisibleTo.
/// </summary>
public sealed class RationalTests
{
    private static R New(BigInteger n, BigInteger d) => new(n, d);

    [Theory]
    [InlineData(6, 4, "3/2")]
    [InlineData(-6, 4, "-3/2")]
    [InlineData(6, -4, "-3/2")]
    [InlineData(-6, -4, "3/2")]
    [InlineData(0, -7, "0/1")]
    [InlineData(10, 5, "2/1")]
    public void It_is_reduced_with_a_positive_denominator(long n, long d, string expected)
    {
        var r = New(n, d);
        Assert.Equal(expected, r.ToString());
        Assert.True(r.Denominator > 0);
        Assert.Equal(BigInteger.One, BigInteger.GreatestCommonDivisor(r.Numerator, r.Denominator));
        Assert.Equal(Math.Sign(n) * Math.Sign(d), r.Sign);
    }

    [Theory]
    [InlineData("5/2", 0, "3")]
    [InlineData("-5/2", 0, "-3")]
    [InlineData("-1/200", 2, "-0.01")]
    [InlineData("1/200", 2, "0.01")]
    [InlineData("-1/201", 2, "0.00")]
    [InlineData("-35/2", 6, "-17.5")]
    [InlineData("-7/10", 6, "-0.7")]
    [InlineData("13/6", 6, "2.166667")]
    [InlineData("-13/6", 6, "-2.166667")]
    [InlineData("-13/6", 2, "-2.17")]
    public void Round_is_half_away_from_zero_also_for_negatives(string value, int decimals, string expected) =>
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), R.Parse(value).Round(decimals));

    [Theory]
    [InlineData("23/10")]
    [InlineData("-35/2")]
    [InlineData("0/1")]
    [InlineData("7")]
    [InlineData("-7")]
    [InlineData("319/590")]
    public void Parse_reads_its_own_text_and_a_bare_integer(string text)
    {
        var r = R.Parse(text);
        Assert.Equal(r, R.Parse(r.ToString()));
        Assert.Equal(Q.Parse(text).ToString(), r.ToString());
    }

    [Fact]
    public void Parse_reduces_what_it_reads() => Assert.Equal("3/2", R.Parse("6/4").ToString());

    [Fact]
    public void Division_by_zero_is_refused()
    {
        Assert.Throws<DivideByZeroException>(() => New(1, 0));
        Assert.Throws<DivideByZeroException>(() => R.Parse("1/0"));
        Assert.Throws<DivideByZeroException>(() => R.Parse("3/2") / R.Zero);
        Assert.Throws<DivideByZeroException>(() => R.Parse("3/2") / default(R));
    }

    [Fact]
    public void Default_behaves_as_zero()
    {
        var d = default(R);
        Assert.True(d.IsZero);
        Assert.Equal(0, d.Sign);
        Assert.Equal("0/1", d.ToString());
        Assert.Equal(0m, d.Round(2));
        Assert.Equal(R.Zero, d);
        Assert.Equal(R.Parse("3/2"), d + R.Parse("3/2"));
        Assert.Equal(R.Parse("-3/2"), d - R.Parse("3/2"));
        Assert.Equal(R.Zero, d * R.Parse("3/2"));
        Assert.Equal(R.Zero, d / R.Parse("3/2"));
        Assert.Equal(R.Zero, -d);
        Assert.True(d < R.Parse("1/1000000") && d > R.Parse("-1/1000000"));
        Assert.Equal(R.Zero.GetHashCode(), d.GetHashCode());
    }

    [Fact]
    public void Of_is_the_exact_value_of_a_decimal()
    {
        Assert.Equal("23/10", R.Of(2.30m).ToString());
        Assert.Equal("-1/8", R.Of(-0.125m).ToString());
        Assert.Equal("0/1", R.Of(0.000m).ToString());
        Assert.Equal("79228162514264337593543950335/1", R.Of(decimal.MaxValue).ToString());
    }

    [Fact]
    public void Solve_returns_null_for_a_singular_system_and_the_exact_solution_otherwise()
    {
        // MF217: 100 c_S = 100 c_SP and 100 c_SP = 100 c_S has no unique solution.
        Assert.Null(R.Solve(new[,] { { R.Parse("100"), R.Parse("-100") }, { R.Parse("-100"), R.Parse("100") } }, [R.Zero, R.Zero]));

        // MF212: 180 c_S − 80 c_SP = 230.00 and −144 c_S + 144 c_SP = 0 gives 23/10 for both.
        var x = R.Solve(new[,] { { R.Parse("180"), R.Parse("-80") }, { R.Parse("-144"), R.Parse("144") } }, [R.Parse("230"), R.Zero]);
        Assert.NotNull(x);
        Assert.Equal(new[] { "23/10", "23/10" }, x!.Select(v => v.ToString()).ToArray());

        // A zero first pivot needs a row swap: 0 a + 1 b = 2, 3 a + 0 b = 1.
        var swapped = R.Solve(new[,] { { R.Zero, R.Parse("1") }, { R.Parse("3"), R.Zero } }, [R.Parse("2"), R.Parse("1")]);
        Assert.Equal(new[] { "1/3", "2/1" }, swapped!.Select(v => v.ToString()).ToArray());
    }

    // --- properties ---------------------------------------------------------------------------------------------------------

    private static readonly Gen<(long N, long D)> Fractions =
        Gen.Select(Gen.Long[-1_000_000_000_000, 1_000_000_000_000], Gen.Long[1, 1_000_000_000].SelectMany(d => Gen.Bool.Select(neg => neg ? -d : d)));

    [Fact]
    public void Property_every_value_is_reduced_and_agrees_with_the_oracle()
    {
        Fractions.Sample(f =>
        {
            var r = New(f.N, f.D);
            var q = new Q(f.N, f.D);
            Assert.True(r.Denominator > 0);
            Assert.True(BigInteger.GreatestCommonDivisor(r.Numerator, r.Denominator).IsOne);
            Assert.Equal(q.ToString(), r.ToString());
            Assert.Equal(q.Sign, r.Sign);
            Assert.Equal(r, R.Parse(r.ToString()));
        }, iter: 2000, threads: 1);
    }

    [Fact]
    public void Property_arithmetic_is_exact()
    {
        Gen.Select(Fractions, Fractions, Fractions).Sample(t =>
        {
            var (a, b, c) = (New(t.Item1.N, t.Item1.D), New(t.Item2.N, t.Item2.D), New(t.Item3.N, t.Item3.D));
            Assert.Equal(a, a + b - b);
            Assert.Equal(b + a, a + b);
            Assert.Equal((a * c) + (b * c), (a + b) * c);
            Assert.Equal(R.Zero, a + -a);
            if (!b.IsZero)
            {
                Assert.Equal(a, a * b / b);
            }

            Assert.Equal((new Q(t.Item1.N, t.Item1.D) * new Q(t.Item2.N, t.Item2.D)).ToString(), (a * b).ToString());
            Assert.Equal((a - b).Sign < 0, a < b);
            Assert.Equal((a - b).Sign >= 0, a >= b);
        }, iter: 1000, threads: 1);
    }

    [Fact]
    public void Property_round_is_symmetric_half_away_from_zero_and_agrees_with_the_oracle()
    {
        Gen.Select(Fractions, Gen.Int[0, 6]).Sample(t =>
        {
            var r = New(t.Item1.N, t.Item1.D);
            var q = new Q(t.Item1.N, t.Item1.D);
            Assert.Equal(q.Round(t.Item2), r.Round(t.Item2));
            Assert.Equal(-r.Round(t.Item2), (-r).Round(t.Item2));
            // Within half a unit of the last place, and never closer to zero than an exact half.
            var error = R.Of(r.Round(t.Item2)) - r;
            var half = New(1, 2 * (long)Math.Pow(10, t.Item2));
            Assert.True(error <= half && error >= -half);
        }, iter: 2000, threads: 1);
    }

    [Fact]
    public void Property_solve_is_exact_and_independent_of_row_order()
    {
        var cell = Gen.Int[-50, 50];
        Gen.Int[1, 4].SelectMany(n => Gen.Select(cell.Array[n * n], cell.Array[n], Gen.Int[0, 23]).Select(t => (n, t.Item1, t.Item2, t.Item3))).Sample(t =>
        {
            var (n, cells, ks, rotate) = t;
            var m = new R[n, n];
            var q = new Q[n, n];
            for (var i = 0; i < n; i++)
            {
                for (var j = 0; j < n; j++)
                {
                    m[i, j] = New(cells[(i * n) + j], 1);
                    q[i, j] = new Q(cells[(i * n) + j], 1);
                }
            }

            var k = ks.Select(v => New(v, 1)).ToArray();
            var x = R.Solve(m, k);
            var oracle = Q.Solve(q, [.. ks.Select(v => new Q(v, 1))]);
            Assert.Equal(oracle is null, x is null);
            if (x is null)
            {
                return;
            }

            Assert.Equal(oracle!.Select(v => v.ToString()), x.Select(v => v.ToString()));
            for (var i = 0; i < n; i++)
            {
                var sum = R.Zero;
                for (var j = 0; j < n; j++)
                {
                    sum += m[i, j] * x[j];
                }

                Assert.Equal(k[i], sum);
            }

            // The same equations in another order have the same solution.
            var shift = rotate % n;
            var m2 = new R[n, n];
            var k2 = new R[n];
            for (var i = 0; i < n; i++)
            {
                k2[i] = k[(i + shift) % n];
                for (var j = 0; j < n; j++)
                {
                    m2[i, j] = m[(i + shift) % n, j];
                }
            }

            Assert.Equal(x.Select(v => v.ToString()), R.Solve(m2, k2)!.Select(v => v.ToString()));
        }, iter: 500, threads: 1);
    }
}
