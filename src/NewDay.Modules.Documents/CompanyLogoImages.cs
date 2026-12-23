using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>What <see cref="CompanyLogoImages.Check"/> found.</summary>
/// <param name="MediaType">The media type by the bytes, or null when the file is refused.</param>
/// <param name="Width">Width in pixels; 0 when the file is refused.</param>
/// <param name="Height">Height in pixels; 0 when the file is refused.</param>
/// <param name="Error">Why the file is refused, or null when it is accepted.</param>
public sealed record CompanyLogoCheck(string? MediaType, int Width, int Height, TypedError? Error);

/// <summary>
/// Checks a logo file by its bytes, without an image library (spec docs/specs/invoice-logo-and-address.md decisions B1 to
/// B3, #503). Pure, and never throws. The file is untrusted: every length is checked against the bytes that are there, the
/// size in pixels is checked before any picture data is unpacked, and unpacking stops one byte past the size the header
/// implies. A damaged picture is refused here because the browser that makes the PDF would leave it out without an error.
/// </summary>
public static class CompanyLogoImages
{
    /// <summary>The largest file. The upload route applies it; <see cref="Check"/> does not judge the length.</summary>
    public const long MaxBytes = 262_144;

    /// <summary>The most pixels a side.</summary>
    public const int MaxPixels = 2_000;

    /// <summary>The media type of a PNG.</summary>
    internal const string Png = "image/png";

    /// <summary>The media type of a JPEG.</summary>
    internal const string Jpeg = "image/jpeg";

    private const string Field = "file";

    private static readonly uint[] CrcTable = MakeCrcTable();

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static ReadOnlySpan<byte> JpegStart => [0xFF, 0xD8];

    private static ReadOnlySpan<byte> JpegEnd => [0xFF, 0xD9];

    /// <summary>Whether <paramref name="content"/> is one whole PNG or JPEG image within the limits (decision B3).</summary>
    /// <param name="content">The file's bytes.</param>
    public static CompanyLogoCheck Check(ReadOnlySpan<byte> content) =>
        content.StartsWith(PngSignature) ? CheckPng(content)
        : content.StartsWith(JpegStart) ? CheckJpeg(content)
        : Refused(TypeNotAllowed("By its bytes the file is neither a PNG nor a JPEG image.", Field));

    /// <summary>The <c>data:</c> URI a template prints.</summary>
    /// <param name="mediaType">The media type.</param>
    /// <param name="content">The bytes.</param>
    public static string DataUri(string mediaType, ReadOnlySpan<byte> content) => $"data:{mediaType};base64,{Convert.ToBase64String(content)}";

    /// <summary>The refusal of a file over <see cref="MaxBytes"/>.</summary>
    internal static TypedError TooLarge(string field) =>
        new(DocumentErrors.LogoTooLarge, string.Create(CultureInfo.InvariantCulture, $"The logo is larger than {MaxBytes} bytes (256 KB)."), field, "file-size");

    /// <summary>The refusal of another kind of file.</summary>
    internal static TypedError TypeNotAllowed(string message, string field) => new(DocumentErrors.LogoTypeNotAllowed, message, field, "logo-media-type");

    /// <summary>The refusal of a side that is not 1 to <see cref="MaxPixels"/> pixels.</summary>
    internal static TypedError DimensionsInvalid(string field) =>
        new(DocumentErrors.LogoDimensionsInvalid, string.Create(CultureInfo.InvariantCulture, $"Each side of the logo must be 1 to {MaxPixels} pixels."), field, "logo-dimensions");

    private static CompanyLogoCheck Refused(TypedError error) => new(null, 0, 0, error);

    private static CompanyLogoCheck Unreadable(string message) => Refused(new TypedError(DocumentErrors.LogoUnreadable, message, Field, "logo-whole-image"));

    // --- PNG -----------------------------------------------------------------------------------

