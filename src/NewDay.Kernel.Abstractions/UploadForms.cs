namespace NewDay.Kernel;

/// <summary>
/// The multipart text fields of an upload route besides the file (spec docs/specs/mcp-parity.md decision 5): the
/// caller's reason, read with <c>ProvenanceEnvelope.ReadUploadReason</c>. Over MCP the upload tools take it as their
/// <c>reason</c> argument.
/// </summary>
/// <param name="Reason">Why the file is uploaded; an agent must give one.</param>
public sealed record UploadReasonForm(string? Reason);
