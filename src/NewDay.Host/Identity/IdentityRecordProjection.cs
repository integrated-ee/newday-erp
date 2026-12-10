using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;
using NpgsqlTypes;

namespace NewDay.Host.Identity;

/// <summary>
/// Projects the identity module's records into the token service's tables (<see cref="IdentityDbContext"/>) inside the
/// kernel's commit transaction (ADR 0014): permission sets, roles, and for each membership its person, membership row
/// and role assignments. The records are the source of truth; the tables stay what the token service and the
/// authorizer read on every call (uncached, ADR 0003 item 8). Nothing else writes these rows for persons with a
/// membership record, so a committed identity command takes effect on the very next call.
/// </summary>
internal sealed class IdentityRecordProjection : IRecordCommitSink
{
    private static readonly string[] Projected =
    [
        IdentityStreams.PermissionSetCategory,
        IdentityStreams.RoleCategory,
        IdentityStreams.MembershipCategory,
    ];

    /// <inheritdoc />
    public IReadOnlyCollection<string> Categories => Projected;

    /// <inheritdoc />
    public async Task WriteAsync(RecordCommit commit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(commit);
        var tenant = commit.Context.Tenant.Value;
        var today = DateOnly.FromDateTime(commit.CommittedAt.UtcDateTime);
        await using var batch = new NpgsqlBatch(commit.Connection, commit.Transaction);
        foreach (var saved in commit.Records)
        {
            switch (saved.State)
            {
                case PermissionSetState set:
                    batch.BatchCommands.Add(Command(
                        """
                        INSERT INTO identity.permission_sets ("Id", "TenantId", "Name", "Commands", "Version") VALUES ($1, $2, $3, $4, $5)
                        ON CONFLICT ("TenantId", "Name") DO UPDATE SET "Commands" = excluded."Commands", "Version" = excluded."Version"
                        """,
                        Guid.CreateVersion7(commit.CommittedAt), tenant, set.Name, set.Commands.ToArray(), checked((int)saved.Version)));
                    break;
                case RoleState role:
                    batch.BatchCommands.Add(Command(
                        """
                        INSERT INTO identity.roles ("Id", "TenantId", "Name", "PermissionSets") VALUES ($1, $2, $3, $4)
                        ON CONFLICT ("TenantId", "Name") DO UPDATE SET "PermissionSets" = excluded."PermissionSets"
                        """,
                        Guid.CreateVersion7(commit.CommittedAt), tenant, role.Name, role.PermissionSets.ToArray()));
                    break;
                case MembershipState member:
                    AddMembership(batch, commit, tenant, today, member);
                    break;
                default:
                    throw new InvalidOperationException($"The identity projection does not know {saved.Record} ({saved.State.GetType().Name}).");
            }
        }

        await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void AddMembership(NpgsqlBatch batch, RecordCommit commit, Guid tenant, DateOnly today, MembershipState member)
    {
        // A person keeps the identity they were linked with (the handler refuses another), so only names change here.
        batch.BatchCommands.Add(Command(
            """
            INSERT INTO identity.persons ("Id", "Issuer", "Subject", "Email", "DisplayName") VALUES ($1, $2, $3, $4, $5)
            ON CONFLICT ("Id") DO UPDATE SET "Email" = excluded."Email", "DisplayName" = excluded."DisplayName"
            """,
            member.PersonId, member.Identity.Issuer, member.Identity.Subject, member.Email, member.DisplayName));
        batch.BatchCommands.Add(Command(
            """
            INSERT INTO identity.memberships ("Id", "TenantId", "PersonId", "Status", "ValidFrom", "ValidTo", "GrantedBy") VALUES ($1, $2, $3, $4, $5, NULL, $6)
            ON CONFLICT ("TenantId", "PersonId") DO UPDATE SET "Status" = excluded."Status", "ValidTo" = NULL
            """,
            Guid.CreateVersion7(commit.CommittedAt),
            tenant,
            member.PersonId,
            (member.Status == MemberStatus.Active ? MembershipStatus.Active : MembershipStatus.Revoked).ToString(),
            today,
            commit.Context.Actor.Id));

        // The roles as the record has them now; a revoked membership keeps them for history, and grants nothing.
        batch.BatchCommands.Add(Command(
            """DELETE FROM identity.role_assignments WHERE "TenantId" = $1 AND "PrincipalId" = $2""",
            tenant, member.PersonId));
        foreach (var grant in member.Roles)
        {
            var assignment = new NpgsqlBatchCommand(
                """
                INSERT INTO identity.role_assignments ("Id", "TenantId", "PrincipalId", "Role", "Companies", "ValidFrom", "ValidTo")
                VALUES ($1, $2, $3, $4, $5, $6, NULL)
                """);
            assignment.Parameters.Add(new NpgsqlParameter { Value = Guid.CreateVersion7(commit.CommittedAt) });
            assignment.Parameters.Add(new NpgsqlParameter { Value = tenant });
            assignment.Parameters.Add(new NpgsqlParameter { Value = member.PersonId });
            assignment.Parameters.Add(new NpgsqlParameter { Value = grant.Role });
            assignment.Parameters.Add(new NpgsqlParameter
            {
                NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Uuid,
                Value = grant.Companies is null ? DBNull.Value : grant.Companies.ToArray(),
            });
            assignment.Parameters.Add(new NpgsqlParameter { Value = today });
            batch.BatchCommands.Add(assignment);
        }
    }

    private static NpgsqlBatchCommand Command(string sql, params object[] values)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        return command;
    }
}
