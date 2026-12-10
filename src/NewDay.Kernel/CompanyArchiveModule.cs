namespace NewDay.Kernel;

/// <summary>
/// Offers the kernel's archive commands (<c>company.archive</c>, <c>company.unarchive</c>) on the contract surfaces, as
/// <see cref="FeatureFlagsModule"/> does for feature flags (spec <c>docs/specs/company-archive.md</c>, Model). The record,
/// the handlers and the gate are the kernel's own.
/// </summary>
public sealed class CompanyArchiveModule : IModule
{
    /// <inheritdoc />
    public string Name => "company-archive";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(
            null,
            "Company archive",
            "Ettevõtete arhiiv",
            "Archives a company nobody works in any more and brings it back.",
            "Arhiveerib ettevõtte, milles enam ei töötata, ja taastab selle."));
        builder
            .Surface<ArchiveCompany>()
            .Surface<UnarchiveCompany>();
    }
}
