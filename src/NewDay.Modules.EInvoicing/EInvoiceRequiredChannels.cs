using Microsoft.Extensions.Configuration;
using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>A module whose <c>AddServices</c> registers the connection of these channels when it is configured (spec docs/specs/e-invoice-channel-seams.md, decision 37).</summary>
public interface IEInvoiceChannelModule
{
    /// <summary>The codes of the channels it connects. Known without the module's settings: <c>migrate</c> asks for them and never calls <c>AddServices</c>.</summary>
    IReadOnlyList<string> ConnectsChannels { get; }
}

/// <summary>
/// The channels a server must have a connection for (spec docs/specs/e-invoice-channel-seams.md, decision 37). Codes are
/// compared exactly, as everywhere else.
/// </summary>
public static class EInvoiceRequiredChannels
{
    /// <summary>The setting: channel codes separated by commas.</summary>
    public const string Key = "EInvoicing:RequiredChannels";

    private const string HowToWrite = "Write the channel codes as one value, separated by commas, or leave the setting out to require none.";

    /// <summary>The required codes, each once, in the order they are written; empty when the setting is left out or empty.</summary>
    /// <param name="configuration">The server's or the migration job's configuration.</param>
    /// <exception cref="InvalidOperationException">The setting is written as sub-keys, or has spaces or separators but no code.</exception>
    public static IReadOnlyList<string> From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        // Also beside a value: the codes under the sub-keys would be left unchecked.
        if (configuration.GetSection(Key).GetChildren().Any())
        {
            throw new InvalidOperationException($"The setting {Key} is written as a list with sub-keys (such as {Key}:0), which is not read. {HowToWrite}");
        }

        var value = configuration[Key];
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        string[] codes = [.. value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)];
        return codes.Length > 0
            ? codes
            : throw new InvalidOperationException($"The setting {Key} has a value but names no channel. {HowToWrite}");
    }

    /// <summary>Before migrating: every required code is named by a module that connects it.</summary>
    /// <param name="required">The required codes.</param>
    /// <param name="modules">The modules of this build.</param>
    /// <exception cref="InvalidOperationException">No module connects one of the codes.</exception>
    public static void CheckBuild(IReadOnlyList<string> required, IReadOnlyList<IModule> modules)
    {
        ArgumentNullException.ThrowIfNull(required);
        ArgumentNullException.ThrowIfNull(modules);
        var connected = modules.OfType<IEInvoiceChannelModule>().SelectMany(m => m.ConnectsChannels).ToHashSet(StringComparer.Ordinal);
        string[] missing = [.. required.Where(code => !connected.Contains(code)).Select(code => $"'{code}'")];
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                $"The setting {Key} requires e-invoice channels that no module of this build connects: {string.Join(", ", missing)}. "
                + "Use the build that contains the module, or correct the setting.");
        }
    }

    /// <summary>At start: every required code has a connection that counts. <c>local</c> never does. Calls no channel.</summary>
    /// <param name="required">The required codes.</param>
    /// <param name="channels">The registered connections.</param>
    /// <param name="allowLive">True: only <c>live</c> connections count; otherwise <c>test</c> ones too.</param>
    /// <exception cref="InvalidOperationException">One of the codes has no connection that counts.</exception>
    public static void CheckStart(IReadOnlyList<string> required, IReadOnlyList<IEInvoiceChannel> channels, bool allowLive)
    {
        ArgumentNullException.ThrowIfNull(required);
        ArgumentNullException.ThrowIfNull(channels);
        var missing = new List<string>();
        foreach (var code in required)
        {
            string[] environments = [.. channels.Where(c => string.Equals(c.Code, code, StringComparison.Ordinal)).Select(c => c.Environment)];
            if (!environments.Any(e => Counts(e, allowLive)))
            {
                missing.Add(environments.Length == 0
                    ? $"'{code}' (no connection)"
                    : $"'{code}' (connected to {string.Join(", ", environments.Select(e => $"'{e}'"))})");
            }
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"The setting {Key} requires e-invoice channels that this server has no usable connection for: {string.Join(", ", missing)}. "
                + (allowLive
                    ? $"Because {EInvoiceLiveGuard.AllowLiveKey} is true, only a connection to the live environment counts. "
                    : "A connection to the local environment delivers nothing and does not count. ")
                + "Use the build that contains the channel's module and configure its connection, or correct the setting.");
        }
    }

    private static bool Counts(string environment, bool allowLive) =>
        environment == EInvoiceEnvironments.Live || (environment == EInvoiceEnvironments.Test && !allowLive);
}
