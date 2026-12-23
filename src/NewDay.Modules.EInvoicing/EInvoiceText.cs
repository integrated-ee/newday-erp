namespace NewDay.Modules.EInvoicing;

/// <summary>
/// Text as a format writes it where its schema allows only so many characters (spec e-invoice-channel-seams, decision 32):
/// cut, never refused, and never in the middle of a character. Only the file is cut; the model and the printed document
/// keep the full text.
/// </summary>
public static class EInvoiceText
{
    /// <summary>
    /// The beginning of <paramref name="text"/>: all of it when it has at most <paramref name="length"/> UTF-16 characters,
    /// else the first <paramref name="length"/>. A character of two halves (a surrogate pair) that the cut would split is
    /// left out whole, so the result may be one shorter.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="length">The most characters the field takes; at least 1.</param>
    /// <returns>The text as the field takes it.</returns>
    public static string Cut(string text, int length)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        return text.Length <= length ? text : text[..(char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    }
}
