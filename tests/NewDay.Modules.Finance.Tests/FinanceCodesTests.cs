namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// FinanceCodes.IsValid: codes become parts of stream keys, so anything outside the documented
/// format (1–20 of A–Z, 0–9, '.', '-', '_', starting with a letter or digit) must be rejected,
/// including a trailing newline that a lenient regular expression would let through.
/// </summary>
public sealed class FinanceCodesTests
{
    [Theory]
    [InlineData("1200")]
    [InlineData("STD-1")]
    [InlineData("A.B_C")]
    [InlineData("ABCDEFGHIJ0123456789")]
    public void Well_formed_codes_are_valid(string code) => Assert.True(FinanceCodes.IsValid(code));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("lower")]
    [InlineData("1200\n")]
    [InlineData("A/B")]
    [InlineData("A:B")]
    [InlineData("A B")]
    [InlineData("-1")]
    [InlineData("ABCDEFGHIJ01234567890")]
    public void Malformed_codes_are_invalid(string? code) => Assert.False(FinanceCodes.IsValid(code));
}
