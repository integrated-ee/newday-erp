using PluginSpike.Host;

namespace PluginSpike.Tests;

/// <summary>Every read a plugin makes through <c>read_party</c> lands in that call's read set, with the version read.</summary>
public class HostFunctionTests
{
    [Theory]
    [MemberData(nameof(Hosts.Validators), MemberType = typeof(Hosts))]
    public void A_read_is_recorded_with_the_version_the_plugin_saw(string file)
    {
        using var host = Hosts.Create(file);

        var result = host.Validate(SampleData.ToJson(SampleData.Invoice()));

        Assert.True(result.Ok, result.Error?.ToString());
        Assert.Equal([new RecordedRead("party", "C-1001", 7)], result.Call.Reads);
    }

    [Theory]
    [MemberData(nameof(Hosts.Validators), MemberType = typeof(Hosts))]
    public void A_read_of_a_missing_party_is_recorded_too(string file)
    {
        using var host = Hosts.Create(file);

        var result = host.Validate(SampleData.ToJson(SampleData.Invoice("C-9999")));

        Assert.Equal([new RecordedRead("party", "C-9999", null)], result.Call.Reads);
        Assert.Equal("PARTY_NOT_FOUND", Assert.Single(result.Value!.Errors).Code);
    }

    [Theory]
    [MemberData(nameof(Hosts.Validators), MemberType = typeof(Hosts))]
    public void Each_call_has_its_own_read_set_even_on_a_reused_instance(string file)
    {
        var parties = SampleData.Parties();
        using var host = Hosts.Create(file, parties, mode: InstanceMode.Reuse);
        var json = SampleData.ToJson(SampleData.Invoice());

        var first = host.Validate(json);
        parties.Upsert(SampleData.Customer with { Version = 8 });
        var second = host.Validate(json);

        Assert.Equal([new RecordedRead("party", "C-1001", 7)], first.Call.Reads);
        Assert.Equal([new RecordedRead("party", "C-1001", 8)], second.Call.Reads);
    }

    [Fact]
    public void A_changed_read_changes_the_result_and_the_recorded_version()
    {
        // The phase-2 commit check compares recorded versions with current ones; this is the
        // case it exists for: the party changed between simulate and commit.
        var parties = SampleData.Parties();
        using var host = Hosts.Create(Hosts.Rust, parties);
        var json = SampleData.ToJson(SampleData.Invoice());

        var before = host.Validate(json);
        parties.Upsert(SampleData.Customer with { Blocked = true, Version = 8 });
        var after = host.Validate(json);

        Assert.True(before.Value!.Valid);
        Assert.Equal("PARTY_BLOCKED", Assert.Single(after.Value!.Errors).Code);
        Assert.NotEqual(before.Call.Reads, after.Call.Reads);
    }
}
