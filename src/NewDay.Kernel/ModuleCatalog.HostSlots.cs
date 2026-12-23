namespace NewDay.Kernel;

/// <summary>The slots only the host fills (<see cref="HostSlots"/>, docs/specs/inventory.md erratum #945).</summary>
public sealed partial class ModuleCatalog
{
    /// <summary>
    /// Refuses every provider, refinement, rule provider and rule declaration on a host's slot from a module that is not the host's,
    /// whichever way it was registered. Runs after the hooks registered by name are resolved.
    /// </summary>
    private void CheckHostSlots()
    {
        foreach (var name in HostSlots.Names)
        {
            if (!_slots.TryGetValue(name, out var slot))
            {
                continue;
            }

            var modules = slot.ProviderModules
                .Concat(slot.Statutory.Select(s => s.Module))
                .Concat(slot.Named.Select(n => n.Module))
                .Concat(slot.Rule is { } rule ? [rule.Module] : [])
                .Distinct(StringComparer.Ordinal);
            foreach (var module in modules.Where(m => !typeof(IHostModule).IsAssignableFrom(_moduleTypes.GetValueOrDefault(m))))
            {
                _problems.Add($"Module '{module}' answers slot '{name}', which only the host fills.");
            }
        }
    }
}
