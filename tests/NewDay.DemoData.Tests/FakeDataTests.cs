using System.Numerics;
using System.Text.RegularExpressions;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD50 and DD51 on the small run's plan log (docs/specs/demo-data.md 5): the commands as the engine decided them,
/// before sealing; the same checks run on the standard run (StandardRunTests). The check-digit rules are written here from section 5.2.
/// </summary>
[Collection(SmallRunGroup.Name)]
public sealed partial class FakeDataTests(SmallRunFixture fixture)
{
    private PlanLog Log => fixture.Run.AssertComplete().Log;

    [Fact]
    public void DD50_every_person_s_name_comes_from_the_repository_lists() => FakeDataChecks.Names(Log);

    [Fact]
    public void DD50_every_e_mail_is_at_example_com_every_phone_is_in_the_reserved_999_range_and_no_field_holds_a_personal_code() =>
        FakeDataChecks.ContactFields(Log);

    [Fact]
    public void DD51_every_Estonian_registry_code_is_199_with_the_correct_check_digit_plus_one() => FakeDataChecks.RegistryCodes(Log);

    [Fact]
    public void DD51_every_VAT_number_has_a_wrong_check_digit_in_its_country_s_format() => FakeDataChecks.VatNumbers(Log);

    [Fact]
    public void DD51_every_IBAN_is_Estonian_at_bank_code_99_with_valid_check_digits() => FakeDataChecks.Ibans(Log);

    [Fact]
    public void DD51_identifiers_are_unique_within_the_company() => FakeDataChecks.Unique(Log);

    /// <summary>The Estonian registry code check digit: weights 1–7, then 3–9; a remainder of 10 twice gives 0.</summary>
    internal static int RegistryCheck(string code)
    {
        var r = Enumerable.Range(0, 7).Sum(i => (code[i] - '0') * (i + 1)) % 11;
        if (r == 10)
        {
            r = Enumerable.Range(0, 7).Sum(i => (code[i] - '0') * (i + 3)) % 11;
        }

        return r == 10 ? 0 : r;
    }

    /// <summary>The Estonian VAT number check digit over 8 digits: weights 3, 7, 1, 3, 7, 1, 3, 7; (10 − sum mod 10) mod 10.</summary>
    internal static int EstonianVatCheck(string eight)
    {
        int[] w = [3, 7, 1, 3, 7, 1, 3, 7];
        return (10 - (Enumerable.Range(0, 8).Sum(i => (eight[i] - '0') * w[i]) % 10)) % 10;
    }

    /// <summary>Finnish VAT (Y-tunnus) mod-11: weights 7, 9, 10, 5, 8, 4, 2; remainder 0 → 0, 1 → no valid digit, else 11 − r.</summary>
    internal static bool FinnishVatValid(string eight)
    {
        int[] w = [7, 9, 10, 5, 8, 4, 2];
        var r = Enumerable.Range(0, 7).Sum(i => (eight[i] - '0') * w[i]) % 11;
        return r != 1 && (r == 0 ? 0 : 11 - r) == eight[7] - '0';
    }

