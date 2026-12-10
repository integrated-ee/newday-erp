using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EE.Tests;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>
/// The Estonian pack before inventory: <see cref="EstonianPackHistory.At"/>(11) (docs/specs/auto-pack-updates.md section 10,
/// #505). 1500 Varud allows direct posting, and neither <c>account-update:1500:no-direct-posting</c> nor
/// <c>inventory-setup:GOODS</c> exists, nor anything versions 12–17 brought. Install it next to the real modules; turn
/// <see cref="Active"/> off to "upgrade" the company to the current pack.
/// </summary>
public sealed class OlderEstonianPack : IModule
{
    public const string AccountUpdateStep = "account-update:1500:no-direct-posting";

    public const string GoodsSetupStep = "inventory-setup:GOODS";

    /// <summary>The version this pack stands in for.</summary>
    public const int Version = 11;

    private readonly EstonianPackHistoryModule history = new(Version);

    public bool Active
    {
        get => history.Version is not null;
        set => history.Version = value ? Version : null;
    }

    public string Name => "ee-before-inventory";

    public void Register(IModuleBuilder builder) => history.Register(builder);
}