    private static CompanyLogoCheck CheckPng(ReadOnlySpan<byte> content)
    {
        var rest = content[PngSignature.Length..];
        PngHeader? header = null;
        var palette = false;
        var ended = false;
        var (dataSeen, dataEnded) = (false, false);
        using var packed = new MemoryStream();
        while (!rest.IsEmpty)
        {
            if (ended)
            {
                return Unreadable("The PNG has more data after its end.");
            }

            // A chunk: a 4-byte length, a 4-byte type, the data and the CRC of type and data.
            if (rest.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(rest) is var length && length > (uint)(rest.Length - 12))
            {
                return Unreadable("The PNG ends inside a chunk.");
            }

            var type = rest.Slice(4, 4);
            var data = rest.Slice(8, (int)length);
            if (Crc(rest.Slice(4, data.Length + 4)) != BinaryPrimitives.ReadUInt32BigEndian(rest[(data.Length + 8)..]))
            {
                return Unreadable("A chunk of the PNG has a wrong checksum.");
            }

            rest = rest[(data.Length + 12)..];
            if (header is null)
            {
                if (!type.SequenceEqual("IHDR"u8) || PngHeader.Read(data) is not { } read)
                {
                    return Unreadable("The PNG has no valid header.");
                }

                if (read.Width is < 1 or > MaxPixels || read.Height is < 1 or > MaxPixels)
                {
                    return Refused(DimensionsInvalid(Field));
                }

                header = read;
                continue;
            }

            if (type.SequenceEqual("IDAT"u8))
            {
                if (dataEnded || (header.Value.Colour == PngHeader.Palette && !palette))
                {
                    return Unreadable("The picture data of the PNG is out of place.");
                }

                dataSeen = true;
                packed.Write(data);
                continue;
            }

            dataEnded = dataSeen;
            if (type.SequenceEqual("PLTE"u8))
            {
                if (palette || dataEnded || data.Length is 0 or > 3 * 256 || data.Length % 3 != 0)
                {
                    return Unreadable("The palette of the PNG is not valid.");
                }

                palette = true;
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (!data.IsEmpty)
                {
                    return Unreadable("The end of the PNG is not valid.");
                }

                ended = true;
            }
            else if (type.SequenceEqual("acTL"u8))
            {
                // Which of its pictures would be printed is the browser's choice (erratum E3).
                return Refused(TypeNotAllowed("The PNG is animated; the logo is one still picture.", Field));
            }
            else if (!char.IsAsciiLetterLower((char)type[0]))
            {
                // Bit 5 of the first letter (lower case) marks a chunk that a reader may skip.
                return Unreadable("The PNG has a critical chunk that is not known.");
            }
        }

        if (!ended || header is not { } image)
        {
            return Unreadable("The PNG is not complete.");
        }

        return IsWholePicture(image, packed)
            ? new CompanyLogoCheck(Png, (int)image.Width, (int)image.Height, null)
            : Unreadable("The picture data of the PNG is damaged or does not have the size its header says.");
    }

    /// <summary>
    /// True when the packed data is one zlib stream that unpacks to exactly the rows the header implies, each starting with a
    /// filter type from 0 to 4. One row at a time is held, and at most one byte past the last row is unpacked.
    /// </summary>
    private static bool IsWholePicture(PngHeader header, MemoryStream packed)
    {
        if (packed.Length < 4)
        {
            return false;
        }

        packed.Position = packed.Length - 4;
        Span<byte> trailer = stackalloc byte[4];
        packed.ReadExactly(trailer);
        packed.Position = 0;
        try
        {
            using var unpacked = new ZLibStream(packed, CompressionMode.Decompress);
            var row = new byte[header.RowBytes(header.Width) + 1];
            var checksum = 1u;
            foreach (var (columns, rows) in header.Passes())
            {
                var line = row.AsSpan(0, header.RowBytes(columns) + 1);
                for (var i = 0; i < rows; i++)
                {
                    if (unpacked.ReadAtLeast(line, line.Length, throwOnEndOfStream: false) < line.Length || line[0] > 4)
                    {
                        return false;
                    }

                    checksum = Adler(checksum, line);
                }
            }

            // The stream's own checksum must be the last bytes of the data: ZLibStream does not say when they are missing or
            // when something follows them.
            return unpacked.ReadByte() < 0 && checksum == BinaryPrimitives.ReadUInt32BigEndian(trailer);
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            return false; // not a zlib stream, or a damaged one
        }
    }

    /// <summary>The header of a PNG: its size and how its pixels are stored.</summary>
    private readonly record struct PngHeader(uint Width, uint Height, int Colour, int Depth, bool Interlaced)
    {
        /// <summary>The colour type whose pixels are indices into the palette.</summary>
        public const int Palette = 3;

        /// <summary>The header in an <c>IHDR</c> chunk, or null when the format has no such header.</summary>
        public static PngHeader? Read(ReadOnlySpan<byte> data)
        {
            if (data.Length != 13)
            {
                return null;
            }

            var (depth, colour, compression, filter, interlace) = (data[8], data[9], data[10], data[11], data[12]);
            var allowed = colour switch
            {
                0 => depth is 1 or 2 or 4 or 8 or 16,
                Palette => depth is 1 or 2 or 4 or 8,
                2 or 4 or 6 => depth is 8 or 16,
                _ => false,
            };
            return allowed && compression == 0 && filter == 0 && interlace <= 1
                ? new PngHeader(BinaryPrimitives.ReadUInt32BigEndian(data), BinaryPrimitives.ReadUInt32BigEndian(data[4..]), colour, depth, interlace == 1)
                : null;
        }

        /// <summary>The bytes of a row of <paramref name="columns"/> pixels, without its filter type.</summary>
        public int RowBytes(uint columns)
        {
            var samples = Colour switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 };
            return (int)(((columns * (uint)(samples * Depth)) + 7) / 8);
        }

