using System.Text.Json;

namespace NewDay.DemoData.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md, "Changes to other specs", demo-data 3.2 and 3.x on the small run (memory):
/// the owner creates the six roles of the table as resource roles with Estonian names, every <c>resource.create</c>
/// passes one of them, and a role change goes through <c>resource.update</c>. The local half (sealed texts) is IL41/IL42
/// in <see cref="LocalTargetTests"/>.
/// </summary>
[Collection(SmallRunGroup.Name)]
public sealed class ResourceRoleDemoTests(SmallRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    private static readonly (string Code, string Name)[] Roles =
    [
        ("CONSULTANT", "Konsultant"),
        ("JUNIOR", "Nooremkonsultant"),
        ("OFFICE", "Kontor ja finants"),
        ("PARTNER", "Partner"),
        ("PM", "Projektijuht"),
        ("SENIOR", "Vanemkonsultant"),
    ];

    private static string? OptionalStr(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [Fact]
    public void The_owner_creates_the_six_resource_roles_with_estonian_names()
    {
        var created = Run.Commands.Where(c => c.Name == "resource-role.create").ToArray();

        Assert.Equal(Roles, created.Select(c => (c.Json.Str("code"), c.Json.Str("name"))).Order());
        Assert.All(created, c => Assert.Equal(DemoActorRole.Owner, c.Plan.Actor));
    }

    [Fact]
    public void Every_resource_is_created_with_one_of_the_roles_after_the_role_exists()
    {
        var commands = Run.Commands.ToArray();
        var codes = Roles.Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
        var resources = commands.Select((c, i) => (c, i)).Where(x => x.c.Name == "resource.create").ToArray();
        Assert.NotEmpty(resources);

        foreach (var (command, at) in resources)
        {
            var role = OptionalStr(command.Json, "roleCode");
            Assert.True(role is not null && codes.Contains(role), $"resource.create {command.Json.Str("name")} has role '{role}'.");
            Assert.Contains(commands.Take(at), c => c.Name == "resource-role.create" && c.Json.Str("code") == role);
        }
    }

    [Fact]
    public void A_role_change_goes_through_resource_update_with_an_existing_role()
    {
        // 3.2: "When a person's role changes, resource.update sets the new one." The small run may have none; any it has
        // names a role of the table.
        var codes = Roles.Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var update in Run.CommandsNamed("resource.update"))
        {
            if (update.TryGetProperty("roleCode", out var role) && role.ValueKind == JsonValueKind.String)
            {
                Assert.Contains(role.GetString()!, codes);
            }
        }
    }
}
