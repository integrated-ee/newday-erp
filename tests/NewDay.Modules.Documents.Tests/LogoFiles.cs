using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// PNG files for the company logo's tests (docs/specs/invoice-logo-and-address.md B, #503), written byte by byte here so
/// that a test can break exactly one thing: every chunk's CRC is right and the data is a valid zlib stream unless the test
/// says otherwise. Shared as source with the host, e-invoicing and Estonian tests. No real company's logo anywhere.
/// </summary>
internal static class TestPng
{
    public const int Grey = 0;
    public const int Rgb = 2;
    public const int Palette = 3;
    public const int GreyAlpha = 4;
    public const int Rgba = 6;

    private static readonly byte[] SignatureBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>The passes of an interlaced (Adam7) image: first column and row, then the steps between them.</summary>
    private static readonly (int X, int Y, int Dx, int Dy)[] Passes =
        [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

    private static readonly uint[] CrcTable = MakeCrcTable();

    /// <summary>The colour types and bit depths the PNG format allows.</summary>
    public static IReadOnlyList<(int Colour, int Depth)> Formats { get; } =
    [
        (Grey, 1), (Grey, 2), (Grey, 4), (Grey, 8), (Grey, 16), (Rgb, 8), (Rgb, 16), (Palette, 1), (Palette, 2), (Palette, 4), (Palette, 8),
        (GreyAlpha, 8), (GreyAlpha, 16), (Rgba, 8), (Rgba, 16),
    ];

    /// <summary>A whole valid PNG. <paramref name="seed"/> varies the pixels, so two seeds give two files.</summary>
    public static byte[] Create(int width, int height, int colour = Rgb, int depth = 8, int interlace = 0, int seed = 1)
    {
        List<byte[]> chunks = [Header(width, height, colour, depth, interlace)];
        if (colour == Palette)
        {
            chunks.Add(PaletteChunk(depth));
        }

        return File([.. chunks, Data(Pixels(width, height, colour, depth, interlace, seed)), End()]);
    }

    /// <summary>The signature and these chunks.</summary>
    public static byte[] File(params byte[][] chunks) => [.. SignatureBytes, .. chunks.SelectMany(c => c)];

    public static byte[] Header(int width, int height, int colour = Rgb, int depth = 8, int interlace = 0, int compression = 0, int filter = 0)
    {
        var data = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(data, width);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), height);
        (data[8], data[9], data[10], data[11], data[12]) = ((byte)depth, (byte)colour, (byte)compression, (byte)filter, (byte)interlace);
        return Chunk("IHDR", data);
    }

    /// <summary>A palette with every index the bit depth can hold.</summary>
    public static byte[] PaletteChunk(int depth) => Chunk("PLTE", [.. Enumerable.Range(0, 3 << depth).Select(i => (byte)(i * 37))]);

    public static byte[] Data(byte[] unpacked) => Chunk("IDAT", Zlib(unpacked));

    public static byte[] End() => Chunk("IEND", []);

    public static byte[] Text(string text) => Chunk("tEXt", [.. "Comment\0"u8, .. Encoding.Latin1.GetBytes(text)]);

    /// <summary>A chunk: length, type, data and the CRC of type and data (a wrong one when asked).</summary>
    public static byte[] Chunk(string type, byte[] data, bool wrongCrc = false)
    {
        var chunk = new byte[data.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        Encoding.ASCII.GetBytes(type, chunk.AsSpan(4));
        data.CopyTo(chunk, 8);
        var crc = Crc(chunk.AsSpan(4, data.Length + 4));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(data.Length + 8), wrongCrc ? crc ^ 1 : crc);
        return chunk;
    }

    /// <summary>The unpacked data: every row is a filter type 0 and its pixels; an empty pass has no rows.</summary>
    public static byte[] Pixels(int width, int height, int colour = Rgb, int depth = 8, int interlace = 0, int seed = 1)
    {
        var channels = colour switch { Rgb => 3, GreyAlpha => 2, Rgba => 4, _ => 1 };
        using var rows = new MemoryStream();
        foreach (var (x, y, dx, dy) in interlace == 0 ? [(0, 0, 1, 1)] : Passes)
        {
            var columns = (width - x + dx - 1) / dx;
            var lines = (height - y + dy - 1) / dy;
            if (columns <= 0 || lines <= 0)
            {
                continue;
            }

            var bytes = (int)((((long)columns * channels * depth) + 7) / 8);
            for (var line = 0; line < lines; line++)
            {
                rows.WriteByte(0);
                for (var i = 0; i < bytes; i++)
                {
                    rows.WriteByte((byte)((i / 24 * seed) + (line / 8 * 40)));
                }
            }
        }

        return rows.ToArray();
    }

    public static byte[] Zlib(byte[] unpacked)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(unpacked);
        }

        return packed.ToArray();
    }

    /// <summary>A valid PNG of exactly <paramref name="length"/> bytes: a text chunk fills it up.</summary>
    public static byte[] OfLength(int length)
    {
        var (header, data, end) = (Header(40, 12), Data(Pixels(40, 12)), End());
        var missing = length - File(header, data, end).Length - 12;
        return File(header, Chunk("tEXt", [.. "Comment\0"u8, .. Enumerable.Repeat((byte)'x', missing - 8)]), data, end);
    }

    /// <summary>A header of 1 × 1 grey pixels with data that unpacks to 200 MB of zeros; about 200 KB.</summary>
    public static byte[] Bomb()
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var zeros = new byte[1_000_000];
            for (var i = 0; i < 200; i++)
            {
                zlib.Write(zeros);
            }
        }

        return File(Header(1, 1, Grey), Chunk("IDAT", packed.ToArray()), End());
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (var n = 0u; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}

