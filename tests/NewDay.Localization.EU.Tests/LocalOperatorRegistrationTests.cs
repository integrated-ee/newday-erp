using Microsoft.Extensions.Configuration;
using NewDay.Server;

namespace NewDay.Localization.EU.Tests;

/// <summary>Review of #162 (implementer's tests): the local e-invoice operator stands in only in Development or when asked for.</summary>
public sealed class LocalOperatorRegistrationTests
{
    private static IConfiguration Config(string? useLocalOperator = null) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(useLocalOperator is null ? [] : [new KeyValuePair<string, string?>(ServerApp.UseLocalOperatorKey, useLocalOperator)])
            .Build();

    [Fact]
    public void Production_without_the_setting_has_no_local_operator() =>
        Assert.False(ServerApp.UsesLocalOperator(new FakeEnvironment("Production"), Config()));

    [Fact]
    public void Production_with_the_setting_false_has_none_either() =>
        Assert.False(ServerApp.UsesLocalOperator(new FakeEnvironment("Production"), Config("false")));

    [Fact]
    public void The_setting_turns_it_on_anywhere() =>
        Assert.True(ServerApp.UsesLocalOperator(new FakeEnvironment("Staging"), Config("true")));

    [Fact]
    public void Development_has_it_without_the_setting() =>
        Assert.True(ServerApp.UsesLocalOperator(new FakeEnvironment("Development"), Config()));

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void ES8_the_setting_decides_in_Development_too(string setting, bool uses) =>
        // [SCENARIO] e-invoice-channel-seams ES8: a developer who tries a real channel switches the local operator off.
        Assert.Equal(uses, ServerApp.UsesLocalOperator(new FakeEnvironment("Development"), Config(setting)));
}
