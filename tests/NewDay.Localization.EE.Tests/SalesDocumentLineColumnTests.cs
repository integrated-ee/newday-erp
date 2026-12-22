using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Issue #503 part 1: on a printed sales invoice or credit memo the numeric columns of the line table (quantity, unit
/// price, tax rate, amount) never run together, whatever the description's length. The documents are rendered by the
/// real renderer (Gotenberg, Docker) and judged by where the letters are on the page, as PdfPig reads them, not by the
/// style sheet. Every shipped template is covered: the Estonian ones (et, en) and the neutral English ones.
/// </summary>
[Collection(RenderContainersGroup.Name)]
public sealed class SalesDocumentLineColumnTests(RenderContainers containers)
{
    /// <summary>
    /// The least white space between two neighbouring numeric columns, in points. The reported defect is about 8 pt,
    /// which reads as one number; 12 pt is half as much again, and several times the space that groups the digits of
    /// one Estonian number (about 2.4 pt at 9.5 pt text).
    /// </summary>
    private const double ClearGap = 12;

    /// <summary>Rounding of positions in the PDF, in points.</summary>
    private const double Tolerance = 1;

    /// <summary>120 characters of ordinary words. No digits, so the numbers of a printed line are found without doubt.</summary>
    private const string LongDescription =
        "Monthly upkeep of the warehouse system with on-call support, planned upgrades and a written status report every calendar";

    /// <summary>One word of 60 letters.</summary>
    private const string LongWord = "Konsultatsiooniteenusehinnakirjajaotusandmekogumishaldusosak";

    /// <summary>The columns of the line table, left to right.</summary>
    private const int NoColumn = 0, DescriptionColumn = 1, QuantityColumn = 2, AmountColumn = 5;

    private const string Iban = "EE382200221020145685";

    private static readonly DateOnly Nov5 = new(2026, 11, 5);
    private static readonly DateOnly Nov6 = new(2026, 11, 6);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Every shipped sales template: invoice and credit memo, et and en, and the neutral English pair.</summary>
    private static readonly string[] Codes =
    [
        EstonianDocumentTemplates.SalesInvoiceEt,
        EstonianDocumentTemplates.SalesInvoiceEn,
        EstonianDocumentTemplates.SalesCreditMemoEt,
        EstonianDocumentTemplates.SalesCreditMemoEn,
        "system.sales-invoice.en",
        "system.sales-credit-memo.en",
    ];

    public static TheoryData<string> Templates => new(Codes);