/// <summary>
/// JPEG files for the same tests: a small encoder of flat 8 × 8 blocks (only the DC coefficient), so every file here is a
/// real picture that a browser draws. Segments can be left out, moved or changed one at a time.
/// </summary>
internal static class TestJpeg
{
    public const byte Sof0 = 0xC0;
    public const byte Sof1 = 0xC1;
    public const byte Sof2 = 0xC2;

    public static readonly byte[] Start = [0xFF, 0xD8];

    public static readonly byte[] Finish = [0xFF, 0xD9];

    /// <summary>A whole valid JPEG: three components are colour (YCbCr), one is grey.</summary>
    public static byte[] Create(int width = 64, int height = 24, int components = 3, byte frame = Sof0) =>
        [.. Start, .. App0(), .. Quantization(), .. Frame(width, height, components, frame), .. Huffman(), .. Scan(components, frame), .. Entropy(width, height, components, frame), .. Finish];

    /// <summary>A valid JPEG with these segments right after the start.</summary>
    public static byte[] With(params byte[][] segments) => [.. Start, .. segments.SelectMany(s => s), .. Create()[2..]];

    /// <summary>
    /// A camera's EXIF segment: a place (GPS) and a thumbnail, itself a whole JPEG with its own start and end marks.
    /// </summary>
    public static byte[] Exif() => Segment(0xE1, [.. "Exif\0\0II*\0\b\0\0\0\0\0\0\0\0\0"u8, .. Encoding.ASCII.GetBytes(Place), .. Create(16, 8)]);

    /// <summary>The place in <see cref="Exif"/>, to find it again.</summary>
    public const string Place = "GPS 59.4370N 24.7536E";

    public static byte[] Segment(byte marker, byte[] data) =>
        [0xFF, marker, (byte)((data.Length + 2) >> 8), (byte)(data.Length + 2), .. data];

    public static byte[] App0() => Segment(0xE0, [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]);

    public static byte[] Quantization() => Segment(0xDB, [0, .. Enumerable.Repeat((byte)8, 64)]);

