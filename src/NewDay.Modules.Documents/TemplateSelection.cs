namespace NewDay.Modules.Documents;

/// <summary>A system default template shipped in code: the last step of the variant order.</summary>
/// <param name="Code">The code, e.g. <c>system.sales-invoice.en</c>.</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="Language">The language.</param>
/// <param name="Country">The ISO 3166-1 alpha-2 country of the companies it is for, or null for every company.</param>
/// <param name="Version">The template version; raised whenever the content changes.</param>
/// <param name="Content">The content.</param>
/// <param name="ContractVersion">The contract version it targets.</param>
public sealed record SystemTemplate(
    string Code,
    string DocumentType,
    string Language,
    string? Country,
    long Version,
    TemplateContent Content,
    string ContractVersion = DocumentContract.Version);

/// <summary>A module that ships system default templates (the documents module's neutral ones, a country's own).</summary>
public interface ISystemTemplateSource
{
    /// <summary>The templates this module ships.</summary>
    IReadOnlyList<SystemTemplate> SystemTemplates();
}

/// <summary>The template a document is rendered with.</summary>
/// <param name="Template">Which template version, from where, in which language.</param>
/// <param name="Content">Its content.</param>
/// <param name="ContractVersion">The contract version it targets.</param>
public sealed record SelectedTemplate(TemplateRef Template, TemplateContent Content, string ContractVersion);

/// <summary>
/// Chooses the template of a document (spec D9). Pure. Language L = the party's language, else the profile's
/// default language, else <c>en</c>; D = the profile's default language or <c>en</c>. First match: the party's
/// pinned template; the company's template for (type, L); for (type, D); a system template for (type, L, the
/// company's country); (type, L, neutral); (type, D, country); (type, D, neutral); (type, <c>en</c>, neutral).
/// </summary>
public static class TemplateSelector
{
    /// <summary>The system templates of every module that ships some, in module order.</summary>
    /// <param name="modules">The installed modules.</param>
    public static IReadOnlyList<SystemTemplate> SystemTemplatesOf(IEnumerable<NewDay.Kernel.IModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        return [.. modules.OfType<ISystemTemplateSource>().SelectMany(m => m.SystemTemplates())];
    }

    /// <summary>Selects the template, or null when not even a neutral English system template exists for the type.</summary>
    /// <param name="documentType">The document type.</param>
    /// <param name="companyCountry">The company's country.</param>
    /// <param name="profile">The company's document profile, or null.</param>
    /// <param name="party">The customer's settings for the document type, or null.</param>
    /// <param name="companySelections">The company's activated templates of the document type, by language.</param>
    /// <param name="systemTemplates">The system templates.</param>
    public static SelectedTemplate? Select(
        string documentType,
        string? companyCountry,
        CompanyDocumentProfile? profile,
        PartyTemplateState? party,
        IReadOnlyDictionary<string, TemplateSelectionState> companySelections,
        IReadOnlyList<SystemTemplate> systemTemplates)
    {
        ArgumentNullException.ThrowIfNull(companySelections);
        ArgumentNullException.ThrowIfNull(systemTemplates);
        if (party is { TemplateCode: { } pinned, TemplateVersion: { } version, Content: { } content }
            && party.DocumentType == documentType)
        {
            var language = party.Language ?? profile?.DefaultLanguage ?? DocumentLanguages.En;
            return new SelectedTemplate(new TemplateRef(TemplateSource.Party, pinned, version, language), content, party.ContractVersion ?? DocumentContract.Version);
        }

        var defaultLanguage = profile?.DefaultLanguage ?? DocumentLanguages.En;
        var l = party?.Language ?? defaultLanguage;
        foreach (var candidate in new[] { l, defaultLanguage })
        {
            if (companySelections.TryGetValue(candidate, out var selection) && selection.DocumentType == documentType)
            {
                return new SelectedTemplate(
                    new TemplateRef(TemplateSource.Company, selection.TemplateCode, selection.TemplateVersion, selection.Language),
                    selection.Content,
                    selection.ContractVersion);
            }
        }

        (string Language, string? Country)[] steps = [(l, companyCountry), (l, null), (defaultLanguage, companyCountry), (defaultLanguage, null), (DocumentLanguages.En, null)];
        foreach (var (language, country) in steps)
        {
            var match = systemTemplates.FirstOrDefault(t =>
                t.DocumentType == documentType
                && t.Language == language
                && string.Equals(t.Country, country, StringComparison.Ordinal));
            if (match is not null)
            {
                return new SelectedTemplate(new TemplateRef(TemplateSource.System, match.Code, match.Version, match.Language), match.Content, match.ContractVersion);
            }
        }

        return null;
    }
}
