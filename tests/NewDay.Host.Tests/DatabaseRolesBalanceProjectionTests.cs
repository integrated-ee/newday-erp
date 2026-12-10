using NewDay.Host.Identity;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/balance-projection.md BP34 (review M2 of #303) with the deployment roles: the G/L detail's index table
/// <c>journal_line_by_account</c> is append-only for the role the server runs as, like the ledger tables, so the server
/// cannot drop or move a line out of the G/L detail; it may still add rows (every posting does). Needs Docker.
/// </summary>
public sealed class DatabaseRolesBalanceProjectionTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AppPassword = "test-only-app-pw-303b";
    private const string InsufficientPrivilege = "42501";
    private const string RestrictViolation = "23001";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<PostgresException> RefusedAsync(NpgsqlDataSource dataSource, string sql) =>
        await Assert.ThrowsAsync<PostgresException>(() => OwnedDatabase.ExecAsync(dataSource, sql));

    [Fact]
    public async Task BP34_the_app_role_may_add_to_the_g_l_detail_index_but_never_change_delete_or_unguard_it()
    {
        // [SCENARIO] BP34: after the owner migrates, the app role inserts a row (as a commit does) and reads it; UPDATE and
        // DELETE are refused by the append-only trigger (23001), TRUNCATE is refused (by the trigger or for want of the
        // privilege), and switching the trigger off or dropping the table needs privileges it does not have.
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using (var owner = db.OwnerSource())
        {
            await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        }

        await using var app = NpgsqlDataSource.Create(db.As(role, AppPassword));
        var company = Guid.NewGuid().ToString("D");
        await OwnedDatabase.ExecAsync(app, $"INSERT INTO journal_line_by_account (company, account, posting_date, entry_id, line_no) VALUES ('{company}', '1000', DATE '2026-03-05', 1, 0)");
        Assert.Equal(1L, await OwnedDatabase.ScalarAsync(app, "SELECT count(*) FROM journal_line_by_account"));

        Assert.Equal(RestrictViolation, (await RefusedAsync(app, "UPDATE journal_line_by_account SET posting_date = DATE '2026-02-01'")).SqlState);
        Assert.Equal(RestrictViolation, (await RefusedAsync(app, "DELETE FROM journal_line_by_account")).SqlState);
        Assert.Contains((await RefusedAsync(app, "TRUNCATE journal_line_by_account")).SqlState, new[] { RestrictViolation, InsufficientPrivilege });
        Assert.Equal(InsufficientPrivilege, (await RefusedAsync(app, "ALTER TABLE journal_line_by_account DISABLE TRIGGER ALL")).SqlState);
        Assert.Equal(InsufficientPrivilege, (await RefusedAsync(app, "DROP TABLE journal_line_by_account")).SqlState);
        Assert.Equal(1L, await OwnedDatabase.ScalarAsync(app, "SELECT count(*) FROM journal_line_by_account WHERE posting_date = DATE '2026-03-05'"));
    }
}
