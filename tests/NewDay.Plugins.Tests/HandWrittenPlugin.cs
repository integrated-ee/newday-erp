using System.Text;

namespace NewDay.Plugins.Tests;

/// <summary>
/// A plugin of a few instructions for the tests of the time limit (#1046). It is written by hand, so nothing has to be compiled.
/// Each export returns 0 and asks the host for the stream that the call's input names (the request of <c>read_stream</c>).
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

    // call read_stream(input_offset())
    private static readonly byte[] ReadTheInput = [0x10, 0x00, 0x10, 0x03];

    // i32.const 0, end
    private static readonly byte[] ReturnZero = [0x41, 0x00, 0x0B];

    // drop
    private const byte Drop = 0x1A;

    // loop (no result), ..., br 0, end
    private static byte[] Endless(params byte[] body) => [0x03, 0x40, .. body, 0x0C, 0x00, 0x0B];

    /// <summary>The module.</summary>
    public static byte[] Wasm { get; } = Module(
        // (local i64) local.tee 0 of the answer, output_set(answer, length(answer))
        (Read, [0x01, 0x01, 0x7E, .. ReadTheInput, 0x22, 0x00, 0x20, 0x00, 0x10, 0x01, 0x10, 0x02, .. ReturnZero]),
        (Hang, [0x00, .. Endless(), .. ReturnZero]),
        (ReadThenHang, [0x00, .. ReadTheInput, Drop, .. Endless(), .. ReturnZero]),
        (ReadWithoutEnd, [0x00, .. Endless([.. ReadTheInput, Drop]), .. ReturnZero]));

    private static byte[] Module(params (string Export, byte[] Body)[] functions) =>
    [
        0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,

        // Types: 0 () -> i64, 1 (i64) -> i64, 2 (i64, i64) -> (), 3 () -> i32
        .. Section(0x01, [0x04, 0x60, 0x00, 0x01, 0x7E, 0x60, 0x01, 0x7E, 0x01, 0x7E, 0x60, 0x02, 0x7E, 0x7E, 0x00, 0x60, 0x00, 0x01, 0x7F]),

        // Imported functions 0 to 3
        .. Section(0x02,
        [
            0x04,
            .. Import("extism:host/env", "input_offset", type: 0),
            .. Import("extism:host/env", "length", type: 1),
            .. Import("extism:host/env", "output_set", type: 2),
            .. Import("extism:host/user", WasmHostFunctions.ReadStream, type: 1),
        ]),

        // Its own functions, from 4 on, all () -> i32, each exported under its name
        .. Section(0x03, [(byte)functions.Length, .. functions.Select(_ => (byte)3)]),
        .. Section(0x07, [(byte)functions.Length, .. functions.SelectMany((f, i) => (byte[])[.. Name(f.Export), 0x00, (byte)(4 + i)])]),
        .. Section(0x0A, [(byte)functions.Length, .. functions.SelectMany(f => (byte[])[.. Size(f.Body.Length), .. f.Body])]),
    ];

    private static byte[] Section(byte id, byte[] content) => [id, .. Size(content.Length), .. content];

    private static byte[] Import(string module, string name, byte type) => [.. Name(module), .. Name(name), 0x00, type];

    private static byte[] Name(string name) => [.. Size(name.Length), .. Encoding.ASCII.GetBytes(name)];

    // LEB128, up to 16,383
    private static byte[] Size(int length) => length < 0x80 ? [(byte)length] : [(byte)((length & 0x7F) | 0x80), (byte)(length >> 7)];
}
