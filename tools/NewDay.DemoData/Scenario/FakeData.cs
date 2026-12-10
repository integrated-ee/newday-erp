using System.Globalization;
using System.Numerics;

namespace NewDay.DemoData;

/// <summary>
/// Fake identifiers and contact data (docs/specs/demo-data.md 5): valid in format, clearly not real. Registry codes start
/// with 199 and carry the correct check digit plus one; VAT numbers have a wrong check digit in their country's format;
/// IBANs are Estonian at the unassigned bank code 99 with valid check digits; phones are in the reserved +999 range;
/// e-mails are at example.com. Every value is drawn from one random stream and kept unique within the run.
/// </summary>
internal sealed class FakeData(DemoRandom random)
{
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);
    private int _phone;

    /// <summary>An Estonian registry code: 199, four digits, the correct check digit plus one (mod 10).</summary>
    public string RegistryCode() => Unique(() =>
    {
        var seven = "199" + Digits(4);
        return seven + ((RegistryCheck(seven) + 1) % 10).ToString(CultureInfo.InvariantCulture);
    });

    /// <summary>An Estonian VAT number: EE199, five digits, the correct check digit plus one (mod 10).</summary>
    public string EstonianVat() => Unique(() =>
    {
        var eight = "199" + Digits(5);
        return "EE" + eight + ((EstonianVatCheck(eight) + 1) % 10).ToString(CultureInfo.InvariantCulture);
    });

    /// <summary>A Finnish VAT number (FI and eight digits) whose mod-11 check digit is wrong.</summary>
    public string FinnishVat() => Unique(() =>
    {
        var seven = Digits(7);
        int[] w = [7, 9, 10, 5, 8, 4, 2];
        var r = Enumerable.Range(0, 7).Sum(i => (seven[i] - '0') * w[i]) % 11;
        var valid = r == 0 ? 0 : 11 - r;
        var digit = r == 1 ? (int)random.NextInt(10) : (valid + 1) % 10;
        return "FI" + seven + digit.ToString(CultureInfo.InvariantCulture);
    });

    /// <summary>A Swedish VAT number (SE, ten digits failing Luhn, 01).</summary>
    public string SwedishVat() => Unique(() =>
    {
        var nine = "55" + Digits(7);
        var check = LuhnCheck(nine);
        return "SE" + nine + ((check + 1) % 10).ToString(CultureInfo.InvariantCulture) + "01";
    });

    /// <summary>A Latvian VAT number: LV and eleven digits, starting with 4 like a company code.</summary>
    public string LatvianVat() => Unique(() => "LV4" + Digits(10));

    /// <summary>An Estonian IBAN at bank code 99 with valid ISO 13616 check digits.</summary>
    public string Iban() => Unique(() =>
    {
        var bban = "99" + Digits(14);
        var digits = bban + "1414" + "00";
        var check = 98 - (int)(BigInteger.Parse(digits, CultureInfo.InvariantCulture) % 97);
        return "EE" + check.ToString("00", CultureInfo.InvariantCulture) + bban;
    });

    /// <summary>A phone number in the reserved range: +999 0000 NNNN, unique in the run.</summary>
    public string Phone()
    {
        _phone++;
        return string.Create(CultureInfo.InvariantCulture, $"+999 0000 {_phone:0000}");
    }

    /// <summary>An e-mail address at example.com.</summary>
    public string Email(string local) => Unique(() => Slug(local) + "@example.com", Slug(local) + "@example.com");

    /// <summary>The ASCII slug of a name, for e-mail addresses.</summary>
    public static string Slug(string name)
    {
        var map = new Dictionary<char, string> { ['õ'] = "o", ['ä'] = "a", ['ö'] = "o", ['ü'] = "u", ['š'] = "s", ['ž'] = "z" };
        var chars = name.ToLowerInvariant().Select(ch => map.TryGetValue(ch, out var s) ? s : char.IsAsciiLetterOrDigit(ch) ? ch.ToString() : ".");
        var slug = string.Concat(chars);
        while (slug.Contains("..", StringComparison.Ordinal))
        {
            slug = slug.Replace("..", ".", StringComparison.Ordinal);
        }

        return slug.Trim('.');
    }

    private string Unique(Func<string> next, string? fixedValue = null)
    {
        for (var i = 0; i < 1000; i++)
        {
            var value = fixedValue is null ? next() : i == 0 ? fixedValue : $"{fixedValue[..fixedValue.IndexOf('@', StringComparison.Ordinal)]}{i + 1}@example.com";
            if (_used.Add(value))
            {
                return value;
            }
        }

        throw new InvalidOperationException("No unique fake value left.");
    }

    private string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => random.NextInt(10).ToString(CultureInfo.InvariantCulture)));

    /// <summary>Whether a registry code is in the fake range of 5.2: 199, four digits, the correct check digit plus one (mod 10).</summary>
    public static bool IsFakeRegistryCode(string? code) =>
        code is { Length: 8 }
        && code.StartsWith("199", StringComparison.Ordinal)
        && code.All(char.IsAsciiDigit)
        && code[7] - '0' == (RegistryCheck(code[..7]) + 1) % 10;

    private static int RegistryCheck(string seven)
    {
        var r = Enumerable.Range(0, 7).Sum(i => (seven[i] - '0') * (i + 1)) % 11;
        if (r == 10)
        {
            r = Enumerable.Range(0, 7).Sum(i => (seven[i] - '0') * (i + 3)) % 11;
        }

        return r == 10 ? 0 : r;
    }

    private static int EstonianVatCheck(string eight)
    {
        int[] w = [3, 7, 1, 3, 7, 1, 3, 7];
        return (10 - (Enumerable.Range(0, 8).Sum(i => (eight[i] - '0') * w[i]) % 10)) % 10;
    }

    private static int LuhnCheck(string payload)
    {
        var sum = 0;
        for (var i = 0; i < payload.Length; i++)
        {
            var d = payload[payload.Length - 1 - i] - '0';
            if (i % 2 == 0)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
        }

        return (10 - (sum % 10)) % 10;
    }
}
