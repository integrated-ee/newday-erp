using System.Globalization;
using System.Numerics;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// An exact fraction of two big integers, always reduced with a positive denominator (the cycle settlement's arithmetic,
/// decision 67: no floating point and no tolerance). Written here rather than taken from a library: the few operations the
/// settlement needs fit in this type, and no rational library on the allowed licences is maintained for .NET 10.
/// </summary>
internal readonly record struct Rational
{
    public Rational(BigInteger numerator, BigInteger denominator)
    {
        if (denominator.IsZero)
        {
            throw new DivideByZeroException();
        }

        if (denominator.Sign < 0)
        {
            numerator = -numerator;
            denominator = -denominator;
        }

        var gcd = BigInteger.GreatestCommonDivisor(numerator, denominator);
        Numerator = gcd.IsZero || gcd.IsOne ? numerator : numerator / gcd;
        _denominator = gcd.IsZero || gcd.IsOne ? denominator : denominator / gcd;
    }

    /// <summary>The stored denominator; zero only in <c>default(Rational)</c>, which reads as 0/1.</summary>
    private readonly BigInteger _denominator;

    public BigInteger Numerator { get; }

    /// <summary>Always positive: <c>default(Rational)</c> is zero (0/1), so an unset element of an array is safe.</summary>
    public BigInteger Denominator => _denominator.IsZero ? BigInteger.One : _denominator;

    public bool Equals(Rational other) => Numerator == other.Numerator && Denominator == other.Denominator;

    public override int GetHashCode() => HashCode.Combine(Numerator, Denominator);

    public static Rational Zero => new(BigInteger.Zero, BigInteger.One);

    public bool IsZero => Numerator.IsZero;

    public int Sign => Numerator.Sign;

    /// <summary>The exact value of a decimal.</summary>
    public static Rational Of(decimal value)
    {
        var bits = decimal.GetBits(value);
        var scale = (bits[3] >> 16) & 0xFF;
        var magnitude = new BigInteger((uint)bits[0]) | (new BigInteger((uint)bits[1]) << 32) | (new BigInteger((uint)bits[2]) << 64);
        return new Rational(value < 0 ? -magnitude : magnitude, BigInteger.Pow(10, scale));
    }

    /// <summary>Parses <c>n/d</c> or <c>n</c>.</summary>
    public static Rational Parse(string text)
    {
        var parts = (text ?? "0").Split('/');
        return parts.Length == 1
            ? new Rational(BigInteger.Parse(parts[0], CultureInfo.InvariantCulture), BigInteger.One)
            : new Rational(BigInteger.Parse(parts[0], CultureInfo.InvariantCulture), BigInteger.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    public static Rational operator +(Rational a, Rational b) => new((a.Numerator * b.Denominator) + (b.Numerator * a.Denominator), a.Denominator * b.Denominator);

    public static Rational operator -(Rational a, Rational b) => new((a.Numerator * b.Denominator) - (b.Numerator * a.Denominator), a.Denominator * b.Denominator);

    public static Rational operator -(Rational a) => new(-a.Numerator, a.Denominator);

    public static Rational operator *(Rational a, Rational b) => new(a.Numerator * b.Numerator, a.Denominator * b.Denominator);

    public static Rational operator /(Rational a, Rational b) => new(a.Numerator * b.Denominator, a.Denominator * b.Numerator);

    public static bool operator <(Rational a, Rational b) => (a - b).Sign < 0;

    public static bool operator >(Rational a, Rational b) => (a - b).Sign > 0;

    public static bool operator <=(Rational a, Rational b) => (a - b).Sign <= 0;

    public static bool operator >=(Rational a, Rational b) => (a - b).Sign >= 0;

    /// <summary>Rounded to <paramref name="decimals"/> places, half away from zero (the ledger's rounding).</summary>
    public decimal Round(int decimals)
    {
        var scale = BigInteger.Pow(10, decimals);
        var scaled = Numerator * scale;
        var quotient = BigInteger.DivRem(BigInteger.Abs(scaled), Denominator, out var remainder);
        if (remainder * 2 >= Denominator)
        {
            quotient += 1;
        }

        var signed = scaled.Sign < 0 ? -quotient : quotient;
        return (decimal)signed / (decimal)scale;
    }

    /// <summary><c>n/d</c>, reduced; an integer as <c>n/1</c>.</summary>
    public override string ToString() =>
        Numerator.ToString(CultureInfo.InvariantCulture) + "/" + Denominator.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Solves M × x = k by Gauss–Jordan elimination, pivoting on the first non-zero row in order; null when M is singular.
    /// </summary>
    public static Rational[]? Solve(Rational[,] m, Rational[] k)
    {
        ArgumentNullException.ThrowIfNull(m);
        ArgumentNullException.ThrowIfNull(k);
        var n = k.Length;
        var a = new Rational[n, n + 1];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                a[i, j] = m[i, j];
            }

            a[i, n] = k[i];
        }

        for (var col = 0; col < n; col++)
        {
            var pivot = -1;
            for (var row = col; row < n; row++)
            {
                if (!a[row, col].IsZero)
                {
                    pivot = row;
                    break;
                }
            }

            if (pivot < 0)
            {
                return null;
            }

            for (var j = 0; j <= n; j++)
            {
                (a[col, j], a[pivot, j]) = (a[pivot, j], a[col, j]);
            }

            for (var row = 0; row < n; row++)
            {
                if (row == col || a[row, col].IsZero)
                {
                    continue;
                }

                var factor = a[row, col] / a[col, col];
                for (var j = col; j <= n; j++)
                {
                    a[row, j] -= factor * a[col, j];
                }
            }
        }

        var x = new Rational[n];
        for (var i = 0; i < n; i++)
        {
            x[i] = a[i, n] / a[i, i];
        }

        return x;
    }
}
