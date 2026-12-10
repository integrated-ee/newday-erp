using CsCheck;
using NewDay.Localization.EE;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec Y68 (#163: check-digit property tests for RF) and Y69 (#86: the Estonian 7-3-1 reference number): known
/// vectors, the references built from document numbers, and properties: every created reference is valid, and
/// the errors a check digit exists to catch are caught.
/// </summary>
public sealed class ReferenceSchemeTests
{
    private const string Digits = "0123456789";
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    private static readonly RfCreditorReference Rf = RfCreditorReference.Scheme;
    private static readonly EstonianReferenceNumber Ee = EstonianReferenceNumber.Scheme;

    private static Gen<string> StringOf(string chars, int min, int max) => Gen.Char[chars].Array[min, max].Select(a => new string(a));

    // --- RF (ISO 11649) ----------------------------------------------------------------------------

    [Theory]
    [InlineData("RF18539007547034")] // the ISO 11649 example
    [InlineData("RF712348231")]
    [InlineData("RF82SI1")]
    [InlineData("RF55SI2")]
    [InlineData("RF08SI10")]
    public void Y68_known_RF_references_are_valid(string reference) => Assert.True(Rf.IsValid(reference), reference);

    [Theory]
    [InlineData("RF19539007547034")] // wrong check digits
    [InlineData("RF18539007547043")] // two digits swapped
    [InlineData("RF18 5390 0754 7034")] // the printed form: validation takes the electronic form
    [InlineData("rf18539007547034")] // lower case
    [InlineData("RF1")] // no body
    [InlineData("RF18")] // no body
    [InlineData("RF00539007547034")]
    [InlineData("XX18539007547034")]
    [InlineData("RF18-539007547034")]
    [InlineData("RF840000000000000000000001")] // 26 characters, body of 22
    [InlineData("")]
    public void Y68_malformed_or_wrong_RF_references_are_invalid(string reference) => Assert.False(Rf.IsValid(reference), reference);

    [Theory]
    [InlineData("539007547034", "18")]
    [InlineData("2348231", "71")]
    [InlineData("SI1", "82")]
    [InlineData("SI2", "55")]
    public void Y68_check_digits_of_known_bodies(string body, string check) => Assert.Equal(check, RfCreditorReference.CheckDigits(body));

    [Theory]
    [InlineData("SI-1", "RF82SI1")]
    [InlineData("SI-2", "RF55SI2")]
    [InlineData("SI-10", "RF08SI10")]
    [InlineData("si-1", "RF82SI1")] // letters in upper case
    [InlineData("2026/SI-0001", null)] // computed below: letters and digits only
    public void Y68_an_RF_reference_is_built_from_the_numbers_letters_and_digits(string documentNo, string? expected)
    {
        var reference = Rf.Create(documentNo);

        if (expected is null)
        {
            Assert.Equal("RF" + RfCreditorReference.CheckDigits("2026SI0001") + "2026SI0001", reference);
        }
        else
        {
            Assert.Equal(expected, reference);
        }
    }

    [Theory]
    [InlineData("---")]
    [InlineData("")]
    [InlineData("SI-1234567890123456789012")] // body of 22: too long
    public void Y68_no_RF_reference_when_the_number_has_no_usable_body(string documentNo) => Assert.Null(Rf.Create(documentNo));

    [Fact]
    public void Y68_property_every_created_RF_reference_is_valid_and_has_the_ISO_shape() =>
        StringOf(Digits + Letters + "-/ ", 1, 30).Sample(
            no =>
            {
                var body = new string(no.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
                var reference = Rf.Create(no);
                if (body.Length is 0 or > RfCreditorReference.MaxBodyLength)
                {
                    Assert.Null(reference);
                    return;
                }

                Assert.NotNull(reference);
                Assert.Equal("RF" + RfCreditorReference.CheckDigits(body) + body, reference);
                Assert.True(reference.Length <= 25);
                Assert.True(Rf.IsValid(reference), reference);
            },
            iter: 2000);

    [Fact]
    public void Y68_property_every_single_digit_or_letter_substitution_in_an_RF_reference_is_caught() =>
        Gen.Select(StringOf(Digits + Letters, 1, 21), Gen.Int[0, 100], Gen.Int[1, 35]).Sample(
            (body, at, shift) =>
            {
                var reference = "RF" + RfCreditorReference.CheckDigits(body) + body;
                var i = 2 + (at % (reference.Length - 2)); // the check digits or the body
                var c = reference[i];
                var pool = char.IsAsciiDigit(c) ? Digits : Letters;
                var replaced = pool[(pool.IndexOf(c, StringComparison.Ordinal) + 1 + (shift % (pool.Length - 1))) % pool.Length];
                Assert.NotEqual(c, replaced);
                var wrong = reference[..i] + replaced + reference[(i + 1)..];
                Assert.False(Rf.IsValid(wrong), $"{reference} -> {wrong}");
            },
            iter: 3000);

    [Fact]
    public void Y68_property_swapping_two_different_adjacent_digits_of_an_RF_reference_is_caught() =>
        Gen.Select(StringOf(Digits, 2, 21), Gen.Int[0, 100]).Sample(
            (body, at) =>
            {
                var reference = "RF" + RfCreditorReference.CheckDigits(body) + body;
                var i = 2 + (at % (reference.Length - 3));
                if (reference[i] == reference[i + 1])
                {
                    return;
                }

                var wrong = reference[..i] + reference[i + 1] + reference[i] + reference[(i + 2)..];
                Assert.False(Rf.IsValid(wrong), $"{reference} -> {wrong}");
            },
            iter: 3000);

    // --- EE-731 (Estonian reference number) ---------------------------------------------------------

    [Theory]
    [InlineData("13")]
    [InlineData("26")]
    [InlineData("107")]
    [InlineData("1232")]
    [InlineData("1234561")]
    [InlineData("12345678901234567894")] // 20 digits, the longest
    public void Y69_known_Estonian_references_are_valid(string reference) => Assert.True(Ee.IsValid(reference), reference);

    [Theory]
    [InlineData("14")] // wrong check digit
    [InlineData("1234562")]
    [InlineData("1")] // too short
    [InlineData("12 32")] // spaces
    [InlineData(" 1232")]
    [InlineData("123A")] // a letter (bc4est skipped non-digits: defect 8)
    [InlineData("12-32")]
    [InlineData("123456789012345678901")] // 21 digits (bc4est had no cap: defect 8)
    [InlineData("")]
    [InlineData("RF82SI1")]
    public void Y69_malformed_or_wrong_Estonian_references_are_invalid(string reference) => Assert.False(Ee.IsValid(reference), reference);

    [Theory]
    [InlineData("1", '3')]
    [InlineData("2", '6')]
    [InlineData("10", '7')]
    [InlineData("123", '2')]
    [InlineData("123456", '1')]
    [InlineData("1234567890123456789", '4')]
    public void Y69_check_digits_of_known_bases(string digits, char check) => Assert.Equal(check, EstonianReferenceNumber.CheckDigit(digits));

    [Theory]
    [InlineData("SI-1", "13")]
    [InlineData("SI-2", "26")]
    [InlineData("SI-10", "107")]
    [InlineData("SI-0001", "13")] // leading zeros dropped
    [InlineData("2026/SI-123", "20261230")]
    public void Y69_an_Estonian_reference_is_built_from_the_numbers_digits(string documentNo, string expected) =>
        Assert.Equal(expected, Ee.Create(documentNo));

    [Theory]
    [InlineData("SI-")]
    [InlineData("SI-000")]
    [InlineData("SI-12345678901234567890")] // 20 digits: a base of at most 19
    public void Y69_no_Estonian_reference_when_the_number_has_no_usable_base(string documentNo) => Assert.Null(Ee.Create(documentNo));

    [Fact]
    public void Y69_property_every_created_Estonian_reference_is_valid_and_is_the_base_plus_one_check_digit() =>
        Gen.Select(Gen.Char["123456789"], StringOf(Digits, 0, 18)).Sample(
            (first, rest) =>
            {
                var digits = first + rest;
                var reference = Ee.Create("SI-" + digits);
                Assert.Equal(digits + EstonianReferenceNumber.CheckDigit(digits), reference);
                Assert.True(Ee.IsValid(reference!), reference);
                Assert.InRange(reference!.Length, 2, 20);
            },
            iter: 2000);

    [Fact]
    public void Y69_property_every_single_digit_substitution_in_an_Estonian_reference_is_caught() =>
        // Weights 7, 3 and 1 are all prime to 10, so changing any one digit changes the weighted sum mod 10.
        Gen.Select(StringOf(Digits, 1, 19), Gen.Int[0, 100], Gen.Int[1, 9]).Sample(
            (digits, at, shift) =>
            {
                var reference = digits + EstonianReferenceNumber.CheckDigit(digits);
                var i = at % reference.Length;
                var replaced = (char)('0' + ((reference[i] - '0' + shift) % 10));
                var wrong = reference[..i] + replaced + reference[(i + 1)..];
                Assert.False(Ee.IsValid(wrong), $"{reference} -> {wrong}");
            },
            iter: 3000);

    [Fact]
    public void Y69_property_the_check_digit_is_ten_minus_the_7_3_1_weighted_sum_mod_10() =>
        StringOf(Digits, 1, 19).Sample(
            digits =>
            {
                int[] weights = [7, 3, 1];
                var sum = digits.Reverse().Select((d, i) => (d - '0') * weights[i % 3]).Sum();
                Assert.Equal((char)('0' + ((10 - (sum % 10)) % 10)), EstonianReferenceNumber.CheckDigit(digits));
            },
            iter: 2000);

    // --- Normalisation ------------------------------------------------------------------------------

    [Theory]
    [InlineData("rf82 si1", "RF82SI1")]
    [InlineData(" 1 3 ", "13")]
    [InlineData("RF18\t5390 0754\n7034", "RF18539007547034")]
    [InlineData("13", "13")]
    public void References_are_compared_without_white_space_in_upper_case(string quoted, string normalized) =>
        Assert.Equal(normalized, PaymentReferences.Normalize(quoted));

    [Fact]
    public void Property_normalising_twice_changes_nothing() =>
        StringOf(Digits + Letters + "abcxyz \t-", 0, 30).Sample(
            text => Assert.Equal(PaymentReferences.Normalize(text), PaymentReferences.Normalize(PaymentReferences.Normalize(text))),
            iter: 1000);

    [Fact]
    public void The_scheme_codes_are_RF_and_EE_731() =>
        Assert.Equal(("RF", "EE-731"), (Rf.Code, Ee.Code));
}
