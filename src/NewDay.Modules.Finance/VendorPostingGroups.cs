using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Creates a vendor posting group, e.g. <c>DOMESTIC</c>: the payables account of the vendors in it. The
/// payables account may be left empty and filled in later; posting then refuses with
/// <see cref="FinanceErrors.SetupMissingAccount"/>. Purchase lines name their expense account themselves,
/// so the group decides only the payables account (spec purchases P2).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique per company among vendor posting groups.</param>
/// <param name="Description">What the group is for; required.</param>
/// <param name="PayablesAccount">The payables account; must exist when given.</param>
[ContractName("posting.create-vendor-group")]
[Label("en", "Create vendor posting group")]
[Label("et", "Loo hankija konteerimisgrupp")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateVendorPostingGroup(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Payables account"), Label("et", "Hankijate võlgade konto"), Reference(FinanceReadNames.PostingAccount)] string? PayablesAccount = null) : Command(CommandId);

/// <summary>Changes a vendor posting group. Fields left null stay as they are; every change makes a new version.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The group code.</param>
/// <param name="Description">The new description, or null to keep it; must not be empty.</param>
/// <param name="PayablesAccount">The new payables account, or null to keep it; must exist.</param>
[ContractName("posting.update-vendor-group")]
[Label("en", "Change vendor posting group")]
[Label("et", "Muuda hankija konteerimisgruppi")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateVendorPostingGroup(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood"), Reference(FinanceReadNames.VendorPostingGroup)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Payables account"), Label("et", "Hankijate võlgade konto"), Reference(FinanceReadNames.PostingAccount)] string? PayablesAccount = null) : Command(CommandId);

/// <summary>A vendor posting group was created (version 1).</summary>
/// <param name="Code">The group code.</param>
/// <param name="Description">The description.</param>
/// <param name="PayablesAccount">The payables account, or null.</param>
[ContractName("posting.vendor-group-created")]
[Label("et", "Hankija konteerimisgrupp loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record VendorPostingGroupCreated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Payables account"), Label("et", "Hankijate võlgade konto")] string? PayablesAccount) : Event;

/// <summary>A vendor posting group changed; carries the whole new version.</summary>
/// <param name="Code">The group code.</param>
/// <param name="Version">The new version.</param>
/// <param name="Description">The description.</param>
/// <param name="PayablesAccount">The payables account, or null.</param>
[ContractName("posting.vendor-group-updated")]
[Label("et", "Hankija konteerimisgrupp muudetud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record VendorPostingGroupUpdated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Payables account"), Label("et", "Hankijate võlgade konto")] string? PayablesAccount) : Event;

/// <summary>The state of a vendor posting group (stream <see cref="FinanceStreams.VendorPostingGroup"/>).</summary>
/// <param name="Code">The group code.</param>
/// <param name="Description">The description.</param>
/// <param name="PayablesAccount">The payables account, or null when not set up.</param>
/// <param name="Version">The version.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record VendorPostingGroupState(string Code, string Description, string? PayablesAccount, long Version);

/// <summary>Handlers and projection of vendor posting groups (spec purchases P2, P3), the twins of the customer posting group handlers.</summary>
internal static class VendorPostingGroupHandlers
{
    public static Decision Create(CreateVendorPostingGroup c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (!Rules.IsCode(c.Code))
        {
            errors.Add(CodeInvalid(c.Code));
        }

        if (Rules.IsBlank(c.Description))
        {
            errors.Add(DescriptionRequired());
        }

        Rules.CheckOptionalAccount(company, c.PayablesAccount, "payablesAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, c.PayablesAccount, "payablesAccount", reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.VendorPostingGroup(company, c.Code);
        return reads.Get<VendorPostingGroupState>(stream) is not null
            ? Decision.Refuse(new TypedError(
                FinanceErrors.PostingGroupDuplicate,
                $"Vendor posting group {c.Code} already exists.",
                "code",
                "posting-group-unique",
                new SuggestedCommand(Rules.Name<UpdateVendorPostingGroup>(), "Change the existing group instead.")))
            : Decision.Emit(stream, new VendorPostingGroupCreated(c.Code, c.Description, c.PayablesAccount));
    }

    public static Decision Update(UpdateVendorPostingGroup c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = Rules.IsCode(c.Code) ? FinanceStreams.VendorPostingGroup(company, c.Code) : default;
        var state = Rules.IsCode(c.Code) ? reads.Get<VendorPostingGroupState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Vendor posting group '{c.Code}' does not exist.",
                "code",
                "posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateVendorPostingGroup>(), "Create the group first.")));
        }

        var errors = new List<TypedError>();
        if (c.Description is not null && Rules.IsBlank(c.Description))
        {
            errors.Add(DescriptionRequired());
        }

        Rules.CheckOptionalAccount(company, c.PayablesAccount, "payablesAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, c.PayablesAccount, "payablesAccount", reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var next = state with
        {
            Description = c.Description ?? state.Description,
            PayablesAccount = c.PayablesAccount ?? state.PayablesAccount,
        };

        return next == state
            ? Decision.None
            : Decision.Emit(stream, new VendorPostingGroupUpdated(state.Code, state.Version + 1, next.Description, next.PayablesAccount));
    }

    public static VendorPostingGroupState? Apply(VendorPostingGroupState? state, Event e) => e switch
    {
        VendorPostingGroupCreated c => new VendorPostingGroupState(c.Code, c.Description, c.PayablesAccount, 1),
        VendorPostingGroupUpdated u => new VendorPostingGroupState(u.Code, u.Description, u.PayablesAccount, u.Version),
        _ => state,
    };

    private static TypedError CodeInvalid(string? code) => new(
        FinanceErrors.PostingCodeInvalid, $"'{code}' is not a valid code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.", "code", "code-format");

    private static TypedError DescriptionRequired() => new(
        FinanceErrors.PostingDescriptionRequired, "A description is required.", "description", "description-required");
}
