using System.Text;

namespace NewDay.Plugins.Tests;

/// <summary>
/// A plugin of a few instructions for the tests of the time limit (#1046). It is written by hand, so nothing has to be compiled.
/// The exports that read ask the host for the stream that the call's input names (the request of <c>read_stream</c>).
/// </summary>
internal static class HandWrittenPlugin
{
    /// <summary>Reads once and answers with what the host said.</summary>
    public const string Read = "read";

    /// <summary>Never ends and asks for nothing.</summary>
    public const string Hang = "hang";

    /// <summary>Reads once and then never ends.</summary>
    public const string ReadThenHang = "read_then_hang";

    /// <summary>Reads without end.</summary>
    public const string ReadWithoutEnd = "read_without_end";

    /// <summary>Does what WebAssembly does not allow.</summary>
    public const string Trap = "trap";

    /// <summary>Fails with the call's input as its error.</summary>
    public const string FailWithTheInput = "fail_with_the_input";

    /// <summary>Reads once, uses about 500,000 instructions, and fails with what the host said as its error.</summary>
    public const string ReadCountAndFail = "read_count_and_fail";

    /// <summary>Reads once and then asks for 2,000 pages of memory more.</summary>
    public const string ReadThenGrow = "read_then_grow";

    // call read_stream(input_offset())
    private static readonly byte[] ReadTheInput = [0x10, 0x00, 0x10, 0x04];

    // i32.const 0, end
    private static readonly byte[] ReturnZero = [0x41, 0x00, 0x0B];

    // i32.const 1, end
    private static readonly byte[] ReturnOne = [0x41, 0x01, 0x0B];

    // drop
    private const byte Drop = 0x1A;

    // (local i32) local 0 = 250,000,000; loop, local 0 = local 0 - 1, br_if 0 while it is not 0, end; end
    private static readonly byte[] CountDown =
        [0x01, 0x01, 0x7F, 0x41, 0x80, 0xE5, 0x9A, 0xF7, 0x00, 0x21, 0x00, 0x03, 0x40, 0x20, 0x00, 0x41, 0x01, 0x6B, 0x22, 0x00, 0x0D, 0x00, 0x0B, 0x0B];

    private static readonly (string Export, byte[] Body)[] Functions =
    [
        // (local i64) local.tee 0 of the answer, output_set(answer, length(answer))
        (Read, [0x01, 0x01, 0x7E, .. ReadTheInput, 0x22, 0x00, 0x20, 0x00, 0x10, 0x01, 0x10, 0x02, .. ReturnZero]),
        (Hang, [0x00, .. Endless(), .. ReturnZero]),
        (ReadThenHang, [0x00, .. ReadTheInput, Drop, .. Endless(), .. ReturnZero]),
        (ReadWithoutEnd, [0x00, .. Endless([.. ReadTheInput, Drop]), .. ReturnZero]),
        (Trap, [0x00, 0x00, 0x0B]),

        // error_set(input_offset())
        (FailWithTheInput, [0x00, 0x10, 0x00, 0x10, 0x03, .. ReturnOne]),

        // (local i64 i32) local 0 = the answer; local 1 = 100,000, counted down to 0; error_set(answer)
        (ReadCountAndFail,
        [
            0x02, 0x01, 0x7E, 0x01, 0x7F, .. ReadTheInput, 0x21, 0x00,
            0x41, 0xA0, 0x8D, 0x06, 0x21, 0x01, 0x03, 0x40, 0x20, 0x01, 0x41, 0x01, 0x6B, 0x22, 0x01, 0x0D, 0x00, 0x0B,
            0x20, 0x00, 0x10, 0x03, .. ReturnOne,
        ]),

        // memory.grow(2,000)
        (ReadThenGrow, [0x00, .. ReadTheInput, Drop, 0x41, 0xD0, 0x0F, 0x40, 0x00, Drop, .. ReturnZero]),
    ];

    /// <summary>The module.</summary>
    public static byte[] Wasm { get; } = Module(start: null);

    /// <summary>
    /// The same, but it counts down from 250,000,000 each time an instance is made, which takes longer than 20 ms on any machine.
    /// The function that does it is called "fuel_gauge", so an error that names it sounds like used-up fuel.
    /// </summary>
    public static byte[] SlowToStart { get; } = Module(start: CountDown);

    // loop (no result), ..., br 0, end
    private static byte[] Endless(params byte[] body) => [0x03, 0x40, .. body, 0x0C, 0x00, 0x0B];

    private static byte[] Module(byte[]? start)
    {
        const byte Imported = 5;
        var own = Functions.Select(f => f.Body).Concat(start is null ? [] : [start]).ToArray();
        return
        [
            0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,

            // Types: 0 () -> i64, 1 (i64) -> i64, 2 (i64, i64) -> (), 3 () -> i32, 4 (i64) -> (), 5 () -> ()
            .. Section(0x01,
            [
                0x06,
                0x60, 0x00, 0x01, 0x7E,
                0x60, 0x01, 0x7E, 0x01, 0x7E,
                0x60, 0x02, 0x7E, 0x7E, 0x00,
                0x60, 0x00, 0x01, 0x7F,
                0x60, 0x01, 0x7E, 0x00,
                0x60, 0x00, 0x00,
            ]),

            // Imported functions 0 to 4
            .. Section(0x02,
            [
                Imported,
                .. Import("extism:host/env", "input_offset", type: 0),
                .. Import("extism:host/env", "length", type: 1),
                .. Import("extism:host/env", "output_set", type: 2),
                .. Import("extism:host/env", "error_set", type: 4),
                .. Import("extism:host/user", WasmHostFunctions.ReadStream, type: 1),
            ]),

            // Its own functions, from 5 on: the exports, all () -> i32, and then the one that runs when an instance is made
            .. Section(0x03, [(byte)own.Length, .. Functions.Select(_ => (byte)3), .. start is null ? (byte[])[] : [5]]),

            // One page of memory
            .. Section(0x05, [0x01, 0x00, 0x01]),
            .. Section(0x07, [(byte)Functions.Length, .. Functions.SelectMany((f, i) => (byte[])[.. Name(f.Export), 0x00, (byte)(Imported + i)])]),
            .. start is null ? [] : Section(0x08, [(byte)(Imported + Functions.Length)]),
            .. Section(0x0A, [(byte)own.Length, .. own.SelectMany(body => (byte[])[.. Size(body.Length), .. body])]),

            // The name of the function that runs when an instance is made
            .. start is null ? [] : Section(0x00, [.. Name("name"), .. Section(0x01, [0x01, (byte)(Imported + Functions.Length), .. Name("fuel_gauge")])]),
        ];
    }

    private static byte[] Section(byte id, byte[] content) => [id, .. Size(content.Length), .. content];

    private static byte[] Import(string module, string name, byte type) => [.. Name(module), .. Name(name), 0x00, type];

    private static byte[] Name(string name) => [.. Size(name.Length), .. Encoding.ASCII.GetBytes(name)];

    // LEB128, up to 16,383
    private static byte[] Size(int length) => length < 0x80 ? [(byte)length] : [(byte)((length & 0x7F) | 0x80), (byte)(length >> 7)];
}
