using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Handlers and projections of customer posting groups and the general posting setup.</summary>
internal static class PostingHandlers
{
    public static Decision CreateCustomerGroup(CreateCustomerPostingGroup c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (!Rules.IsCode(c.Code))
        {
            errors.Add(CodeInvalid(c.Code, "code"));
        }

        if (Rules.IsBlank(c.Description))
        {
            errors.Add(DescriptionRequired());
        }

        Rules.CheckOptionalAccount(company, c.ReceivablesAccount, "receivablesAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, c.ReceivablesAccount, "receivablesAccount", reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.CustomerPostingGroup(company, c.Code);
        return reads.Get<CustomerPostingGroupState>(stream) is not null
            ? Decision.Refuse(new TypedError(
                FinanceErrors.PostingGroupDuplicate,
                $"Customer posting group {c.Code} already exists.",
                "code",
                "posting-group-unique",
                new SuggestedCommand(Rules.Name<UpdateCustomerPostingGroup>(), "Change the existing group instead.")))
            : Decision.Emit(stream, new CustomerPostingGroupCreated(c.Code, c.Description, c.ReceivablesAccount));
    }

    public static Decision UpdateCustomerGroup(UpdateCustomerPostingGroup c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = Rules.IsCode(c.Code) ? FinanceStreams.CustomerPostingGroup(company, c.Code) : default;
        var state = Rules.IsCode(c.Code) ? reads.Get<CustomerPostingGroupState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Customer posting group '{c.Code}' does not exist.",
                "code",
                "posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateCustomerPostingGroup>(), "Create the group first.")));
        }

        var errors = new List<TypedError>();
        if (c.Description is not null && Rules.IsBlank(c.Description))
        {
            errors.Add(DescriptionRequired());
        }

        Rules.CheckOptionalAccount(company, c.ReceivablesAccount, "receivablesAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, c.ReceivablesAccount, "receivablesAccount", reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var next = state with
        {
            Description = c.Description ?? state.Description,
            ReceivablesAccount = c.ReceivablesAccount ?? state.ReceivablesAccount,
        };

        return next == state
            ? Decision.None
            : Decision.Emit(stream, new CustomerPostingGroupUpdated(state.Code, state.Version + 1, next.Description, next.ReceivablesAccount));
    }

    public static Decision CreateProductGroup(CreateProductPostingGroup c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (!Rules.IsCode(c.Code))
        {
            errors.Add(CodeInvalid(c.Code, "code"));
        }

        if (Rules.IsBlank(c.Description))
        {
            errors.Add(DescriptionRequired());
        }

        CheckDefaultTaxCategory(company, c.DefaultTaxCategory, reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.ProductPostingGroup(company, c.Code);
        return reads.Get<ProductPostingGroupState>(stream) is not null
            ? Decision.Refuse(new TypedError(
                FinanceErrors.PostingGroupDuplicate,
                $"Product posting group {c.Code} already exists.",
                "code",
                "posting-group-unique",
                new SuggestedCommand(Rules.Name<UpdateProductPostingGroup>(), "Change the existing group instead.")))
            : Decision.Emit(stream, new ProductPostingGroupCreated(c.Code, c.Description, c.DefaultTaxCategory));
    }

    public static Decision UpdateProductGroup(UpdateProductPostingGroup c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = Rules.IsCode(c.Code) ? FinanceStreams.ProductPostingGroup(company, c.Code) : default;
        var state = Rules.IsCode(c.Code) ? reads.Get<ProductPostingGroupState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Product posting group '{c.Code}' does not exist.",
                "code",
                "posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateProductPostingGroup>(), "Create the group first.")));
        }

        var errors = new List<TypedError>();
        if (c.Description is not null && Rules.IsBlank(c.Description))
        {
            errors.Add(DescriptionRequired());
        }

        // Left out keeps the default, an explicit null clears it (slice-1-hardening H8, spec vat-from-item T2).
        CheckDefaultTaxCategory(company, c.DefaultTaxCategory?.Value, reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var next = state with
        {
            Description = c.Description ?? state.Description,
            DefaultTaxCategory = c.DefaultTaxCategory is { } given ? given.Value : state.DefaultTaxCategory,
        };

        return next == state
            ? Decision.None
            : Decision.Emit(stream, new ProductPostingGroupUpdated(state.Code, state.Version + 1, next.Description, next.DefaultTaxCategory));
    }

    public static Decision SetGeneralSetup(SetGeneralPostingSetup c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (!Rules.IsCode(c.BusinessGroup))
        {
            errors.Add(CodeInvalid(c.BusinessGroup, "businessGroup"));
        }
        else if (reads.Get<CustomerPostingGroupState>(FinanceStreams.CustomerPostingGroup(company, c.BusinessGroup)) is null
            && reads.Get<VendorPostingGroupState>(FinanceStreams.VendorPostingGroup(company, c.BusinessGroup)) is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Business posting group '{c.BusinessGroup}' does not exist as a customer or vendor posting group.",
                "businessGroup",
                "posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateCustomerPostingGroup>(), $"Create customer or vendor posting group {c.BusinessGroup} first.")));
        }

        if (!Rules.IsCode(c.ProductGroup))
        {
            errors.Add(CodeInvalid(c.ProductGroup, "productGroup"));
        }
        else if (reads.Get<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(company, c.ProductGroup)) is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Product posting group '{c.ProductGroup}' does not exist.",
                "productGroup",
                "posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateProductPostingGroup>(), $"Create product posting group {c.ProductGroup} first.")));
        }

        Rules.CheckOptionalAccount(company, c.SalesAccount, "salesAccount", reads, errors);
        Rules.CheckOptionalAccount(company, c.PurchaseAccount, "purchaseAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, c.SalesAccount, "salesAccount", reads, errors);
        AccountUses.CheckNotOtherModules(company, c.PurchaseAccount, "purchaseAccount", reads, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.GeneralPostingSetup(company, c.BusinessGroup, c.ProductGroup);
        var state = reads.Get<GeneralPostingSetupState>(stream);
        if (state is not null && state.SalesAccount == c.SalesAccount && state.PurchaseAccount == c.PurchaseAccount)
        {
            return Decision.None;
        }

        return Decision.Emit(stream, new GeneralPostingSetupSet(c.BusinessGroup, c.ProductGroup, (state?.Version ?? 0) + 1, c.SalesAccount, c.PurchaseAccount));
    }

    public static CustomerPostingGroupState? ApplyCustomerGroup(CustomerPostingGroupState? state, Event e) => e switch
    {
        CustomerPostingGroupCreated c => new CustomerPostingGroupState(c.Code, c.Description, c.ReceivablesAccount, 1),
        CustomerPostingGroupUpdated u => new CustomerPostingGroupState(u.Code, u.Description, u.ReceivablesAccount, u.Version),
        _ => state,
    };

    public static ProductPostingGroupState? ApplyProductGroup(ProductPostingGroupState? state, Event e) => e switch
    {
        ProductPostingGroupCreated c => new ProductPostingGroupState(c.Code, c.Description, 1, c.DefaultTaxCategory),
        ProductPostingGroupUpdated u => new ProductPostingGroupState(u.Code, u.Description, u.Version, u.DefaultTaxCategory),
        _ => state,
    };

    public static GeneralPostingSetupState? ApplyGeneralSetup(GeneralPostingSetupState? state, Event e) =>
        e is GeneralPostingSetupSet s ? new GeneralPostingSetupState(s.BusinessGroup, s.ProductGroup, s.SalesAccount, s.PurchaseAccount, s.Version) : state;

    /// <summary>
    /// A product group's default tax category must name an existing category (spec vat-from-item T1) with the treatment
    /// normal, zero-rated or exempt: reverse charge and outside the scope depend on the party, which the treatment
    /// mapping decides (decision 14, T42).
    /// </summary>
    private static void CheckDefaultTaxCategory(CompanyId company, string? category, IReadContext reads, List<TypedError> errors)
    {
        if (category is null)
        {
            return;
        }

        var state = Rules.IsCode(category) ? reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(company, category)) : null;
        if (state is null)
        {
            errors.Add(TaxHandlers.CategoryNotFound(category, "defaultTaxCategory"));
        }
        else if (state.Treatment is not (TaxTreatment.Normal or TaxTreatment.ZeroRated or TaxTreatment.Exempt))
        {
            errors.Add(new TypedError(
                FinanceErrors.PostingDefaultCategoryInvalid,
                $"Tax category {state.Code} depends on the party (reverse charge or outside the scope), so it cannot be a product group's default; default to the domestic category and let the VAT treatment mapping switch it.",
                "defaultTaxCategory",
                "normal-zero-or-exempt",
                new SuggestedCommand(Rules.Name<UpdateProductPostingGroup>(), "Give the group a normal, zero-rated or exempt default category; the VAT treatment mapping switches it for non-domestic parties.")));
        }
    }

    private static TypedError CodeInvalid(string? code, string field) => new(
        FinanceErrors.PostingCodeInvalid, $"'{code}' is not a valid code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.", field, "code-format");

    private static TypedError DescriptionRequired() => new(
        FinanceErrors.PostingDescriptionRequired, "A description is required.", "description", "description-required");
}
