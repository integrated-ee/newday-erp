using NewDay.Kernel;

namespace NewDay.Modules.Documents;

// The company's logo (docs/specs/invoice-logo-and-address.md increment B, #503): its record, its two commands and the
// upload's answer. The file check is CompanyLogoImages, the routes are CompanyLogoServer.

/// <summary>
/// Makes a stored image the company's logo (record <see cref="DocumentStreams.CompanyLogo"/>). Internal: only the
/// route <c>POST /documents/logo</c> runs it, after it has checked and stored the bytes; a person who approves it needs
/// that route's operation.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Sha256">The stored content's hash, 64 lowercase hex.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="MediaType"><c>image/png</c> or <c>image/jpeg</c>.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
[ContractName("documents.set-company-logo")]
[InternalCommand(ApproverOperation = DocumentRoutes.LogoUploadOperation)]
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
[Label("en", "Company logo"), Label("et", "Ettevõtte logo")]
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

/// <summary>The logo commands' handlers (spec CL1–CL6, CL15a, CL20). Pure: they see the reference, never the bytes.</summary>
internal static class CompanyLogoHandlers
{
    /// <summary>Saves the logo; the current one again saves nothing.</summary>
    public static Decision Set(SetCompanyLogo command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        if (PersonRefusal(reads.Context.Actor) is { } refusal)
        {
            return Decision.Refuse(refusal);
        }

        // The route has checked the file; these are the bounds any checked file is within.
        var errors = new List<TypedError>();
        if (!ContentStore.IsSha256(command.Sha256))
        {
            errors.Add(new TypedError(DocumentErrors.LogoUnreadable, "The logo's hash is not a SHA-256 in 64 lowercase hex characters.", "sha256", "sha256-lowercase-hex"));
        }

        if (command.Length < 1)
        {
            errors.Add(new TypedError(DocumentErrors.LogoEmpty, "The logo's file is empty.", "length", "file-not-empty"));
        }
        else if (command.Length > CompanyLogoImages.MaxBytes)
        {
            errors.Add(CompanyLogoImages.TooLarge("length"));
        }

        if (command.MediaType is not (CompanyLogoImages.Png or CompanyLogoImages.Jpeg))
        {
            errors.Add(CompanyLogoImages.TypeNotAllowed("The logo's media type is image/png or image/jpeg.", "mediaType"));
        }

        if (command.Width is < 1 or > CompanyLogoImages.MaxPixels)
        {
            errors.Add(CompanyLogoImages.DimensionsInvalid("width"));
        }

        if (command.Height is < 1 or > CompanyLogoImages.MaxPixels)
        {
            errors.Add(CompanyLogoImages.DimensionsInvalid("height"));
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Save(reads, new CompanyLogo(command.Sha256, command.Length, command.MediaType, command.Width, command.Height));
    }

    /// <summary>Saves a version without a logo; without a logo it saves nothing.</summary>
    public static Decision Clear(ClearCompanyLogo command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        return PersonRefusal(reads.Context.Actor) is { } refusal ? Decision.Refuse(refusal) : Save(reads, null);
    }

    /// <summary>
    /// The refusal of an agent or a plugin, also when it acts for a person; null for a person and for a system actor (in-process
    /// host code). The logo is printed seller data (decision B7, seller-master-data decision 12).
    /// </summary>
    /// <param name="actor">Who runs the command or calls the upload route.</param>
    internal static TypedError? PersonRefusal(Actor actor) => actor.Kind is ActorKind.Agent or ActorKind.Plugin
        ? new TypedError(DocumentErrors.LogoNeedsPerson, "Only a person can change the logo printed on the company's documents.", rule: "person-required")
        : null;

    private static Decision Save(IReadContext reads, CompanyLogo? logo)
    {
        var record = DocumentStreams.CompanyLogo(reads.Context.Company);
        return reads.Get<CompanyLogoState>(record)?.Logo == logo ? Decision.None : Decision.Save(record, new CompanyLogoState(logo));
    }
}
