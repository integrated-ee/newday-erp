using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Tests.Identity;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>What the tests of additional modules share: the settings any start in Staging needs.</summary>
internal static class AdditionalModulesKit
{
    public const string ToyKey = $"--{ToyChannelModule.KeySetting}=test-only-toy-key";

    /// <summary>Building does not connect, so a test that only builds needs no database.</summary>
    public const string NoDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=x;Password=y;Timeout=2";

    public static string[] Staging(string database, params string[] more) =>
    [
        "--environment=Staging",
        $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
        "--ExchangeRates:UseFixed=true",
        .. TestKeys.A.ToArgs(),
        .. more,
    ];

    /// <summary>
    /// Serves in memory instead of on a port. <c>ServerApp.Build</c> gives a built server, so only a module can do this; it is
    /// what <c>UseTestServer</c> registers.
    /// </summary>
    public static void ServeInMemory(IServiceCollection services) => services.AddSingleton<IServer, TestServer>();
}
