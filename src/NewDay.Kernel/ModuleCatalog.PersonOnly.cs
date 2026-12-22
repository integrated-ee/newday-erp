namespace NewDay.Kernel;

/// <summary>
/// The commands only a person signed in now may run (<see cref="RequiresSignedInPersonAttribute"/>, #813), read from the
/// registered command types once when the catalog is built, so the plan runner looks a step's command up by its type and
/// the scheduler looks a step up by its contract name, as for <see cref="RequiresReasonAttribute"/>.
/// </summary>
public sealed partial class ModuleCatalog
{
    private readonly Dictionary<Type, RequiresSignedInPersonAttribute> _personOnly = [];
    private readonly Dictionary<string, RequiresSignedInPersonAttribute> _personOnlyByName = new(StringComparer.Ordinal);

    /// <summary>The declaration of a registered command type, or null when it has none (or is not registered).</summary>
    /// <param name="commandType">The command type.</param>
    public RequiresSignedInPersonAttribute? PersonOnly(Type commandType) =>
        commandType is not null && _personOnly.TryGetValue(commandType, out var declaration) ? declaration : null;

    /// <summary>
    /// The declaration of the command registered under a contract name, or null when it has none (or no module registers
    /// the name). Partner commands are never declared: their manifests cannot say it (#813, out of scope).
    /// </summary>
    /// <param name="contractName">The command's contract name.</param>
    public RequiresSignedInPersonAttribute? PersonOnly(string contractName) =>
        contractName is not null && _personOnlyByName.TryGetValue(contractName, out var declaration) ? declaration : null;

    /// <summary>
    /// Reads the declarations of the registered commands. A declared command that only the platform issues
    /// (<see cref="InternalCommandAttribute"/>) could never run, since no person sends it; one whose code is not an error
    /// code would fail only when it is refused. Both are catalog problems.
    /// </summary>
    private void BuildPersonOnly()
    {
        foreach (var (type, handler) in _handlers)
        {
            if (RequiresSignedInPersonAttribute.Of(type) is not { } declaration)
            {
                continue;
            }

            if (InternalCommandAttribute.IsOn(type))
            {
                _problems.Add($"Command '{handler.ContractName}' carries both [InternalCommand] and [RequiresSignedInPerson]; a command only the platform issues is never sent by a person, so it could never run.");
                continue;
            }

            try
            {
                _ = declaration.Refusal(handler.ContractName);
            }
            catch (ArgumentException e)
            {
                _problems.Add($"Command '{handler.ContractName}' declares [RequiresSignedInPerson] with the code '{declaration.Code}', which is not an error code: {e.Message}");
                continue;
            }

            _personOnly[type] = declaration;
            _personOnlyByName[handler.ContractName] = declaration;
        }
    }
}
