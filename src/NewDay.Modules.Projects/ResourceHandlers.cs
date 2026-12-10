using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Projects;

/// <summary>Handlers of resources (spec services J6–J10): versioned records with a dated price list.</summary>
internal static class ResourceHandlers
{
    public static Decision Create(CreateResource c, IReadContext reads)
    {
        if (ProjectRules.AccountingCurrency(reads) is null)
        {
            return Decision.Refuse(ProjectRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (c.ResourceId == Guid.Empty)
        {
            errors.Add(new TypedError(ProjectErrors.ResourceIdRequired, "A resource needs an id.", "resourceId", "id-required"));
        }

        CheckName(c.Name, errors);
        CheckPrices(c.UnitCost, c.UnitPrice, errors);
        if (!ProjectRules.CalendarExists(c.CalendarCode, reads))
        {
            errors.Add(ProjectRules.CalendarNotFound(c.CalendarCode, "calendarCode"));
        }

        CheckRole(c.RoleCode, reads, errors);
        CheckPostingGroup(c.PostingGroup, reads, errors);
        if (c.ResourceId != Guid.Empty && ProjectRules.ResourceExists(c.ResourceId, reads))
        {
            errors.Add(new TypedError(
                ProjectErrors.ResourceExists,
                $"Resource {c.ResourceId:D} already exists.",
                "resourceId",
                "resource-unique",
                new SuggestedCommand(ProjectRules.Name<UpdateResource>(), "Change the existing resource instead.")));
        }

        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        return Decision.Save(
            ProjectStreams.Resource(reads.Context.Company, c.ResourceId),
            new ResourceState(c.ResourceId, c.Name, c.CalendarCode, c.UserId, false, [new ResourcePrice(null, c.UnitCost, c.UnitPrice)], 1, c.RoleCode, c.PostingGroup));
    }

    public static Decision Update(UpdateResource c, IReadContext reads)
    {
        if (ProjectRules.Resource(c.ResourceId, reads) is not { } state)
        {
            return Decision.Refuse(ProjectRules.ResourceNotFound(c.ResourceId, "resourceId"));
        }

        var errors = new List<TypedError>();
        if (c.Name is not null)
        {
            CheckName(c.Name, errors);
        }

        if (c.CalendarCode is not null && !ProjectRules.CalendarExists(c.CalendarCode, reads))
        {
            errors.Add(ProjectRules.CalendarNotFound(c.CalendarCode, "calendarCode"));
        }

        if (c.RoleCode is { } role)
        {
            CheckRole(role.Value, reads, errors);
        }

        if (c.PostingGroup is { } postingGroup)
        {
            CheckPostingGroup(postingGroup.Value, reads, errors);
        }

        if (c.ExpectedVersion is { } expected && expected != state.Version)
        {
            errors.Add(new TypedError(
                ProjectErrors.ResourceVersionConflict,
                string.Create(CultureInfo.InvariantCulture, $"Resource {state.Name} is at version {state.Version}, not {expected}; reload it and apply the change again."),
                "expectedVersion",
                "version-current"));
        }

        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var next = state with
        {
            Name = c.Name ?? state.Name,
            CalendarCode = c.CalendarCode ?? state.CalendarCode,
            UserId = c.UserId is null ? state.UserId : c.UserId.Value,
            Blocked = c.Blocked ?? state.Blocked,
            RoleCode = c.RoleCode is null ? state.RoleCode : c.RoleCode.Value,
            PostingGroup = c.PostingGroup is null ? state.PostingGroup : c.PostingGroup.Value,
        };

        return next.Name == state.Name && next.CalendarCode == state.CalendarCode && next.UserId == state.UserId && next.Blocked == state.Blocked && next.RoleCode == state.RoleCode && next.PostingGroup == state.PostingGroup
            ? Decision.None
            : Decision.Save(ProjectStreams.Resource(reads.Context.Company, c.ResourceId), next with { Version = state.Version + 1 });
    }

    public static Decision SetPrice(SetResourcePrice c, IReadContext reads)
    {
        if (ProjectRules.Resource(c.ResourceId, reads) is not { } state)
        {
            return Decision.Refuse(ProjectRules.ResourceNotFound(c.ResourceId, "resourceId"));
        }

        var errors = new List<TypedError>();
        CheckPrices(c.UnitCost, c.UnitPrice, errors);
        if (ProjectRules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var row = new ResourcePrice(c.ValidFrom, c.UnitCost, c.UnitPrice);
        if (state.Prices.Any(p => p.ValidFrom == c.ValidFrom && p.UnitCost == c.UnitCost && p.UnitPrice == c.UnitPrice))
        {
            return Decision.None;
        }

        ResourcePrice[] prices =
        [
            .. state.Prices.Where(p => p.ValidFrom is null),
            .. state.Prices.Where(p => p.ValidFrom is not null && p.ValidFrom != c.ValidFrom).Append(row).OrderBy(p => p.ValidFrom),
        ];
        return Decision.Save(ProjectStreams.Resource(reads.Context.Company, c.ResourceId), state with { Prices = prices, Version = state.Version + 1 });
    }

    /// <summary>A resource's role must exist (spec invoice-line-person-names decision 5); null means no role.</summary>
    private static void CheckRole(string? roleCode, IReadContext reads, List<TypedError> errors)
    {
        if (roleCode is not null && InvoiceLinePersonHandlers.Role(roleCode, reads) is null)
        {
            errors.Add(InvoiceLinePersonHandlers.RoleNotFound(roleCode, ProjectErrors.ResourceRoleCodeNotFound, "roleCode"));
        }
    }

    /// <summary>A resource's posting group must exist in Finance (spec posting-groups-setup PG10); null means none.</summary>
    private static void CheckPostingGroup(string? postingGroup, IReadContext reads, List<TypedError> errors)
    {
        if (postingGroup is null)
        {
            return;
        }

        if (!FinanceCodes.IsValid(postingGroup)
            || reads.Get<ResourcePostingGroupState>(FinanceStreams.ResourcePostingGroup(reads.Context.Company, postingGroup)) is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Resource posting group '{postingGroup}' does not exist.",
                "postingGroup",
                "posting-group-exists",
                new SuggestedCommand(ProjectRules.Name<CreateResourcePostingGroup>(), $"Create resource posting group {postingGroup} first.")));
        }
    }

    private static void CheckName(string? name, List<TypedError> errors)
    {
        if (ProjectRules.IsBlank(name))
        {
            errors.Add(new TypedError(ProjectErrors.ResourceNameRequired, "The resource needs a name.", "name", "name-required"));
        }
    }

    private static void CheckPrices(decimal unitCost, decimal unitPrice, List<TypedError> errors)
    {
        if (!ProjectRules.IsUnitAmount(unitCost))
        {
            errors.Add(new TypedError(ProjectErrors.ResourceUnitCostInvalid, "The unit cost must be 0 or more, with at most 6 decimals.", "unitCost", "unit-cost-valid"));
        }

        if (!ProjectRules.IsUnitAmount(unitPrice))
        {
            errors.Add(new TypedError(ProjectErrors.ResourceUnitPriceInvalid, "The unit price must be 0 or more, with at most 6 decimals.", "unitPrice", "unit-price-valid"));
        }
    }
}
