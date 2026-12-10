using System.Text;

namespace NewDay.Plugins;

/// <summary>One import entry declared in a WebAssembly binary's import section (section 2).</summary>
/// <param name="Module">The imported module namespace (e.g. <c>extism:host/env</c>, <c>wasi_snapshot_preview1</c>).</param>
/// <param name="Name">The imported symbol name.</param>
/// <param name="Kind">WebAssembly import kind (0 = func, 1 = table, 2 = mem, 3 = global).</param>
public sealed record WasmImport(string Module, string Name, byte Kind);

/// <summary>One export entry declared in a WebAssembly binary's export section (section 7).</summary>
/// <param name="Name">The exported symbol name.</param>
/// <param name="Kind">WebAssembly export kind (0 = func, 1 = table, 2 = mem, 3 = global).</param>
public sealed record WasmExport(string Name, byte Kind);

/// <summary>Summary of imports and exports parsed directly from a WebAssembly binary.</summary>
/// <param name="Imports">All declared imports.</param>
/// <param name="Exports">All declared exports.</param>
public sealed record WasmModuleInfo(IReadOnlyList<WasmImport> Imports, IReadOnlyList<WasmExport> Exports)
{
    /// <summary>True when the module imports any symbol from <c>wasi_snapshot_preview1</c> or <c>wasi_unstable</c>.</summary>
    public bool ImportsWasi => Imports.Any(i =>
        string.Equals(i.Module, "wasi_snapshot_preview1", StringComparison.Ordinal)
        || string.Equals(i.Module, "wasi_unstable", StringComparison.Ordinal));

    /// <summary>True when the module exports a function (<c>Kind == 0</c>) with the exact name <paramref name="functionName"/>.</summary>
    /// <param name="functionName">The function export name.</param>
    public bool ExportsFunction(string functionName) =>
        Exports.Any(e => e.Kind == 0 && string.Equals(e.Name, functionName, StringComparison.Ordinal));
}

/// <summary>
/// Minimal, zero-dependency WebAssembly binary parser (WebAssembly Core Specification 1.0/2.0).
/// Reads magic header, version, section 2 (Import) and section 7 (Export) so install-time verification can reject
/// WASI imports, disallowed host imports and missing hook exports before handing untrusted bytecode to Wasmtime.
/// </summary>
public static class WasmBinaryInspector
{
    private const byte SectionImport = 2;
    private const byte SectionExport = 7;

    /// <summary>Attempts to inspect a WebAssembly binary; returns false with an explanation when malformed.</summary>
    /// <param name="wasm">Raw WebAssembly bytes.</param>
    /// <param name="info">Parsed imports and exports on success.</param>
    /// <param name="error">Reason for failure when returning false.</param>
    public static bool TryInspect(ReadOnlySpan<byte> wasm, out WasmModuleInfo? info, out string? error)
    {
        info = null;
        error = null;
        if (wasm.Length < 8)
        {
            error = "WebAssembly binary is shorter than the 8-byte header.";
            return false;
        }

        if (wasm[0] != 0x00 || wasm[1] != 0x61 || wasm[2] != 0x73 || wasm[3] != 0x6D)
        {
            error = "Missing WebAssembly magic header (\\0asm).";
            return false;
        }

        if (wasm[4] != 0x01 || wasm[5] != 0x00 || wasm[6] != 0x00 || wasm[7] != 0x00)
        {
            error = "Unsupported WebAssembly binary version (expected 1).";
            return false;
        }

        var imports = new List<WasmImport>();
        var exports = new List<WasmExport>();
        var offset = 8;

        while (offset < wasm.Length)
        {
            var sectionId = wasm[offset++];
            if (!TryReadVarUInt32(wasm, ref offset, out var sectionSize))
            {
                error = "Truncated WebAssembly section size.";
                return false;
            }

            if (sectionSize > (uint)(wasm.Length - offset))
            {
                error = $"WebAssembly section {sectionId} extends past end of binary.";
                return false;
            }

            var sectionEnd = offset + (int)sectionSize;
            var section = wasm.Slice(offset, (int)sectionSize);
            if (sectionId == SectionImport)
            {
                if (!TryParseImportSection(section, imports, out error))
                {
                    return false;
                }
            }
            else if (sectionId == SectionExport)
            {
                if (!TryParseExportSection(section, exports, out error))
                {
                    return false;
                }
            }

            offset = sectionEnd;
        }

        info = new WasmModuleInfo(imports, exports);
        return true;
    }

