using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Tests.ModuleHooks;
using NewDay.Kernel;
using NewDay.Server;
using static NewDay.Host.Tests.AdditionalModules.AdditionalModulesKit;

namespace NewDay.Host.Tests.AdditionalModules;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 22 Dec 2026, decision 35: what <c>ServerApp.Build</c> makes of the
/// modules a hoster adds (ES100, ES102, ES103). Only builds the server, so needs no Docker.
/// </summary>
public sealed class AdditionalModulesBuildTests
{
    private static readonly string[] Shipped = [.. Distribution.Modules().Select(m => m.Name)];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ES100_without_additional_modules_the_server_is_the_shipped_one(bool emptyList)
    {
        // [SCENARIO] ES100: null and an empty list.
        await using var app = ServerApp.Build(Staging(NoDatabase), additional: emptyList ? [] : null);

        Assert.Equal(Shipped, ModulesOf(app));
        var served = ContractsOf(app);
        Assert.NotEmpty(served);
        foreach (var (name, content) in served)
        {
            var checkedIn = (await File.ReadAllTextAsync(Path.Combine(RepoRoot(), "contracts", name), TestContext.Current.CancellationToken)).Replace("\r\n", "\n", StringComparison.Ordinal);
            Assert.True(checkedIn == content, $"The server's {name} is not the checked-in contracts/{name}.");
        }
    }

    [Fact]
    public async Task ES102_a_module_without_commands_comes_last_gets_its_services_once_and_changes_no_contract()
    {
        // [SCENARIO] ES102; GET /system/modules is in AdditionalModulesServerTests.
        var toy = new ToyChannelModule();
        await using var plain = ServerApp.Build(Staging(NoDatabase));
        await using var app = ServerApp.Build(Staging(NoDatabase, ToyKey), additional: [toy]);

        Assert.Equal([.. Shipped, ToyChannelModule.ModuleName], ModulesOf(app));
        Assert.Equal(1, toy.ServiceCalls);
        Assert.Same(toy.Mailbox, Assert.Single(app.Services.GetServices<global::NewDay.Modules.EInvoicing.IEInvoiceChannel>()));
        var (without, with) = (ContractsOf(plain), ContractsOf(app));
        Assert.Equal(without.Keys, with.Keys);
        Assert.All(without, file => Assert.True(file.Value == with[file.Key], $"{file.Key} changed with a module that has no commands and no events."));
    }

    [Theory]
    [InlineData("toy.a", "toy.b")]
    [InlineData("toy.b", "toy.a")]
    public async Task Additional_modules_come_after_the_shipped_ones_in_the_given_order(string first, string second)
    {
        // [SCENARIO] Decision 35: "after the shipped ones, in the given order", for the catalog and for the server's hooks.
        var log = new HookLog();

        await using var app = ServerApp.Build(Staging(NoDatabase), additional: [new ToyHostedModule(first, log), new ToyHostedModule(second, log)]);

        Assert.Equal([.. Shipped, first, second], ModulesOf(app));
        Assert.Equal([first + ".services", second + ".services", first + ".routes", second + ".routes"], log.Calls);
        Assert.Equal([.. Shipped, first, second], log.Context(first).Modules.Select(m => m.Name));
    }

    [Theory]
    [InlineData("finance")]
    [InlineData("system")]
    public void ES103_an_additional_module_named_like_a_shipped_one_fails_the_start(string name)
    {
        // [SCENARIO] ES103, with the first and the last shipped module. The names are the shipped ones, or this proves nothing.
        Assert.Contains(name, Shipped);

        var failure = Assert.Throws<ModuleCatalogException>(() => ServerApp.Build(Staging(NoDatabase), additional: [new PlainModule(name)]));

        Assert.Contains($"Module '{name}' is installed twice.", failure.Problems);
    }

    [Fact]
    public void ES103_the_same_additional_module_twice_fails_the_start()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ServerApp.Build(Staging(NoDatabase), additional: [new PlainModule("toy.a"), new PlainModule("toy.a")]));

        Assert.Contains("Module 'toy.a' is installed twice.", failure.Problems);
    }

    [Fact]
    public void An_additional_module_that_misses_its_setting_stops_the_start()
    {
        // [SCENARIO] The toy module's description, and the control of ES104: `migrate` passes where the server does not start.
        var toy = new ToyChannelModule();

        var failure = Assert.Throws<InvalidOperationException>(() => ServerApp.Build(Staging(NoDatabase), additional: [toy]));

        Assert.Contains(ToyChannelModule.KeySetting, failure.Message, StringComparison.Ordinal);
        Assert.Equal(1, toy.ServiceCalls);
    }

    private static string[] ModulesOf(WebApplication app) => [.. app.Services.GetRequiredService<ModuleCatalog>().Modules];

    /// <summary>The contract files of what this server serves.</summary>
    private static IReadOnlyDictionary<string, string> ContractsOf(WebApplication app) => ContractFiles.Render(app.Services.GetRequiredService<ContractSet>());

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NewDay.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("NewDay.slnx not found above " + AppContext.BaseDirectory);
    }
}