    /// <summary>Every shipped sales template with each of the two awkward descriptions.</summary>
    public static TheoryData<string, string> TemplatesAndDescriptions
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var code in Codes)
            {
                data.Add(code, LongDescription);
                data.Add(code, LongWord);
            }

            return data;
        }
    }

    // --- L1 ---------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Templates))]
    public async Task L1_a_long_description_leaves_a_clear_gap_between_the_numeric_columns(string code)
    {
        // [SCENARIO] L1: 120-character description, 1 × 2 800.00 = 2 800.00: rate and amount must not read as "24% 2 800,00".
        Assert.Equal(120, LongDescription.Length);

        var printed = await PrintAsync(code, Line(1, LongDescription, 1m, 2800.00m, 2800.00m));

        AssertPrints(printed, 0, "1", "280000", "24", "280000");
        AssertClearGaps(printed.Table);
    }

    // --- L2 ---------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Templates))]
    public async Task L2_the_description_wraps_inside_its_own_column_and_the_table_stays_inside_the_margins(string code)
    {
        // [SCENARIO] L2: reading the table already fails on a number that is broken over two lines or not printed whole.
        var normal = await PrintAsync(code, ShortLines());

        var printed = await PrintAsync(code, Line(1, LongDescription, 1m, 2800.00m, 2800.00m), Line(2, "Travel", 1m, 50.00m, 50.00m));

        Assert.True(printed.Table.DescriptionLines[0] >= 2, "120 characters do not fit on one line of the description column, so they wrap.");
        AssertDescriptionInItsColumn(printed.Table);
        AssertInsideTheMargins(printed, normal);
    }

    // --- L3 ---------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(TemplatesAndDescriptions))]
    public async Task L3_the_widest_values_keep_the_gaps_the_wrapping_and_the_margins(string code, string description)
    {
        // [SCENARIO] L3: 9 999.999 × 999 999.999999, amount 9 999 999.99 (the widest values, not a product), next to
        // the 120-character description and to a single word of 60 letters; and an ordinary line in the same table.
        Assert.Equal(60, LongWord.Length);
        var normal = await PrintAsync(code, ShortLines());

        var printed = await PrintAsync(code, Line(1, description, 9999.999m, 999999.999999m, 9999999.99m), Line(2, "Travel", 1m, 2800.00m, 2800.00m));

        AssertPrints(printed, 0, "9999999", "999999999999", "24", "999999999");
        AssertPrints(printed, 1, "1", "280000", "24", "280000");
        AssertClearGaps(printed.Table);
        AssertDescriptionInItsColumn(printed.Table);
        AssertInsideTheMargins(printed, normal);
    }

    // --- L4 ---------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Templates))]
    public async Task L4_a_short_document_fits_on_one_page(string code)
    {
        // [SCENARIO] L4: two short lines; everything, down to the seller's contact line at the bottom, is on page 1.
        var printed = await PrintAsync(code, ShortLines());

        Assert.Equal(1, printed.PageCount);
        Assert.Contains(printed.Lines, l => l.Text.Contains("arved@demo.example", StringComparison.Ordinal));
    }

    // --- the documents ----------------------------------------------------------------------------

    private static DocumentLine Line(int no, string description, decimal quantity, decimal unitPrice, decimal amount) =>
        new(no, description, quantity, unitPrice, amount, EstonianTaxCategories.Standard, 24m, decimal.Round(amount * 0.24m, 2, MidpointRounding.AwayFromZero));

    private static DocumentLine[] ShortLines() => [Line(1, "Consulting", 3m, 100.00m, 300.00m), Line(2, "Travel", 1m, 50.00m, 50.00m)];

    /// <summary>The invoice with the given lines, or the credit memo of it: negative quantities and amounts, as the model gives them (spec D12).</summary>
    private static IDocumentModel Document(string documentType, DocumentLine[] lines)
    {
        var company = new DocumentCompany(
            "Demo OÜ", "12345678", "EE123456780", "Narva mnt 5, 10117 Tallinn", "arved@demo.example", "+372 600 0000", "demo.example",
            [new DocumentBankAccount(Iban, "LHV Pank", "LHVBEE22")]);
        var customer = new DocumentParty(new Guid("00000000-0000-4000-8000-00000000c0c1"), "Acme OÜ", "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 1);
        var isMemo = documentType == DocumentTypes.SalesCreditMemo;
        var printed = isMemo ? lines.Select(l => l with { Quantity = -l.Quantity, Amount = -l.Amount, TaxAmount = -l.TaxAmount }).ToArray() : lines;
        var net = printed.Sum(l => l.Amount);
        var tax = printed.Sum(l => l.TaxAmount);
        DocumentTaxLine[] taxLines = [new(EstonianTaxCategories.Standard, "Standard", TaxTreatment.Normal, 24m, net, tax, tax, null)];
        var totals = new DocumentTotals(net, tax, net + tax, tax, net + tax);
        return isMemo
            ? new SalesCreditMemoDocument(DocumentContract.Version, "SC-1", Nov6, Nov6, Nov6, "SI-1", Nov5, "EUR", "EUR", 1m, company, customer, printed, taxLines, totals, [])
            : new SalesInvoiceDocument(DocumentContract.Version, "SI-1", Nov5, Nov5, Nov5, null, new DateOnly(2026, 11, 19), "EUR", "EUR", 1m, null, "13", company, customer, printed, taxLines, totals, []);
    }

    private async Task<Printed> PrintAsync(string code, params DocumentLine[] lines)
    {
        SystemTemplate[] shipped = [.. EstonianDocumentTemplates.All, .. new DocumentsModule().SystemTemplates()];
        var template = Assert.Single(shipped, t => t.Code == code);
        var result = DocumentTemplateEngine.Render(template.Content, Document(template.DocumentType, lines), new RenderSettings(template.Language, DateTimeOffset.UnixEpoch));
        Assert.True(result.Succeeded, "The template must render: " + string.Join("; ", result.Errors.Select(e => e.Message)));
        var pdf = await containers.RenderAsync(result.Html!, Ct);

        using var document = PdfDocument.Open(pdf.Content);
        var printedLines = LinesOf(document.GetPage(1));
        var (header, rows) = CellsOf(result.Html!.Html);
        Assert.Equal(lines.Length, rows.Length);
        return new Printed(template.DocumentType, document.NumberOfPages, printedLines, rows, ReadTable(printedLines, header, rows));
    }

    // --- what is asserted -------------------------------------------------------------------------

    /// <summary>
    /// Row <paramref name="row"/> prints these numbers, given as their digits (separators differ per language). On a
    /// credit memo the quantity and the amount carry a minus sign.
    /// </summary>
    private static void AssertPrints(Printed printed, int row, string quantity, string unitPrice, string rate, string amount)
    {
        var sign = printed.DocumentType == DocumentTypes.SalesCreditMemo ? "-" : "";
        Assert.Equal(
            [sign + quantity, unitPrice, rate, sign + amount],
            printed.Rows[row][QuantityColumn..].Select(cell => Regex.Replace(cell, "[^0-9-]", "")).ToArray());
    }

    /// <summary>Between the widest cells, heading included, of every two neighbouring numeric columns there is at least <see cref="ClearGap"/>.</summary>
    private static void AssertClearGaps(PrintedTable table)
    {
        for (var column = QuantityColumn; column < AmountColumn; column++)
        {
            var gap = table.Columns[column + 1].Left - table.Columns[column].Right;
            Assert.True(
                gap >= ClearGap,
                string.Create(CultureInfo.InvariantCulture, $"Columns \"{table.Header[column]}\" and \"{table.Header[column + 1]}\" are {gap:0.0} pt apart; at least {ClearGap} pt is needed to read them as two numbers."));
        }
    }

    /// <summary>No printed line of a description reaches the number column on its left or the quantity column on its right.</summary>
    private static void AssertDescriptionInItsColumn(PrintedTable table)
    {
        var description = table.Columns[DescriptionColumn];
        Assert.True(
            table.Columns[NoColumn].Right < description.Left && description.Right < table.Columns[QuantityColumn].Left,
            string.Create(CultureInfo.InvariantCulture, $"The description takes {description}, between {table.Columns[NoColumn]} and {table.Columns[QuantityColumn]}."));
    }

    /// <summary>
    /// The table is no wider than the page's content: the part above the table (the seller on the left margin, the title
    /// on the right one). That part must be where an ordinary document has it, because Chromium shrinks the whole page
    /// when something on it is too wide.
    /// </summary>
    private static void AssertInsideTheMargins(Printed printed, Printed normal)
    {
        var (margins, expected) = (printed.Table.Above, normal.Table.Above);
        Assert.InRange(margins.Left, expected.Left - Tolerance, expected.Left + Tolerance);
        Assert.InRange(margins.Right, expected.Right - Tolerance, expected.Right + Tolerance);
        Assert.InRange(printed.Table.Columns.Min(c => c.Left), expected.Left - Tolerance, expected.Right);
        Assert.InRange(printed.Table.Columns.Max(c => c.Right), expected.Left, expected.Right + Tolerance);
    }

    // --- reading the page -------------------------------------------------------------------------

    /// <summary>From where to where something is printed across the page, in points.</summary>
    private sealed record Extent(double Left, double Right)
    {
        public static Extent Of(IEnumerable<Letter> letters)
        {
            var all = letters.ToArray();
            return new(all.Min(l => l.StartBaseLine.X), all.Max(l => l.EndBaseLine.X));
        }
    }

    /// <summary>One printed line: the letters on one baseline, left to right, without white space.</summary>
    private sealed record PrintedLine(IReadOnlyList<Letter> Letters)
    {
        public string Text { get; } = string.Concat(Letters.Select(TextOf));
    }

    /// <summary>The line table as printed: the extent of each column over the heading and every row, and how many lines each description takes.</summary>
    private sealed record PrintedTable(string[] Header, Extent[] Columns, int[] DescriptionLines, Extent Above);

    private sealed record Printed(string DocumentType, int PageCount, PrintedLine[] Lines, string[][] Rows, PrintedTable Table);

    private static string TextOf(Letter letter) => WithoutSpace(letter.Value);

    /// <summary>
    /// The printed lines from top to bottom. Letters are ordered by where they are, not by their order in the file, so
    /// numbers that overlap give a text nobody can read, here too.
    /// </summary>
    private static PrintedLine[] LinesOf(Page page)
    {
        const double sameBaseline = 2;
        var lines = new List<List<Letter>>();
        foreach (var letter in page.Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).OrderByDescending(l => l.StartBaseLine.Y))
        {
            if (lines.Count == 0 || lines[^1][0].StartBaseLine.Y - letter.StartBaseLine.Y > sameBaseline)
            {
                lines.Add([]);
            }

            lines[^1].Add(letter);
        }

        return [.. lines.Select(l => new PrintedLine([.. l.OrderBy(x => x.StartBaseLine.X)]))];
    }

    /// <summary>The cells of the line table in the rendered HTML, heading and rows, without white space: what must be found on the page.</summary>
    private static (string[] Header, string[][] Rows) CellsOf(string html)
    {
        var table = Regex.Match(html, "<table[^>]*class=\"[^\"]*\\blines\\b[^\"]*\"[^>]*>(.*?)</table>", RegexOptions.Singleline);
        Assert.True(table.Success, "The document has a line table.");
        var rows = Regex.Matches(table.Groups[1].Value, "<tr[^>]*>(.*?)</tr>", RegexOptions.Singleline)
            .Select(row => Regex.Matches(row.Groups[1].Value, "<t[hd][^>]*>(.*?)</t[hd]>", RegexOptions.Singleline)
                .Select(cell => WithoutSpace(WebUtility.HtmlDecode(Regex.Replace(cell.Groups[1].Value, "<[^>]+>", ""))))
                .ToArray())
            .ToArray();
        Assert.All(rows, row => Assert.Equal(AmountColumn + 1, row.Length));
        return (rows[0], rows[1..]);
    }

    /// <summary>Text to compare: no white space, and one hyphen for the characters a font may draw with the same glyph.</summary>
    private static string WithoutSpace(string text) =>
        Regex.Replace(Regex.Replace(text, "[\\s\\u00A0]+", ""), "[\\u00AD\\u2010\\u2011\\u2212]", "-").Normalize(NormalizationForm.FormC);

    /// <summary>
    /// Finds the heading and every row on the page. A row starts with its number and ends with its four numeric cells,
    /// all on one line: a number that wraps, is cut or overlaps another fails here. The rest of the line, and the lines
    /// below until the whole description is read, are the description.
    /// </summary>
    private static PrintedTable ReadTable(PrintedLine[] lines, string[] header, string[][] rows)
    {
        var page = string.Join(Environment.NewLine, lines.Select(l => l.Text));
        var columns = header.Select(_ => new List<Extent>()).ToArray();
        void Add(PrintedLine line, params string[] cells)
        {
            var at = 0;
            for (var column = 0; column < cells.Length; column++)
            {
                var from = at;
                for (var text = ""; text.Length < cells[column].Length; at++)
                {
                    text += TextOf(line.Letters[at]);
                }

                if (at > from)
                {
                    columns[column].Add(Extent.Of(line.Letters.Skip(from).Take(at - from)));
                }
            }
        }

        var heading = Array.FindIndex(lines, l => l.Text == string.Concat(header));
        Assert.True(heading > 0, $"The headings {string.Join(" | ", header)} are printed on one line. The page:{Environment.NewLine}{page}");
        Add(lines[heading], header);

        var next = heading + 1;
        var descriptionLines = new List<int>();
        foreach (var row in rows)
        {
            var (no, description, numbers) = (row[NoColumn], row[DescriptionColumn], string.Concat(row[QuantityColumn..]));
            var first = next < lines.Length ? lines[next++] : null;
            Assert.True(
                first is not null && first.Text.Length >= no.Length + numbers.Length
                    && first.Text.StartsWith(no, StringComparison.Ordinal) && first.Text.EndsWith(numbers, StringComparison.Ordinal),
                $"Line {no} prints {string.Join(" | ", row[QuantityColumn..])} whole, on one line and in this order. The page:{Environment.NewLine}{page}");
            var read = first!.Text[no.Length..^numbers.Length];
            Add(first, [no, read, .. row[QuantityColumn..]]);

            var count = 1;
            while (read.Length < description.Length && next < lines.Length && description.StartsWith(read + lines[next].Text, StringComparison.Ordinal))
            {
                Add(lines[next], "", lines[next].Text);
                read += lines[next++].Text;
                count++;
            }

            Assert.True(read == description, $"The description of line {no} is printed whole, got \"{read}\". The page:{Environment.NewLine}{page}");
            descriptionLines.Add(count);
        }

        return new PrintedTable(
            header,
            [.. columns.Select(c => new Extent(c.Min(e => e.Left), c.Max(e => e.Right)))],
            [.. descriptionLines],
            Extent.Of(lines.Take(heading).SelectMany(l => l.Letters)));
    }
}
