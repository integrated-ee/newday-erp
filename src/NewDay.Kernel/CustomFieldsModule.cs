namespace NewDay.Kernel;

/// <summary>
/// The custom fields' surface (#36, spec <c>docs/specs/slice-4/custom-fields.md</c>): offers the kernel's
/// <c>schema.add-field</c>, <c>schema.update-field</c> and <c>schema.remove-field</c> on REST, MCP and the UI. The
/// commands, the field set records and the validation of values on entity commands are kernel built-ins, so they
/// exist in every catalog; a distribution installs this module to show and manage them.
/// </summary>
public sealed class CustomFieldsModule : IModule
{
    /// <inheritdoc />
    public string Name => "schema";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Custom fields", "Lisaväljad", "The company's own fields on records.", "Ettevõtte enda väljad kirjetel."));
        builder
            .Surface<AddCustomField>()
            .Surface<UpdateCustomField>()
            .Surface<RemoveCustomField>();
    }
}