    internal static bool Luhn(string digits)
    {
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i] - '0';
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
        }

        return sum % 10 == 0;
    }

    /// <summary>ISO 13616: move the first four characters to the end, letters to numbers, mod 97.</summary>
    internal static int Mod97(string iban)
    {
        var moved = iban[4..] + iban[..4];
        var digits = string.Concat(moved.Select(ch => char.IsAsciiDigit(ch) ? ch.ToString() : (ch - 'A' + 10).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return (int)(BigInteger.Parse(digits, System.Globalization.CultureInfo.InvariantCulture) % 97);
    }

    /// <summary>An Estonian personal identification code: 11 digits, first 1–6, valid mod-11 check digit.</summary>
    internal static bool IsPersonalCode(string s)
    {
        if (s.Length != 11 || s[0] < '1' || s[0] > '6')
        {
            return false;
        }

        int[] w1 = [1, 2, 3, 4, 5, 6, 7, 8, 9, 1];
        int[] w2 = [3, 4, 5, 6, 7, 8, 9, 1, 2, 3];
        var r = Enumerable.Range(0, 10).Sum(i => (s[i] - '0') * w1[i]) % 11;
        if (r == 10)
        {
            r = Enumerable.Range(0, 10).Sum(i => (s[i] - '0') * w2[i]) % 11;
            r = r == 10 ? 0 : r;
        }

        return r == s[10] - '0';
    }

    internal static Regex PhonePattern => Phone();

    internal static Regex ElevenDigits => Elevens();

    [GeneratedRegex(@"^\+999 0000 [0-9]{4}$")]
    private static partial Regex Phone();

    [GeneratedRegex(@"(?<![0-9])[0-9]{11}(?![0-9])")]
    private static partial Regex Elevens();
}

/// <summary>DD50 and DD51 over any run's plan log (the small run on <c>memory</c>, the standard run on <c>local</c>).</summary>
internal static class FakeDataChecks
{
    public static void Names(PlanLog log)
    {
        Assert.True(DemoNameLists.FirstNames.Count >= 40 && DemoNameLists.Surnames.Count >= 40, "The name lists are too short for a 40-person company.");
        var people = log.CommandsNamed("resource.create").Select(c => c.Str("name"))
            .Concat(log.CommandsNamed("contact.create").Where(c => c.Str("kind") == "person").Select(c => c.Str("name")))
            .ToArray();
        Assert.NotEmpty(people);
        Assert.All(people, name =>
        {
            var space = name.LastIndexOf(' ');
            Assert.True(space > 0, $"'{name}' is not a first name and a surname.");
            Assert.Contains(name[..space], DemoNameLists.FirstNames);
            Assert.Contains(name[(space + 1)..], DemoNameLists.Surnames);
        });
    }

    public static void ContactFields(PlanLog log)
    {
        var all = log.Commands.Select(c => c.Json).ToArray();
        var emails = all.SelectMany(j => j.Find("email")).ToArray();
        var phones = all.SelectMany(j => j.Find("phone", "phoneNumber")).ToArray();
        var names = all.SelectMany(j => j.Find("name", "contactName")).ToArray();
        Assert.NotEmpty(emails);
        Assert.NotEmpty(phones);
        Assert.All(emails, e => Assert.EndsWith("@example.com", e, StringComparison.Ordinal));
        Assert.All(phones, p => Assert.Matches(FakeDataTests.PhonePattern, p));
        Assert.All(emails.Concat(phones).Concat(names), v => Assert.DoesNotContain(FakeDataTests.ElevenDigits.Matches(v), m => FakeDataTests.IsPersonalCode(m.Value)));
    }

    public static void RegistryCodes(PlanLog log)
    {
        var codes = PartyCodes(log).Select(c => c.Code).Where(c => c.Length == 8 && c.All(char.IsAsciiDigit)).ToArray();
        Assert.NotEmpty(codes);
        Assert.All(codes, code =>
        {
            Assert.StartsWith("199", code, StringComparison.Ordinal);
            Assert.Equal((FakeDataTests.RegistryCheck(code) + 1) % 10, code[7] - '0');
        });
    }

    public static void VatNumbers(PlanLog log)
    {
        var vat = log.Commands.SelectMany(c => c.Json.Find("vatNumber")).Distinct().ToArray();
        Assert.Contains(vat, v => v.StartsWith("EE", StringComparison.Ordinal));
        Assert.Contains(vat, v => !v.StartsWith("EE", StringComparison.Ordinal));
        Assert.All(vat, v =>
        {
            switch (v[..2])
            {
                case "EE":
                    Assert.Matches("^EE199[0-9]{6}$", v);
                    Assert.Equal((FakeDataTests.EstonianVatCheck(v[2..10]) + 1) % 10, v[10] - '0');
                    break;
                case "FI":
                    Assert.Matches("^FI[0-9]{8}$", v);
                    Assert.False(FakeDataTests.FinnishVatValid(v[2..]), $"{v} has a valid check digit.");
                    break;
                case "LV":
                    Assert.Matches("^LV[0-9]{11}$", v);
                    break;
                case "SE":
                    Assert.Matches("^SE[0-9]{10}01$", v);
                    Assert.False(FakeDataTests.Luhn(v[2..12]), $"{v} has a valid check digit.");
                    break;
                default:
                    Assert.Fail($"{v}: only Estonian, Finnish, Latvian and Swedish VAT numbers are generated.");
                    break;
            }
        });
    }

    public static void Ibans(PlanLog log)
    {
        var ibans = log.Commands.SelectMany(c => c.Json.Find("iban", "counterpartyIban")).Distinct().ToArray();
        Assert.NotEmpty(ibans);
        Assert.All(ibans, iban =>
        {
            Assert.Matches("^EE[0-9]{18}$", iban);
            Assert.Equal("99", iban[4..6]);
            Assert.Equal(1, FakeDataTests.Mod97(iban));
        });
    }

    public static void Unique(PlanLog log)
    {
        var codes = PartyCodes(log).ToArray();
        Assert.Equal(codes.Length, codes.Select(c => c.Code).Distinct().Count());

        var vat = log.Commands.Where(c => c.Name is "customer.create" or "vendor.create").SelectMany(c => c.Json.Find("vatNumber"))
            .Concat(log.CommandsNamed("company.set-details").SelectMany(c => c.Find("vatNumber")).Distinct())
            .ToArray();
        Assert.Equal(vat.Length, vat.Distinct().Count());

        var ibans = log.Commands.Where(c => c.Name == "vendor.request-bank-account-change")
            .GroupBy(c => c.Json.Id("vendorId"))
            .Select(g => g.SelectMany(c => c.Json.Find("iban")).Distinct().ToArray())
            .Append(log.CommandsNamed("bank-account.create").Select(c => c.Str("iban")).ToArray())
            .ToArray();
        var flat = ibans.SelectMany(x => x).ToArray();
        Assert.Equal(flat.Length, flat.Distinct().Count());
    }

    /// <summary>One registration number per party: the company and every customer and vendor.</summary>
    private static IEnumerable<(string Party, string Code)> PartyCodes(PlanLog log) =>
        log.CommandsNamed("company.create").Select(c => ("company", c.Str("registrationNo")))
            .Concat(log.CommandsNamed("customer.create").Where(c => c.Has("registrationNumber")).Select(c => ($"customer {c.Id("customerId")}", c.Str("registrationNumber"))))
            .Concat(log.CommandsNamed("vendor.create").Where(c => c.Has("registrationNumber")).Select(c => ($"vendor {c.Id("vendorId")}", c.Str("registrationNumber"))));
}

/// <summary>The check-digit helpers of <see cref="FakeDataTests"/> against known valid numbers.</summary>
public sealed class CheckDigitTests
{
    [Fact]
    public void The_check_digit_helpers_match_known_values()
    {
        // Known valid numbers, so the helpers above are not themselves wrong: registry code 10137319 (check 9),
        // Estonian VAT EE100931558 (check 8), the Estonian personal code 37605030299, Luhn 79927398713, IBAN GB82WEST12345698765432.
        Assert.Equal(9, FakeDataTests.RegistryCheck("10137319"));
        Assert.Equal(8, FakeDataTests.EstonianVatCheck("10093155"));
        Assert.True(FakeDataTests.IsPersonalCode("37605030299"));
        Assert.False(FakeDataTests.IsPersonalCode("37605030298"));
        Assert.True(FakeDataTests.Luhn("79927398713"));
        Assert.Equal(1, FakeDataTests.Mod97("GB82WEST12345698765432"));
    }
}
