using NewDay.Kernel;

namespace NewDay.Modules.Documents;

// The public signatures of docs/specs/invoice-logo-and-address.md increment B (#503). Nothing here is implemented or
// registered yet.

/// <summary>
/// Makes a stored image the company's logo (record <see cref="DocumentStreams.CompanyLogo"/>). Internal: only the
/// route <c>POST /documents/logo</c> runs it, after it has checked and stored the bytes.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Sha256">The stored content's hash, 64 lowercase hex.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="MediaType"><c>image/png</c> or <c>image/jpeg</c>.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
[ContractName("documents.set-company-logo")]
[InternalCommand]
[Label("en", "Set company logo")]
[Label("et", "Määra ettevõtte logo")]
public sealed record SetCompanyLogo(
    Guid CommandId,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string Sha256,
    [Label("en", "Length"), Label("et", "Pikkus")] long Length,
    [Label("en", "Media type"), Label("et", "Meediatüüp")] string MediaType,
    [Label("en", "Width"), Label("et", "Laius")] int Width,
    [Label("en", "Height"), Label("et", "Kõrgus")] int Height) : Command(CommandId);

/// <summary>Removes the company's logo. Documents already issued keep theirs.</summary>
/// <param name="CommandId">The idempotency key.</param>
[ContractName("documents.clear-company-logo")]
[Label("en", "Remove company logo")]
[Label("et", "Eemalda ettevõtte logo")]
public sealed record ClearCompanyLogo(Guid CommandId) : Command(CommandId);

/// <summary>The company's logo: a reference to its bytes in the content store.</summary>
/// <param name="Sha256">The content's hash.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="MediaType">Its media type, decided from the bytes.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
[Label("en", "Company logo")]
[Label("et", "Ettevõtte logo")]
public sealed record CompanyLogo(
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string Sha256,
    [Label("en", "Length"), Label("et", "Pikkus")] long Length,
    [Label("en", "Media type"), Label("et", "Meediatüüp")] string MediaType,
    [Label("en", "Width"), Label("et", "Laius")] int Width,
    [Label("en", "Height"), Label("et", "Kõrgus")] int Height);

/// <summary>The logo record.</summary>
/// <param name="Logo">The logo, or null after a clear.</param>
public sealed record CompanyLogoState(CompanyLogo? Logo);

/// <summary>The logo a document was issued with.</summary>
/// <param name="Sha256">The content's hash.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="MediaType">Its media type.</param>
[Label("en", "Logo")]
[Label("et", "Logo")]
public sealed record IssuedLogo(
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string Sha256,
    [Label("en", "Length"), Label("et", "Pikkus")] long Length,
    [Label("en", "Media type"), Label("et", "Meediatüüp")] string MediaType);

/// <summary>What <see cref="CompanyLogoImages.Check"/> found.</summary>
/// <param name="MediaType">The media type by the bytes, or null when refused before it was known.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Error">Why the file is refused, or null when it is accepted.</param>
public sealed record CompanyLogoCheck(string? MediaType, int Width, int Height, TypedError? Error);

/// <summary>Checks a logo file by its bytes, without an image library. Pure.</summary>
public static class CompanyLogoImages
{
    /// <summary>The largest file.</summary>
    public const long MaxBytes = 262_144;

    /// <summary>The most pixels a side.</summary>
    public const int MaxPixels = 2_000;

    /// <summary>Whether <paramref name="content"/> is one whole PNG or JPEG image within the limits (decision B3).</summary>
    /// <param name="content">The file's bytes.</param>
    public static CompanyLogoCheck Check(ReadOnlySpan<byte> content) => throw new NotImplementedException("#503 B");

    /// <summary>The <c>data:</c> URI a template prints.</summary>
    /// <param name="mediaType">The media type.</param>
    /// <param name="content">The bytes.</param>
    public static string DataUri(string mediaType, ReadOnlySpan<byte> content) => throw new NotImplementedException("#503 B");
}

/// <summary>The query of <c>POST /documents/logo</c>.</summary>
/// <param name="Simulate">True checks the file and simulates the change; nothing is written.</param>
public sealed record LogoUploadQuery([Hint("en", "true checks the file and simulates the change; nothing is written.")] bool? Simulate);

/// <summary>The answer of <c>POST /documents/logo</c>.</summary>
/// <param name="Sha256">The file's hash.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="MediaType">Its media type, decided from the bytes.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Changed">Whether the logo changed (or, simulated, would change).</param>
/// <param name="ApprovalId">The approval the change waits for, or null.</param>
public sealed record CompanyLogoUploaded(
    string Sha256, long Length, string MediaType, int Width, int Height, bool Changed, Guid? ApprovalId = null);
