using Microsoft.Extensions.Configuration;
using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>A module whose <c>AddServices</c> registers the connection of these channels when it is configured (spec docs/specs/e-invoice-channel-seams.md, decision 37).</summary>
public interface IEInvoiceChannelModule
{
    /// <summary>The codes of the channels it connects. Known without the module's settings: <c>migrate</c> asks for them and never calls <c>AddServices</c>.</summary>
    IReadOnlyList<string> ConnectsChannels { get; }
}

/// <summary>The channels a server must have a connection for (spec docs/specs/e-invoice-channel-seams.md, decision 37).</summary>
public static class EInvoiceRequiredChannels
{
    /// <summary>The setting: channel codes separated by commas.</summary>
    public const string Key = "EInvoicing:RequiredChannels";

    /// <summary>The required codes; empty when the setting is left out or empty.</summary>
    /// <param name="configuration">The server's or the migration job's configuration.</param>
    /// <exception cref="InvalidOperationException">The setting is written as sub-keys, or has separators but no code.</exception>
    public static IReadOnlyList<string> From(IConfiguration configuration) => throw new NotImplementedException();

    /// <summary>Before migrating: every required code is named by a module that connects it.</summary>
    /// <param name="required">The required codes.</param>
    /// <param name="modules">The modules of this build.</param>
    /// <exception cref="InvalidOperationException">No module connects one of the codes.</exception>
    public static void CheckBuild(IReadOnlyList<string> required, IReadOnlyList<IModule> modules) => throw new NotImplementedException();

    /// <summary>At start: every required code has a connection that counts. <c>local</c> never does.</summary>
    /// <param name="required">The required codes.</param>
    /// <param name="channels">The registered connections.</param>
    /// <param name="allowLive">True: only <c>live</c> connections count; otherwise <c>test</c> ones too.</param>
    /// <exception cref="InvalidOperationException">One of the codes has no connection that counts.</exception>
    public static void CheckStart(IReadOnlyList<string> required, IReadOnlyList<IEInvoiceChannel> channels, bool allowLive) => throw new NotImplementedException();
}
