using NewDay.Modules.Payments;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian reference number (viitenumber) as a payment reference scheme: a base of 1 to 19 digits and one
/// check digit computed with the weights 7, 3, 1 from the right, 2 to 20 digits in total, no spaces
/// (Pangaliit, "Reference number of the invoice"). The check digit is 10 minus the weighted sum mod 10, or 0 when
/// that is 10. A document's base is its number's digits without leading zeros (<c>SI-1</c> gives <c>13</c>).
/// Unlike bc4est's validator (defect 8), non-digits and more than 20 digits are refused.
/// </summary>
public sealed class EstonianReferenceNumber : IPaymentReferenceScheme
{
    /// <summary>The scheme's code in the payment setup.</summary>
    public const string SchemeCode = "EE-731";

    /// <summary>The longest base.</summary>
    public const int MaxBaseLength = 19;

    private EstonianReferenceNumber()
    {
    }

    /// <summary>The scheme.</summary>
    public static EstonianReferenceNumber Scheme { get; } = new();

    /// <inheritdoc />
    public string Code => SchemeCode;

    /// <summary>The 7-3-1 check digit of a base.</summary>
    /// <param name="digits">1 to 19 digits.</param>
    /// <exception cref="ArgumentException">The base is empty, too long or has a non-digit.</exception>
    public static char CheckDigit(string digits)
    {
        if (digits is not { Length: >= 1 and <= MaxBaseLength } || !digits.All(char.IsAsciiDigit))
        {
            throw new ArgumentException($"A 7-3-1 base is 1 to {MaxBaseLength} digits; got '{digits}'.", nameof(digits));
        }

        ReadOnlySpan<int> weights = [7, 3, 1];
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            sum += (digits[digits.Length - 1 - i] - '0') * weights[i % 3];
        }

        return (char)('0' + ((10 - (sum % 10)) % 10));
    }

    /// <inheritdoc />
    public string? Create(string documentNo)
    {
        ArgumentNullException.ThrowIfNull(documentNo);
        var digits = new string(documentNo.Where(char.IsAsciiDigit).ToArray()).TrimStart('0');
        return digits.Length is >= 1 and <= MaxBaseLength ? digits + CheckDigit(digits) : null;
    }

    /// <inheritdoc />
    public bool IsValid(string reference) =>
        reference is { Length: >= 2 and <= MaxBaseLength + 1 }
        && reference.All(char.IsAsciiDigit)
        && CheckDigit(reference[..^1]) == reference[^1];
}
