using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>Handlers of locations and their bins: a versioned master-data record. Bins are never deleted.</summary>
internal static class LocationHandlers
{
    private const int MaxName = 100;

    public static Decision Create(CreateLocation c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (!InventoryRules.IsCode(c.Code))
        {
            errors.Add(new TypedError(InventoryErrors.LocationCodeInvalid, $"'{c.Code}' is not a valid location code.", "code", "location-code-format"));
        }

        CheckName(c.Name, errors);
        var bins = c.Bins ?? [];
        if (bins.Count > 0 && !c.BinsRequired)
        {
            errors.Add(new TypedError(InventoryErrors.LocationBinsNotUsed, "Bins are only for a location that requires them.", "bins", "location-bins-used", args: ErrorArgs.Of(("location", c.Code))));
        }
        else
        {
            CheckNewBins(bins, [], "bins", c.Code, errors);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = InventoryStreams.Location(reads.Context.Company, c.Code);
        if (reads.Get<LocationState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                InventoryErrors.LocationCodeTaken,
                $"Location {c.Code} already exists.",
                "code",
                "location-code-unique",
                new SuggestedCommand(InventoryRules.Name<UpdateLocation>(), "Change the existing location instead."),
                ErrorArgs.Of(("code", c.Code))));
        }

        return Decision.Save(stream, new LocationState(c.Code, c.Name.Trim(), c.BinsRequired, [.. bins.Select(b => new BinState(b, false))], false));
    }

    public static Decision Update(UpdateLocation c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var stream = InventoryRules.IsCode(c.Code) ? InventoryStreams.Location(reads.Context.Company, c.Code) : (StreamId?)null;
        var state = stream is { } s ? reads.Get<LocationState>(s) : null;
        if (state is null)
        {
            return Decision.Refuse(InventoryRules.LocationNotFound(c.Code, "code"));
        }

        var errors = new List<TypedError>();
        if (c.Name is not null)
        {
            CheckName(c.Name, errors);
        }

        var add = c.AddBins ?? [];
        if (add.Count > 0 && !state.BinsRequired)
        {
            errors.Add(new TypedError(InventoryErrors.LocationBinsNotUsed, $"Location {state.Code} does not use bins.", "addBins", "location-bins-used", args: ErrorArgs.Of(("location", state.Code))));
        }
        else
        {
            CheckNewBins(add, [.. state.Bins.Select(b => b.Code)], "addBins", state.Code, errors);
        }

        CheckExistingBins(c.BlockBins ?? [], state, "blockBins", errors);
        CheckExistingBins(c.UnblockBins ?? [], state, "unblockBins", errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var block = new HashSet<string>(c.BlockBins ?? [], StringComparer.Ordinal);
        var unblock = new HashSet<string>(c.UnblockBins ?? [], StringComparer.Ordinal);
        var bins = state.Bins
            .Select(b => block.Contains(b.Code) ? b with { Blocked = true } : unblock.Contains(b.Code) ? b with { Blocked = false } : b)
            .Concat(add.Select(b => new BinState(b, false)))
            .ToArray();
        return Decision.Save(stream!.Value, state with
        {
            Name = c.Name?.Trim() ?? state.Name,
            Bins = bins,
            Blocked = c.Blocked ?? state.Blocked,
        });
    }

    private static void CheckName(string? name, List<TypedError> errors)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > MaxName)
        {
            errors.Add(new TypedError(InventoryErrors.LocationNameRequired, "The location needs a name of at most 100 characters.", "name", "location-name-required"));
        }
    }

    private static void CheckNewBins(IReadOnlyList<string> bins, IReadOnlyList<string> existing, string field, string location, List<TypedError> errors)
    {
        var seen = new HashSet<string>(existing, StringComparer.Ordinal);
        for (var i = 0; i < bins.Count; i++)
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"{field}[{i}]");
            if (!InventoryRules.IsCode(bins[i]))
            {
                errors.Add(new TypedError(InventoryErrors.BinCodeInvalid, $"'{bins[i]}' is not a valid bin code.", path, "bin-code-format"));
            }
            else if (!seen.Add(bins[i]))
            {
                errors.Add(new TypedError(InventoryErrors.LocationBinDuplicate, $"Location {location} already has bin {bins[i]}.", path, "bin-unique", args: ErrorArgs.Of(("location", location), ("bin", bins[i]))));
            }
        }
    }

    private static void CheckExistingBins(IReadOnlyList<string> bins, LocationState state, string field, List<TypedError> errors)
    {
        for (var i = 0; i < bins.Count; i++)
        {
            if (!state.Bins.Any(b => b.Code == bins[i]))
            {
                errors.Add(BinNotFound(state.Code, bins[i], string.Create(CultureInfo.InvariantCulture, $"{field}[{i}]")));
            }
        }
    }

    /// <summary>The refusal of a bin the location does not have.</summary>
    public static TypedError BinNotFound(string location, string? bin, string field) => new(
        InventoryErrors.BinNotFound,
        $"Location {location} has no bin '{bin}'.",
        field,
        "bin-exists",
        new SuggestedCommand(InventoryRules.Name<UpdateLocation>(), "Add the bin to the location first."),
        ErrorArgs.Of(("location", location), ("bin", bin)));
}
