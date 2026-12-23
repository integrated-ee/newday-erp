using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ArchiveToys;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 23 Dec 2026 "Whose event it is" (#998), WL28: the read that tells a worker the
/// tenant of a command. Only the PostgreSQL kernel has it, because workers run on no other. Written with the code.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CommandTenantTests(PostgresServer server)
{
    [Fact]
    public async Task WL28_a_command_has_its_tenant_although_this_version_cannot_restore_it()
    {
        // [SCENARIO] WL28, the read alone: two tenants in one database, as Development may have, and a type of command that is gone.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ArchiveToyModule()], null, Ct);
        var (mine, theirs) = (PersonIn(A), PersonIn(B) with { Tenant = new TenantId(Guid.NewGuid()) });
        var (first, second) = (new ToyNote(Guid.NewGuid(), "first"), new ToyNote(Guid.NewGuid(), "second"));
        Assert.True((await kernel.ExecuteAsync(mine, CommandPlan.Of(first), Ct)).Committed);
        Assert.True((await kernel.ExecuteAsync(theirs, CommandPlan.Of(second), Ct)).Committed);
        await using (var source = NpgsqlDataSource.Create(connectionString))
        await using (var damage = source.CreateCommand(
            """
            ALTER TABLE audit_record DISABLE TRIGGER USER;
            UPDATE audit_record SET command_name = 'toy.gone';
            ALTER TABLE audit_record ENABLE TRIGGER USER;
            """))
        {
            await damage.ExecuteNonQueryAsync(Ct);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => kernel.FindAuditAsync(mine.Tenant, [first.CommandId], Ct)); // Test setup.

        Assert.Equal(mine.Tenant, await kernel.FindTenantAsync(first.CommandId, Ct));
        Assert.Equal(theirs.Tenant, await kernel.FindTenantAsync(second.CommandId, Ct));
        Assert.Null(await kernel.FindTenantAsync(Guid.NewGuid(), Ct));
    }
}
