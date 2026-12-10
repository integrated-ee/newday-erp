using System.Globalization;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Modules.Payments;

/// <summary>
/// A payment reference scheme: how a company's sales invoices are referenced so that a payment can be
/// matched to them, and how a reference is checked. Pure. The core ships ISO 11649 (<see cref="RfCreditorReference"/>);
/// a localization module adds its national scheme through <see cref="PaymentReferences.Schemes"/>.
/// </summary>
public interface IPaymentReferenceScheme
{
    /// <summary>The scheme's code, e.g. <c>RF</c>; what <see cref="SetPaymentSetup.ReferenceScheme"/> names.</summary>
    string Code { get; }

    /// <summary>The reference of a document, built from its number; null when none can be built (no usable characters, or too long).</summary>
    /// <param name="documentNo">The document number, e.g. <c>SI-1</c>.</param>
    string? Create(string documentNo);

    /// <summary>True when <paramref name="reference"/> is a well-formed reference of this scheme in electronic form (no spaces) with correct check digits.</summary>
    /// <param name="reference">The reference.</param>
    bool IsValid(string reference);
}

/// <summary>Asks for the payment reference scheme with a code.</summary>
/// <param name="Code">The scheme's code, e.g. <c>RF</c>.</param>
public sealed record ReferenceSchemeRequest(string Code);

/// <summary>Payment reference schemes and the comparison of references.</summary>
public static class PaymentReferences
{
    /// <summary>The code of the ISO 11649 creditor reference, the core's default scheme.</summary>
    public const string Rf = "RF";

    /// <summary>
    /// The installed schemes, by code: chained, starting from the core's RF for <c>RF</c> and null for any other
    /// code; a localization module returns its scheme for its own code and passes the previous result on otherwise.
    /// </summary>
    public static readonly ProviderSlot<ReferenceSchemeRequest, IPaymentReferenceScheme?> Schemes =
        ProviderSlot.Chained<ReferenceSchemeRequest, IPaymentReferenceScheme?>(
            "payments.reference-schemes",
            request => request is not null && request.Code == Rf ? RfCreditorReference.Scheme : null);

    /// <summary>A reference as payments are matched by it: every white-space character removed, letters in upper case (invariant).</summary>
    /// <param name="reference">The reference as quoted, e.g. <c>rf82 si1</c>.</param>
    public static string Normalize(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var builder = new StringBuilder(reference.Length);
        foreach (var c in reference.Where(c => !char.IsWhiteSpace(c)))
        {
            builder.Append(char.ToUpperInvariant(c));
        }

        return builder.ToString();
    }

    /// <summary>True when <paramref name="text"/> is 1 or more ASCII letters and digits (a reference that can key the index).</summary>
    /// <param name="text">A normalised reference.</param>
    internal static bool IsLettersAndDigits(string? text) => !string.IsNullOrEmpty(text) && text.All(char.IsAsciiLetterOrDigit);
}

/// <summary>
/// The ISO 11649 structured creditor reference: <c>RF</c>, two check digits (ISO 7064 MOD 97-10) and a
/// body of 1 to 21 letters and digits, at most 25 characters. A document's body is its number's letters and
/// digits in upper case (<c>SI-1</c> gives <c>RF82SI1</c>).
/// </summary>
public sealed class RfCreditorReference : IPaymentReferenceScheme
{
    /// <summary>The longest body.</summary>
    public const int MaxBodyLength = 21;

    private RfCreditorReference()
    {
    }

    /// <summary>The scheme.</summary>
    public static RfCreditorReference Scheme { get; } = new();

    /// <inheritdoc />
    public string Code => PaymentReferences.Rf;

    /// <summary>The two check digits of a body: 98 minus (body + <c>RF00</c>, letters as 10–35) mod 97, as two digits.</summary>
    /// <param name="body">1 to 21 upper-case letters and digits.</param>
    /// <exception cref="ArgumentException">The body is empty, too long or has other characters.</exception>
    public static string CheckDigits(string body)
    {
        if (!IsBody(body))
        {
            throw new ArgumentException($"An RF body is 1 to {MaxBodyLength} upper-case letters and digits; got '{body}'.", nameof(body));
        }

        // ISO 7064 MOD 97-10 over body + "RF00", letters as 10..35, digit by digit so any length fits.
        var remainder = 0;
        foreach (var c in body + "RF00")
        {
            var value = char.IsAsciiDigit(c) ? c - '0' : c - 'A' + 10;
            remainder = value >= 10 ? ((remainder * 100) + value) % 97 : ((remainder * 10) + value) % 97;
        }

        return (98 - remainder).ToString("D2", CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public string? Create(string documentNo)
    {
        ArgumentNullException.ThrowIfNull(documentNo);
        var body = new string(documentNo.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return IsBody(body) ? "RF" + CheckDigits(body) + body : null;
    }

    /// <inheritdoc />
    public bool IsValid(string reference) =>
        reference is { Length: >= 5 and <= 4 + MaxBodyLength }
        && reference.StartsWith("RF", StringComparison.Ordinal)
        && char.IsAsciiDigit(reference[2])
        && char.IsAsciiDigit(reference[3])
        && IsBody(reference[4..])
        && string.Equals(CheckDigits(reference[4..]), reference[2..4], StringComparison.Ordinal);

    private static bool IsBody(string? body) =>
        body is { Length: >= 1 and <= MaxBodyLength } && body.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c));
}
