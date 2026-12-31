using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Server;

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
    /// What the program would exit with. The code belongs to the whole test process, so it is put back, and the classes that
    /// use this are in the collection <see cref="ExitCodeCollection"/>, one after another.
    /// </summary>
    public static async Task<int> ExitCodeAsync(IReadOnlyList<IModule>? additional, params string[] args)
    {
        const int notSet = 99;
        var before = Environment.ExitCode;
        Environment.ExitCode = notSet;
        try
        {
            await ServerApp.RunAsync(args, additional).WaitAsync(TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);
            return Environment.ExitCode;
        }
        finally
        {
            Environment.ExitCode = before;
        }
    }

    public const string ExitCodeCollection = "The process's exit code";

    /// <summary>
    /// Serves in memory instead of on a port. <c>ServerApp.Build</c> gives a built server, so only a module can do this; it is
    /// what <c>UseTestServer</c> registers.
    /// </summary>
    public static void ServeInMemory(IServiceCollection services) => services.AddSingleton<IServer, TestServer>();
}
