using System.Diagnostics;
using System.IO.Compression;
using CsCheck;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> increment B (#503), decisions B1 to B3: <c>CompanyLogoImages.Check</c>
/// decides by the bytes alone whether a file is one whole PNG or JPEG within the limits. The files are made in
/// <see cref="TestPng"/> and <see cref="TestJpeg"/>, each broken one by a single change.
/// </summary>
public sealed class CompanyLogoImagesTests
{
    private const string Unreadable = "company-logo.unreadable";

    private const string TypeNotAllowed = "company-logo.type-not-allowed";

    private const string DimensionsInvalid = "company-logo.dimensions-invalid";

    private static void AssertAccepted(string what, byte[] file, string mediaType, int width, int height)
    {
        var check = CompanyLogoImages.Check(file);

        Assert.True(check == new CompanyLogoCheck(mediaType, width, height, null), $"{what}: must be accepted as {mediaType} {width} x {height}, got {check}");
    }

    private static void AssertRefused(string what, byte[] file, string code)
    {
        var error = CompanyLogoImages.Check(file).Error;

        Assert.True(error?.Code == code && error.Field == "file", $"{what}: must be refused {code} (file), got {error?.Code ?? "accepted"} ({error?.Field})");
    }

    // --- CL1, CL2 and the list "Valid and accepted" --------------------------------------------------------------------

    [Fact]
    public void The_limits_are_256_KiB_and_2000_pixels()
    {
        Assert.Equal(262_144, CompanyLogoImages.MaxBytes);
        Assert.Equal(2_000, CompanyLogoImages.MaxPixels);
    }

    [Fact]
    public void CL1_CL2_a_png_and_a_jpeg_are_known_by_their_bytes_with_their_size()
    {
        // [SCENARIO] CL1, CL2
        AssertAccepted("P1", LogoFiles.P1, "image/png", 400, 120);
        AssertAccepted("J1", LogoFiles.J1, "image/jpeg", 64, 24);
    }

    [Fact]
    public void CL12_pngs_of_every_allowed_colour_type_and_bit_depth_are_accepted_plain_and_interlaced()
    {
        // [SCENARIO] CL12, valid files. Odd sizes, so rows end inside a byte and Adam7's passes differ in size.
        foreach (var (colour, depth) in TestPng.Formats)
        {
            foreach (var interlace in new[] { 0, 1 })
            {
                foreach (var (width, height) in new[] { (1, 1), (3, 5), (13, 9), (100, 33) })
                {
                    AssertAccepted($"colour {colour}, depth {depth}, interlace {interlace}", TestPng.Create(width, height, colour, depth, interlace), "image/png", width, height);
                }
            }
        }
    }

    [Fact]
    public void CL12_a_colour_type_and_bit_depth_that_png_does_not_have_together_are_refused()
    {
        for (var colour = 0; colour < 8; colour++)
        {
            foreach (var depth in new[] { 0, 1, 2, 3, 4, 8, 16, 32 }.Where(d => !TestPng.Formats.Contains((colour, d))))
            {
                AssertRefused($"colour {colour}, depth {depth}", TestPng.File(TestPng.Header(8, 8, colour, depth), TestPng.PaletteChunk(1), TestPng.Data(TestPng.Pixels(8, 8, colour, depth)), TestPng.End()), Unreadable);
            }
        }
    }

    [Fact]
    public void CL12_a_png_with_its_data_in_two_chunks_is_accepted()
    {
        var zlib = TestPng.Zlib(TestPng.Pixels(40, 12));

        AssertAccepted("two IDAT", TestPng.File(TestPng.Header(40, 12), TestPng.Chunk("IDAT", zlib[..9]), TestPng.Chunk("IDAT", zlib[9..]), TestPng.End()), "image/png", 40, 12);
    }

    [Fact]
    public void CL12_every_row_filter_from_0_to_4_is_accepted()
    {
        var pixels = TestPng.Pixels(40, 12);
        for (var row = 0; row < 12; row++)
        {
            pixels[row * ((40 * 3) + 1)] = (byte)(row % 5);
        }

        AssertAccepted("filters 0 to 4", TestPng.File(TestPng.Header(40, 12), TestPng.Data(pixels), TestPng.End()), "image/png", 40, 12);
    }

    [Fact]
    public void CL12_baseline_extended_and_progressive_jpegs_are_accepted_grey_and_in_colour()
    {
        foreach (var frame in new[] { TestJpeg.Sof0, TestJpeg.Sof1, TestJpeg.Sof2 })
        {
            AssertAccepted($"SOF {frame:X2} colour", TestJpeg.Create(50, 30, 3, frame), "image/jpeg", 50, 30);
            AssertAccepted($"SOF {frame:X2} grey", TestJpeg.Create(300, 7, 1, frame), "image/jpeg", 300, 7);
        }
    }

    [Fact]
    public void CL12_a_jpeg_with_an_exif_thumbnail_and_one_with_a_fill_byte_are_accepted_with_the_size_of_the_picture_itself()
    {
        // The thumbnail is a whole JPEG of 16 x 8 with its own FF D8, frame header and FF D9.
        AssertAccepted("EXIF", TestJpeg.With(TestJpeg.Exif()), "image/jpeg", 64, 24);
        AssertAccepted("fill byte", TestJpeg.With([0xFF]), "image/jpeg", 64, 24);
    }

    [Fact]
    public void Hidden_information_in_ancillary_chunks_does_not_refuse_a_png()
    {
        // Decision 11: a camera's place and texts are kept. A text that looks like a script is only text.
        var file = TestPng.File(
            TestPng.Header(40, 12), TestPng.Text(TestJpeg.Place), TestPng.Text("<script>alert(1)</script>"), TestPng.Chunk("eXIf", [.. "II*\0"u8, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
            TestPng.Data(TestPng.Pixels(40, 12)), TestPng.End());

        AssertAccepted("ancillary chunks", file, "image/png", 40, 12);
    }

    [Fact]
    public void An_animated_png_is_accepted_as_its_still_picture()
    {
        // Erratum, decided by the orchestrator, 22 Dec 2026 (decision 3): the animation's chunks are ancillary.
        var zlib = TestPng.Zlib(TestPng.Pixels(40, 12));
        byte[] Frame(byte sequence) => TestPng.Chunk("fcTL", [0, 0, 0, sequence, 0, 0, 0, 40, 0, 0, 0, 12, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 10, 0, 0]);
        var file = TestPng.File(
            TestPng.Header(40, 12), TestPng.Chunk("acTL", [0, 0, 0, 2, 0, 0, 0, 0]), Frame(0), TestPng.Chunk("IDAT", zlib), Frame(1), TestPng.Chunk("fdAT", [0, 0, 0, 2, .. zlib]), TestPng.End());

        AssertAccepted("animated", file, "image/png", 40, 12);
    }

    // --- CL9, CL13: other kinds --------------------------------------------------------------------------------------------

    public static TheoryData<string> OtherKinds => [.. LogoFiles.OtherKinds.Keys];

    [Theory]
    [MemberData(nameof(OtherKinds))]
    public void CL9_a_file_that_is_no_png_or_jpeg_is_refused_by_its_type(string file) => AssertRefused(file, LogoFiles.OtherKinds[file], TypeNotAllowed);

    [Fact]
    public void CL13_cmyk_lossless_arithmetic_and_12_bit_jpegs_are_refused_by_their_type()
    {
        // [SCENARIO] CL13
        AssertRefused("4 components", TestJpeg.Create(components: 4), TypeNotAllowed);
        AssertRefused("SOF3", TestJpeg.Create(frame: 0xC3), TypeNotAllowed);
        AssertRefused("SOF9", TestJpeg.Create(frame: 0xC9), TypeNotAllowed);
        AssertRefused("12 bits", [.. TestJpeg.Start, .. TestJpeg.Quantization(), .. TestJpeg.Frame(64, 24, 3, TestJpeg.Sof1, precision: 12), .. TestJpeg.Huffman(), .. TestJpeg.Scan(3), .. TestJpeg.Entropy(64, 24, 3), .. TestJpeg.Finish], TypeNotAllowed);
    }

    // --- CL11: dimensions --------------------------------------------------------------------------------------------------

    [Fact]
    public void CL11_a_side_is_1_to_2000_pixels()
    {
        // [SCENARIO] CL11
        AssertAccepted("2,000 x 1", TestPng.Create(2_000, 1), "image/png", 2_000, 1);
        AssertAccepted("1 x 2,000", TestPng.Create(1, 2_000), "image/png", 1, 2_000);
        AssertRefused("2,001 x 1", TestPng.Create(2_001, 1), DimensionsInvalid);
        AssertRefused("1 x 2,001", TestPng.Create(1, 2_001), DimensionsInvalid);
        AssertRefused("0 x 10", TestPng.Create(0, 10), DimensionsInvalid);
        AssertRefused("10 x 0", TestPng.Create(10, 0), DimensionsInvalid);
        AssertAccepted("jpeg 2,000 x 8", TestJpeg.Create(2_000, 8, 1), "image/jpeg", 2_000, 8);
        AssertRefused("jpeg 2,001 x 8", TestJpeg.Create(2_001, 8, 1), DimensionsInvalid);
        AssertRefused("jpeg 8 x 2,001", TestJpeg.Create(8, 2_001, 1), DimensionsInvalid);
        AssertRefused("jpeg 0 x 8", TestJpeg.Create(0, 8, 1), DimensionsInvalid);
    }

    [Fact]
    public void A_small_file_with_a_huge_picture_is_refused_by_its_dimensions()
    {
        // A whole, sound picture of 12,000 x 12,000 pixels (18 MB unpacked) in some 20 KB; and headers that claim the most a PNG can.
        var whole = TestPng.File(TestPng.Header(12_000, 12_000, TestPng.Grey, 1), TestPng.Data(new byte[12_000 * 1_501]), TestPng.End());
        Assert.True(whole.Length < CompanyLogoImages.MaxBytes);

        AssertRefused("12,000 x 12,000", whole, DimensionsInvalid);
        AssertRefused("the largest header", TestPng.File(TestPng.Header(int.MaxValue, int.MaxValue, TestPng.Rgba, 16), TestPng.Data(new byte[100]), TestPng.End()), DimensionsInvalid);
        AssertRefused("a negative header", TestPng.File(TestPng.Header(-1, -1), TestPng.Data(new byte[100]), TestPng.End()), DimensionsInvalid);
        AssertRefused("jpeg 65,535 x 65,535", [.. TestJpeg.Start, .. TestJpeg.Quantization(), .. TestJpeg.Frame(65_535, 65_535, 3), .. TestJpeg.Huffman(), .. TestJpeg.Scan(3), .. TestJpeg.Entropy(64, 24, 3), .. TestJpeg.Finish], DimensionsInvalid);
    }

    // --- CL12: unreadable --------------------------------------------------------------------------------------------------

    public static TheoryData<string> UnreadableFiles => [.. LogoFiles.Unreadable.Keys];

    [Theory]
    [MemberData(nameof(UnreadableFiles))]
    public void CL12_a_file_that_is_not_one_whole_sound_image_is_refused(string file) => AssertRefused(file, LogoFiles.Unreadable[file], Unreadable);

    [Fact]
    public void A_bomb_is_refused_without_unpacking_it()
    {
        // [INVARIANT] Check never unpacks more than one byte past the size the header implies. Measured against unpacking the
        // same data whole, on the same machine at the same time, so a loaded machine does not decide.
        var bomb = TestPng.Bomb();
        Assert.InRange(bomb.Length, 150_000, CompanyLogoImages.MaxBytes);
        CompanyLogoImages.Check(bomb);

        var whole = Fastest(() =>
        {
            using var zlib = new ZLibStream(new MemoryStream(bomb, 41, bomb.Length - 41 - 16), CompressionMode.Decompress);
            var buffer = new byte[81_920];
            var total = 0L;
            for (int read; (read = zlib.Read(buffer)) > 0; total += read)
            {
            }

            Assert.Equal(200_000_000, total);
        });
        var before = GC.GetAllocatedBytesForCurrentThread();
        var check = Fastest(() => CompanyLogoImages.Check(bomb));
        var allocated = (GC.GetAllocatedBytesForCurrentThread() - before) / 5;

        Assert.True(check < whole / 5, $"Check took {check.TotalMilliseconds} ms; unpacking all of it takes {whole.TotalMilliseconds} ms.");
        Assert.True(allocated < 2_000_000, $"Check allocated {allocated} bytes for a picture of one pixel.");
    }

    private static TimeSpan Fastest(Action action) => Enumerable.Range(0, 5).Min(_ =>
    {
        var watch = Stopwatch.StartNew();
        action();
        return watch.Elapsed;
    });

    // --- Properties ----------------------------------------------------------------------------------------------------------

    /// <summary>Valid files of both kinds, small so that the properties can try many.</summary>
    private static readonly byte[][] Valid =
    [
        TestPng.Create(17, 9), TestPng.Create(9, 17, TestPng.Palette, 4), TestPng.Create(11, 11, TestPng.Rgba, 16, interlace: 1), TestPng.Create(1, 1, TestPng.Grey, 1, interlace: 1),
        TestJpeg.Create(40, 16), TestJpeg.Create(16, 16, 1, TestJpeg.Sof2), TestJpeg.With(TestJpeg.Exif()),
    ];

    private static bool IsPng(byte[] file) => file.AsSpan().StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

    private static bool IsJpeg(byte[] file) => file.AsSpan().StartsWith((byte[])[0xFF, 0xD8]);

    [Fact]
    public void Property_a_valid_file_cut_at_any_point_is_refused()
    {
        // [INVARIANT] Every cut of every file; a JPEG whose cut happens to end in FF D9 (its thumbnail's) may pass.
        foreach (var file in Valid)
        {
            Assert.Null(CompanyLogoImages.Check(file).Error);
            for (var length = 0; length < file.Length; length++)
            {
                var cut = file[..length];
                if (IsPng(file) || !cut.AsSpan().EndsWith((byte[])[0xFF, 0xD9]))
                {
                    Assert.True(CompanyLogoImages.Check(cut).Error is not null, $"Accepted {length} of {file.Length} bytes.");
                }
            }
        }
    }

    [Fact]
    public void Property_a_valid_png_with_any_one_byte_changed_is_refused()
    {
        // [INVARIANT] Every byte of every PNG, each changed in one bit and at random.
        foreach (var file in Valid.Where(IsPng))
        {
            Gen.Select(Gen.Int[0, file.Length - 1], Gen.Int[1, 255]).Sample((at, change) => Refused(file, at, change), iter: 500);
            for (var at = 0; at < file.Length; at++)
            {
                Assert.True(Refused(file, at, 1 << (at % 8)), $"Accepted with byte {at} of {file.Length} changed.");
            }
        }

        static bool Refused(byte[] file, int at, int change)
        {
            var changed = (byte[])file.Clone();
            changed[at] ^= (byte)change;
            return CompanyLogoImages.Check(changed).Error is not null;
        }
    }

    [Fact]
    public void Property_check_never_throws_and_accepts_only_what_starts_as_a_png_or_jpeg()
    {
        // [INVARIANT] Random bytes, random bytes after a real beginning, and valid files with a random piece replaced or left
        // out. An accepted file is within the limits, of the type of its first bytes, and the answer is the same each time.
        var noise = Gen.Byte.Array[0, 400];
        var valid = Gen.OneOf(Valid);
        var file = Gen.OneOf(
            noise,
            Gen.Select(valid, Gen.Int[2, 60], noise, (v, keep, rest) => (byte[])[.. v[..Math.Min(keep, v.Length)], .. rest]),
            Gen.Select(valid, Gen.Double[0, 1], Gen.Int[0, 40], Gen.Byte.Array[0, 40], (v, at, drop, put) =>
            {
                var start = (int)(at * v.Length);
                return (byte[])[.. v[..start], .. put, .. v[Math.Min(v.Length, start + drop)..]];
            }));

        file.Sample(
            bytes =>
            {
                var check = CompanyLogoImages.Check(bytes);
                Assert.Equal(DocumentsTestData.Json(check), DocumentsTestData.Json(CompanyLogoImages.Check(bytes)));
                if (check.Error is null)
                {
                    Assert.Equal(IsPng(bytes) ? "image/png" : IsJpeg(bytes) ? "image/jpeg" : "neither", check.MediaType);
                    Assert.InRange(check.Width, 1, 2_000);
                    Assert.InRange(check.Height, 1, 2_000);
                }
                else
                {
                    Assert.StartsWith("company-logo.", check.Error.Code, StringComparison.Ordinal);
                }
            },
            iter: 20_000);
    }

    // --- The data: URI ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_data_uri_is_the_media_type_and_the_exact_bytes()
    {
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(LogoFiles.P1), CompanyLogoImages.DataUri("image/png", LogoFiles.P1));
        Assert.Equal("data:image/jpeg;base64," + Convert.ToBase64String(LogoFiles.J1), CompanyLogoImages.DataUri("image/jpeg", LogoFiles.J1));
    }
}