    private static bool TryParseImportSection(ReadOnlySpan<byte> section, List<WasmImport> imports, out string? error)
    {
        error = null;
        var pos = 0;
        if (!TryReadVarUInt32(section, ref pos, out var count))
        {
            error = "Malformed WebAssembly import section count.";
            return false;
        }

        for (uint i = 0; i < count; i++)
        {
            if (!TryReadName(section, ref pos, out var module) || !TryReadName(section, ref pos, out var name))
            {
                error = "Malformed WebAssembly import name.";
                return false;
            }

            if (pos >= section.Length)
            {
                error = "Truncated WebAssembly import descriptor.";
                return false;
            }

            var kind = section[pos++];
            switch (kind)
            {
                case 0x00: // func: typeidx
                    if (!TryReadVarUInt32(section, ref pos, out _))
                    {
                        error = "Truncated function import type index.";
                        return false;
                    }

                    break;
                case 0x01: // table: reftype + limits
                    if (pos >= section.Length)
                    {
                        error = "Truncated table import.";
                        return false;
                    }

                    pos++; // reftype
                    if (!TrySkipLimits(section, ref pos))
                    {
                        error = "Truncated table import limits.";
                        return false;
                    }

                    break;
                case 0x02: // mem: limits
                    if (!TrySkipLimits(section, ref pos))
                    {
                        error = "Truncated memory import limits.";
                        return false;
                    }

                    break;
                case 0x03: // global: valtype + mut
                    if (pos + 2 > section.Length)
                    {
                        error = "Truncated global import.";
                        return false;
                    }

                    pos += 2;
                    break;
                case 0x04: // tag (exception handling proposal): attribute + typeidx
                    if (pos >= section.Length)
                    {
                        error = "Truncated tag import.";
                        return false;
                    }

                    pos++;
                    if (!TryReadVarUInt32(section, ref pos, out _))
                    {
                        error = "Truncated tag import type index.";
                        return false;
                    }

                    break;
                default:
                    error = $"Unknown WebAssembly import kind 0x{kind:X2}.";
                    return false;
            }

            imports.Add(new WasmImport(module, name, kind));
        }

        return true;
    }

    private static bool TryParseExportSection(ReadOnlySpan<byte> section, List<WasmExport> exports, out string? error)
    {
        error = null;
        var pos = 0;
        if (!TryReadVarUInt32(section, ref pos, out var count))
        {
            error = "Malformed WebAssembly export section count.";
            return false;
        }

        for (uint i = 0; i < count; i++)
        {
            if (!TryReadName(section, ref pos, out var name))
            {
                error = "Malformed WebAssembly export name.";
                return false;
            }

            if (pos >= section.Length)
            {
                error = "Truncated WebAssembly export descriptor.";
                return false;
            }

            var kind = section[pos++];
            if (!TryReadVarUInt32(section, ref pos, out _))
            {
                error = "Truncated WebAssembly export index.";
                return false;
            }

            exports.Add(new WasmExport(name, kind));
        }

        return true;
    }

    private static bool TrySkipLimits(ReadOnlySpan<byte> data, ref int pos)
    {
        if (pos >= data.Length)
        {
            return false;
        }

        var flags = data[pos++];
        if (!TryReadVarUInt32(data, ref pos, out _))
        {
            return false;
        }

        // Bit 0 set means max is present (works for both 32-bit and shared memories).
        if ((flags & 0x01) != 0 && !TryReadVarUInt32(data, ref pos, out _))
        {
            return false;
        }

        return true;
    }

    private static bool TryReadName(ReadOnlySpan<byte> data, ref int pos, out string value)
    {
        value = string.Empty;
        if (!TryReadVarUInt32(data, ref pos, out var length) || length > (uint)(data.Length - pos))
        {
            return false;
        }

        value = Encoding.UTF8.GetString(data.Slice(pos, (int)length));
        pos += (int)length;
        return true;
    }

    private static bool TryReadVarUInt32(ReadOnlySpan<byte> data, ref int pos, out uint value)
    {
        value = 0;
        var shift = 0;
        while (pos < data.Length && shift < 35)
        {
            var b = data[pos++];
            value |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return true;
            }

            shift += 7;
        }

        return false;
    }
}