    public static byte[] Frame(int width, int height, int components, byte frame = Sof0, byte precision = 8) => Segment(
        frame,
        [precision, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components, .. Enumerable.Range(1, components).SelectMany(c => new byte[] { (byte)c, 0x11, 0 })]);

    /// <summary>The usual DC table, and an AC table that knows only "end of block".</summary>
    public static byte[] Huffman() =>
    [
        .. Segment(0xC4, [0x00, 0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]),
        .. Segment(0xC4, [0x10, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
    ];

    public static byte[] Scan(int components, byte frame = Sof0) => Segment(
        0xDA,
        [(byte)components, .. Enumerable.Range(1, components).SelectMany(c => new byte[] { (byte)c, 0 }), 0, (byte)(frame == Sof2 ? 0 : 63), 0]);

    /// <summary>The scan data: blocks of two colours, in a pattern.</summary>
    public static byte[] Entropy(int width, int height, int components, byte frame = Sof0)
    {
        var bits = new StringBuilder();
        var last = new int[components];
        for (var y = 0; y < (height + 7) / 8; y++)
        {
            for (var x = 0; x < (width + 7) / 8; x++)
            {
                for (var c = 0; c < components; c++)
                {
                    int[] colour = ((x + y) & 1) == 0 ? [-60, 40, -30, 0] : [50, -20, 60, 0];
                    var difference = colour[c] - last[c];
                    last[c] = colour[c];
                    var size = difference == 0 ? 0 : 32 - int.LeadingZeroCount(Math.Abs(difference));
                    bits.Append(size switch { 0 => "00", < 6 => Convert.ToString(size + 1, 2).PadLeft(3, '0'), _ => new string('1', size - 3) + "0" });
                    if (size > 0)
                    {
                        bits.Append(Convert.ToString(difference > 0 ? difference : difference + (1 << size) - 1, 2).PadLeft(size, '0'));
                    }

                    if (frame != Sof2)
                    {
                        bits.Append('0'); // end of block; a progressive DC scan has no such mark
                    }
                }
            }
        }

        while (bits.Length % 8 != 0)
        {
            bits.Append('1');
        }

        var bytes = new List<byte>();
        for (var i = 0; i < bits.Length; i += 8)
        {
            var b = Convert.ToByte(bits.ToString(i, 8), 2);
            bytes.Add(b);
            if (b == 0xFF)
            {
                bytes.Add(0);
            }
        }

        return [.. bytes];
    }
}

/// <summary>The files the scenarios name, and files of other kinds.</summary>
internal static class LogoFiles
{
    /// <summary>P1: a valid 400 × 120 PNG.</summary>
    public static byte[] P1 { get; } = TestPng.Create(400, 120, seed: 1);

    /// <summary>P2: another one.</summary>
    public static byte[] P2 { get; } = TestPng.Create(300, 100, seed: 5);

    /// <summary>J1: a valid colour JPEG, 64 × 24.</summary>
    public static byte[] J1 { get; } = TestJpeg.Create();

    /// <summary>An SVG with a script, an event handler and references to files elsewhere.</summary>
    public static byte[] Svg { get; } = Encoding.UTF8.GetBytes(
        """<svg xmlns="http://www.w3.org/2000/svg" onload="fetch('http://logo.invalid/x')"><script>alert(1)</script><image href="http://logo.invalid/a.png"/><use href="file:///etc/passwd#a"/></svg>""");

    /// <summary>Files of a kind that is not accepted (CL9), by name: no PNG or JPEG, or an animated PNG (erratum E3).</summary>
    public static IReadOnlyDictionary<string, byte[]> OtherKinds { get; } = new Dictionary<string, byte[]>(StringComparer.Ordinal)
    {
        ["svg"] = Svg,
        ["svg with an xml declaration"] = [.. "<?xml version=\"1.0\"?>"u8, .. Svg],
        ["html"] = Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body><script>alert(1)</script></body></html>"),
        ["html around a png"] = [.. "<html><!--"u8, .. P1, .. "--></html>"u8],
        ["gif"] = Gif(frames: 1),
        ["animated gif"] = Gif(frames: 3),
        ["animated png"] = AnimatedPng(),
        ["png with an acTL chunk after its data"] = TestPng.File(TestPng.Header(40, 12), TestPng.Data(TestPng.Pixels(40, 12)), AnimationControl(), TestPng.End()),
        ["webp"] = [.. "RIFF"u8, 26, 0, 0, 0, .. "WEBPVP8L"u8, 13, 0, 0, 0, 0x2F, 0, 0, 0, 0x10, 0x07, 0x10, 0x11, 0x11, 0x88, 0x88, 0xFE, 0x07, 0],
        ["pdf"] = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< >>\nendobj\n%%EOF\n"),
        ["bmp"] = [.. "BM"u8, 58, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0, 40, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 24, 0, .. new byte[28]],
        ["tiff"] = [.. "II*\0"u8, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0],
    };

    /// <summary>
    /// The list "Files that are refused as unreadable" (CL12), each made from a valid file by one change, by name.
    /// </summary>
    public static IReadOnlyDictionary<string, byte[]> Unreadable { get; } = MakeUnreadable();

    private static byte[] AnimationControl() => TestPng.Chunk("acTL", [0, 0, 0, 2, 0, 0, 0, 0]);

    /// <summary>A sound PNG of 40 x 12 with a second picture: right CRCs, whole data, only ancillary chunks added.</summary>
    private static byte[] AnimatedPng()
    {
        var zlib = TestPng.Zlib(TestPng.Pixels(40, 12));
        byte[] Frame(byte sequence) => TestPng.Chunk("fcTL", [0, 0, 0, sequence, 0, 0, 0, 40, 0, 0, 0, 12, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 10, 0, 0]);
        return TestPng.File(TestPng.Header(40, 12), AnimationControl(), Frame(0), TestPng.Chunk("IDAT", zlib), Frame(1), TestPng.Chunk("fdAT", [0, 0, 0, 2, .. zlib]), TestPng.End());
    }

    private static byte[] Gif(int frames)
    {
        byte[] frame = [0x21, 0xF9, 4, 0, 10, 0, 0, 0, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 1, 0];
        return [.. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255, .. Enumerable.Repeat(frame, frames).SelectMany(f => f), 0x3B];
    }

    private static Dictionary<string, byte[]> MakeUnreadable()
    {
        const int w = 40;
        const int h = 12;
        var (header, pixels, end) = (TestPng.Header(w, h), TestPng.Pixels(w, h), TestPng.End());
        var data = TestPng.Data(pixels);
        var text = TestPng.Text("made for a test");
        var tooLong = TestPng.Data(pixels);
        BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(tooLong.Length + 5_000)).CopyTo(tooLong, 0);
        var filter5 = (byte[])pixels.Clone();
        filter5[((w * 3) + 1) * 7] = 5; // the first byte of row 8
        byte[] Coloured(int colour, int depth, int interlace = 0) => TestPng.File(TestPng.Header(w, h, colour, depth, interlace), TestPng.Data(TestPng.Pixels(w, h, colour, depth, interlace is 1 ? 1 : 0)), end);
        var palette = TestPng.Header(w, h, TestPng.Palette);
        var indices = TestPng.Data(TestPng.Pixels(w, h, TestPng.Palette));

        var jpeg = TestJpeg.Create();
        byte[][] tables = [TestJpeg.App0(), TestJpeg.Quantization(), TestJpeg.Huffman()];
        byte[] Jpeg(params byte[][] parts) => [.. TestJpeg.Start, .. tables.SelectMany(t => t), .. parts.SelectMany(p => p), .. TestJpeg.Finish];
        var (frame, scan) = (TestJpeg.Frame(64, 24, 3), (byte[])[.. TestJpeg.Scan(3), .. TestJpeg.Entropy(64, 24, 3)]);

        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["png: cut in half"] = P1[..(P1.Length / 2)],
            ["png: extra bytes after IEND"] = [.. P1, 0, 1, 2],
            ["png: a second picture after IEND"] = [.. P1, .. P2],
            ["png: the first chunk is not IHDR"] = TestPng.File(text, header, data, end),
            ["png: no IEND"] = TestPng.File(header, data),
            ["png: a chunk longer than the file"] = TestPng.File(header, tooLong, end),
            ["png: a wrong CRC in IHDR"] = TestPng.File(TestPng.Chunk("IHDR", header[8..21], wrongCrc: true), data, end),
            ["png: a wrong CRC in IDAT"] = TestPng.File(header, TestPng.Chunk("IDAT", TestPng.Zlib(pixels), wrongCrc: true), end),
            ["png: a wrong CRC in a text chunk"] = TestPng.File(header, TestPng.Chunk("tEXt", text[8..^4], wrongCrc: true), data, end),
            ["png: an unknown critical chunk"] = TestPng.File(header, TestPng.Chunk("ABCD", [1, 2, 3]), data, end),
            ["png: colour type 5"] = Coloured(5, 8),
            ["png: colour type 2 with bit depth 4"] = Coloured(TestPng.Rgb, 4),
            ["png: interlace method 2"] = Coloured(TestPng.Rgb, 8, interlace: 2),
            ["png: compression method 1"] = TestPng.File(TestPng.Header(w, h, compression: 1), data, end),
            ["png: filter method 1"] = TestPng.File(TestPng.Header(w, h, filter: 1), data, end),
            ["png: an IHDR of 14 bytes"] = TestPng.File(TestPng.Chunk("IHDR", [.. header[8..21], 0]), data, end),
            ["png: a palette image without PLTE"] = TestPng.File(palette, indices, end),
            ["png: PLTE after IDAT"] = TestPng.File(palette, indices, TestPng.PaletteChunk(8), end),
            ["png: a PLTE whose length is not a multiple of 3"] = TestPng.File(palette, TestPng.Chunk("PLTE", new byte[766]), indices, end),
            ["png: a PLTE without colours"] = TestPng.File(palette, TestPng.Chunk("PLTE", []), indices, end),
            ["png: a PLTE of 257 colours"] = TestPng.File(palette, TestPng.Chunk("PLTE", new byte[771]), indices, end),
            ["png: no IDAT"] = TestPng.File(header, end),
            ["png: IDAT chunks that are not in a row"] = TestPng.File(header, TestPng.Chunk("IDAT", data[8..20]), text, TestPng.Chunk("IDAT", data[20..^4]), end),
            ["png: data that is not zlib"] = TestPng.File(header, TestPng.Chunk("IDAT", [.. Enumerable.Repeat((byte)0xAB, 200)]), end),
            ["png: one byte too little"] = TestPng.File(header, TestPng.Data(pixels[..^1]), end),
            ["png: one byte too much"] = TestPng.File(header, TestPng.Data([.. pixels, 0]), end),
            ["png: a row with filter type 5"] = TestPng.File(header, TestPng.Data(filter5), end),
            ["png: 200 KB that unpack to 200 MB"] = TestPng.Bomb(),
            ["jpeg: no frame header"] = Jpeg(scan),
            ["jpeg: a frame header without SOS after it"] = Jpeg(frame),
            ["jpeg: SOS before the frame header"] = Jpeg(scan, frame),
            ["jpeg: a segment before SOS longer than the file"] = Jpeg([0xFF, 0xE2, 0xF0, 0x00, 1, 2, 3], frame, scan),
            ["jpeg: a last pair other than FF D9"] = [.. jpeg[..^1], 0xD8],
            ["jpeg: cut in half"] = jpeg[..(jpeg.Length / 2)],
            ["jpeg: extra bytes after FF D9"] = [.. jpeg, 0, 1, 2],
        };
    }
}
