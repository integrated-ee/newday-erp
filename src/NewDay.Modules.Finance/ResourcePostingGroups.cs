using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Creates a resource posting group, e.g. <c>CONSULTING</c>: groups resources for posting by naming an optional
/// product posting group (used for revenue and VAT defaulting on time billing lines) and an optional direct cost
/// account. Both may be left empty and filled in later; a missing cost account refuses
/// <see cref="PostingSetup.ResourceCostAccount"/> with <see cref="FinanceErrors.SetupMissingAccount"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique per company among resource posting groups.</param>
/// <param name="Description">What the group is for; required.</param>
/// <param name="ProductGroup">Optional product posting group for sales lines of resources in this group; must exist when given.</param>
/// <param name="CostAccount">Optional direct cost account; must exist and not be held by another module when given.</param>
[ContractName("posting.create-resource-group")]
[Label("en", "Create resource posting group")]
[Label("et", "Loo ressursi konteerimisgrupp")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateResourcePostingGroup(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string? ProductGroup = null,
    [Label("en", "Cost account"), Label("et", "Kulukonto"), Reference(FinanceReadNames.PostingAccount)] string? CostAccount = null) : Command(CommandId);

/// <summary>
/// Changes a resource posting group. Fields left null stay as they are, except <paramref name="ProductGroup"/> where
/// left out keeps and an explicit null clears; every change makes a new version.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The group code.</param>
/// <param name="Description">The new description, or null to keep it; must not be empty.</param>
/// <param name="ProductGroup">The new product posting group (must exist): left out keeps it, an explicit null clears it.</param>
/// <param name="CostAccount">The new cost account, or null to keep it; must exist and not be held by another module.</param>
[ContractName("posting.update-resource-group")]
[Label("en", "Change resource posting group")]
[Label("et", "Muuda ressursi konteerimisgruppi")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateResourcePostingGroup(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood"), Reference(FinanceReadNames.ResourcePostingGroup)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description = null,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] Optional<string?>? ProductGroup = null,
    [Label("en", "Cost account"), Label("et", "Kulukonto"), Reference(FinanceReadNames.PostingAccount)] string? CostAccount = null) : Command(CommandId);

/// <summary>A resource posting group was created (version 1).</summary>
/// <param name="Code">The group code.</param>
/// <param name="Description">The description.</param>
/// <param name="ProductGroup">The product posting group, or null.</param>
/// <param name="CostAccount">The cost account, or null.</param>
[ContractName("posting.resource-group-created")]
[Label("et", "Ressursi konteerimisgrupp loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ResourcePostingGroupCreated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string? ProductGroup,
    [Label("en", "Cost account"), Label("et", "Kulukonto")] string? CostAccount) : Event;

/// <summary>A resource posting group changed; carries the whole new version.</summary>
/// <param name="Code">The group code.</param>
/// <param name="Version">The new version.</param>
/// <param name="Description">The description.</param>
/// <param name="ProductGroup">The product posting group, or null.</param>
/// <param name="CostAccount">The cost account, or null.</param>
[ContractName("posting.resource-group-updated")]
[Label("et", "Ressursi konteerimisgrupp muudetud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ResourcePostingGroupUpdated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string? ProductGroup,
    [Label("en", "Cost account"), Label("et", "Kulukonto")] string? CostAccount) : Event;

/// <summary>The state of a resource posting group (stream <see cref="FinanceStreams.ResourcePostingGroup"/>).</summary>
/// <param name="Code">The group code.</param>
/// <param name="Description">The description.</param>
/// <param name="ProductGroup">The product posting group, or null.</param>
/// <param name="CostAccount">The cost account, or null when not set up.</param>
/// <param name="Version">The version.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ResourcePostingGroupState(string Code, string Description, string? ProductGroup, string? CostAccount, long Version);

/// <summary>Handlers and projection of resource posting groups (spec posting-groups-setup PG1–PG5).</summary>
internal static class ResourcePostingGroupHandlers
{
    public static Decision Create(CreateResourcePostingGroup c, IReadContext reads)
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

        CheckOptionalProductGroup(company, c.ProductGroup, reads, errors);
        Rules.CheckOptionalAccount(company, c.CostAccount, "costAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, c.CostAccount, "costAccount", reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.ResourcePostingGroup(company, c.Code);
        return reads.Get<ResourcePostingGroupState>(stream) is not null
            ? Decision.Refuse(new TypedError(
                FinanceErrors.PostingGroupDuplicate,
                $"Resource posting group {c.Code} already exists.",
                "code",
                "posting-group-unique",
                new SuggestedCommand(Rules.Name<UpdateResourcePostingGroup>(), "Change the existing group instead.")))
            : Decision.Emit(stream, new ResourcePostingGroupCreated(c.Code, c.Description, c.ProductGroup, c.CostAccount));
    }

    public static Decision Update(UpdateResourcePostingGroup c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = Rules.IsCode(c.Code) ? FinanceStreams.ResourcePostingGroup(company, c.Code) : default;
        var state = Rules.IsCode(c.Code) ? reads.Get<ResourcePostingGroupState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Resource posting group '{c.Code}' does not exist.",
                "code",
                "posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateResourcePostingGroup>(), "Create the group first.")));
        }

        var errors = new List<TypedError>();
        if (c.Description is not null && Rules.IsBlank(c.Description))
        {
            errors.Add(DescriptionRequired());
        }

        CheckOptionalProductGroup(company, c.ProductGroup?.Value, reads, errors);
        Rules.CheckOptionalAccount(company, c.CostAccount, "costAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, c.CostAccount, "costAccount", reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var next = state with
        {
            Description = c.Description ?? state.Description,
            ProductGroup = c.ProductGroup is { } given ? given.Value : state.ProductGroup,
            CostAccount = c.CostAccount ?? state.CostAccount,
        };

        return next == state
            ? Decision.None
            : Decision.Emit(stream, new ResourcePostingGroupUpdated(state.Code, state.Version + 1, next.Description, next.ProductGroup, next.CostAccount));
    }

    public static ResourcePostingGroupState? Apply(ResourcePostingGroupState? state, Event e) => e switch
    {
        ResourcePostingGroupCreated c => new ResourcePostingGroupState(c.Code, c.Description, c.ProductGroup, c.CostAccount, 1),
        ResourcePostingGroupUpdated u => new ResourcePostingGroupState(u.Code, u.Description, u.ProductGroup, u.CostAccount, u.Version),
        _ => state,
    };

    private static void CheckOptionalProductGroup(CompanyId company, string? productGroup, IReadContext reads, List<TypedError> errors)
    {
        if (productGroup is null)
        {
            return;
        }

        if (!Rules.IsCode(productGroup)
            || reads.Get<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(company, productGroup)) is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Product posting group '{productGroup}' does not exist.",
                "productGroup",
                "posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateProductPostingGroup>(), $"Create product posting group {productGroup} first.")));
        }
    }

    private static TypedError CodeInvalid(string? code) => new(
        FinanceErrors.PostingCodeInvalid, $"'{code}' is not a valid code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.", "code", "code-format");

    private static TypedError DescriptionRequired() => new(
        FinanceErrors.PostingDescriptionRequired, "A description is required.", "description", "description-required");
}