        /// <summary>The columns and rows of each pass that has any: one pass, or the seven of an interlaced (Adam7) image.</summary>
        public IEnumerable<(uint Columns, uint Rows)> Passes()
        {
            (uint X, uint Y, uint Dx, uint Dy)[] steps = Interlaced
                ? [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)]
                : [(0, 0, 1, 1)];
            foreach (var (x, y, dx, dy) in steps)
            {
                if (Width > x && Height > y)
                {
                    yield return ((Width - x + dx - 1) / dx, (Height - y + dy - 1) / dy);
                }
            }
        }
    }

    /// <summary>The CRC-32 of a PNG chunk.</summary>
    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var b in bytes)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (var n = 0u; n < table.Length; n++)
        {
            var c = n;
            for (var bit = 0; bit < 8; bit++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    /// <summary>The Adler-32 checksum of a zlib stream, continued over <paramref name="bytes"/>.</summary>
    private static uint Adler(uint checksum, ReadOnlySpan<byte> bytes)
    {
        const uint Modulus = 65_521;
        const int Block = 5_552; // the most bytes before the sums could overflow
        var (a, b) = (checksum & 0xFFFF, checksum >> 16);
        while (!bytes.IsEmpty)
        {
            var block = bytes[..Math.Min(Block, bytes.Length)];
            foreach (var value in block)
            {
                a += value;
                b += a;
            }

            a %= Modulus;
            b %= Modulus;
            bytes = bytes[block.Length..];
        }

        return (b << 16) | a;
    }

    // --- JPEG ----------------------------------------------------------------------------------

    private static CompanyLogoCheck CheckJpeg(ReadOnlySpan<byte> content)
    {
        if (!content.EndsWith(JpegEnd))
        {
            return Unreadable("The JPEG does not end where its picture ends.");
        }

        // The segments before the picture data, walked by their lengths; nothing inside them is searched, so a thumbnail
        // with its own start, frame and end does no harm.
        var rest = content[JpegStart.Length..^JpegEnd.Length];
        (int Width, int Height)? frame = null;
        while (true)
        {
            if (rest.IsEmpty || rest[0] != 0xFF)
            {
                return Unreadable("The JPEG has no picture data.");
            }

            rest = rest.TrimStart((byte)0xFF); // the marker's own FF and any fill bytes
            if (rest.Length < 3 || BinaryPrimitives.ReadUInt16BigEndian(rest[1..]) is var length && (length < 2 || length > rest.Length - 1))
            {
                return Unreadable("The JPEG ends inside a segment.");
            }

            var marker = rest[0];
            var data = rest[3..(length + 1)];
            rest = rest[(length + 1)..];
            switch (marker)
            {
                case 0xDA: // start of scan: the picture data follows, which only a decoder can judge
                    return frame is { } size
                        ? new CompanyLogoCheck(Jpeg, size.Width, size.Height, null)
                        : Unreadable("The JPEG has picture data before its frame header.");

                case >= 0xC0 and <= 0xCF and not (0xC4 or 0xCC): // a frame header; C4 and CC are tables
                    if (marker > 0xC2)
                    {
                        return Refused(TypeNotAllowed("The JPEG is lossless, hierarchical or arithmetic-coded; save it as an ordinary JPEG.", Field));
                    }

                    if (frame is not null || data.Length < 6 || data.Length != 6 + (3 * data[5]))
                    {
                        return Unreadable("The frame header of the JPEG is not valid.");
                    }

                    if (data[0] != 8 || data[5] is not (1 or 3))
                    {
                        return Refused(TypeNotAllowed("The JPEG must be RGB or grey with 8 bits a sample.", Field));
                    }

                    frame = (BinaryPrimitives.ReadUInt16BigEndian(data[3..]), BinaryPrimitives.ReadUInt16BigEndian(data[1..]));
                    if (frame is not ({ } width, { } height) || width is < 1 or > MaxPixels || height is < 1 or > MaxPixels)
                    {
                        return Refused(DimensionsInvalid(Field));
                    }

                    break;

                case 0x00 or 0x01 or (>= 0xD0 and <= 0xD9): // marks without a length, which have no place here
                    return Unreadable("The JPEG has a mark out of place.");
            }
        }
    }
}
