using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NewDay.Kernel;

/// <summary>
/// The rules every kernel's activity log read shares (spec docs/specs/provenance-and-activity-log.md section 5), so the
/// in-memory and the PostgreSQL kernel return identical pages and cursors (PV78): which filter a read walks an index of
/// (<see cref="Split"/>), which are checked on each audit record it examines (a filtering scan, at most
/// <see cref="ActivityQuery.ScanBudget"/> per page), and the cursor, bound to the company and the query.
/// </summary>
public static class ActivityLog
{
    private const string CursorVersion = "a1";

    /// <summary>The one answer for any cursor not made for this company and query, so a cursor reveals nothing of another company (PV96).</summary>
    private const string NotACursor = "Not a cursor of this activity log query: start again without it.";

    /// <summary>The filter a read walks an index of; the others are checked on the records it examines.</summary>
    public enum IndexKind
    {
        /// <summary>Every audit record of the company.</summary>
        Company,

        /// <summary>The commands that changed one stream.</summary>
        Record,

        /// <summary>The commands of one principal.</summary>
        Actor,

        /// <summary>The commands issued on behalf of one person.</summary>
        OnBehalfOf,

        /// <summary>The commands of one contract name.</summary>
        Command,

        /// <summary>The commands committed in a time range.</summary>
        Range,
    }

    /// <summary>
    /// The index a query is read through (record, actor, on-behalf-of, command, then the commit time range, the first one
    /// set) and the filters left to check on each record examined; with none left the read is O(page) and unbudgeted.
    /// </summary>
    /// <param name="query">The query.</param>
    public static (IndexKind Index, ActivityQuery Residual) Split(ActivityQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Record is not null)
        {
            return (IndexKind.Record, query with { Record = null });
        }

        if (query.ActorId is not null)
        {
            return (IndexKind.Actor, query with { ActorId = null });
        }

        if (query.OnBehalfOfId is not null)
        {
            return (IndexKind.OnBehalfOf, query with { OnBehalfOfId = null });
        }

        if (query.CommandName is not null)
        {
            return (IndexKind.Command, query with { CommandName = null });
        }

        return query.From is not null || query.To is not null
            ? (IndexKind.Range, query with { From = null, To = null })
            : (IndexKind.Company, query);
    }

    /// <summary>True when the query has no filter left to check (see <see cref="Split"/>).</summary>
    /// <param name="residual">The residual query.</param>
    public static bool IsEmpty(ActivityQuery residual)
    {
        ArgumentNullException.ThrowIfNull(residual);
        return residual == ActivityQuery.All;
    }

    /// <summary>True when an audit record (as stored: its reason present or not) and the streams it changed match every filter of <paramref name="query"/>.</summary>
    /// <param name="query">The filters.</param>
    /// <param name="audit">The audit record.</param>
    /// <param name="streams">The streams the command changed.</param>
    public static bool Matches(ActivityQuery query, AuditRecord audit, IReadOnlyCollection<StreamId> streams)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(streams);
        return (query.ActorKind is not { } kind || audit.Actor.Kind == kind)
            && (query.ActorId is not { } actor || string.Equals(audit.Actor.Id, actor, StringComparison.Ordinal))
            && (query.OnBehalfOfId is not { } behalf || string.Equals(audit.OnBehalfOf?.Id, behalf, StringComparison.Ordinal))
            && (query.CommandName is not { } name || string.Equals(audit.CommandName, name, StringComparison.Ordinal))
            && (query.Record is not { } record || streams.Contains(record))
            && (query.From is not { } from || audit.CommittedAt >= from)
            && (query.To is not { } to || audit.CommittedAt < to)
            && (query.HasReason is not { } hasReason || (audit.Provenance.Reason is not null) == hasReason)
            && (query.HasWarnings is not { } hasWarnings || (audit.Warnings.Count > 0) == hasWarnings);
    }

    /// <summary>The cursor after <paramref name="commandId"/>, bound to the company and the query.</summary>
    /// <param name="company">The company.</param>
    /// <param name="query">The query.</param>
    /// <param name="commandId">The command id of the last audit record the page examined.</param>
    public static string Cursor(CompanyId company, ActivityQuery query, Guid commandId) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes(string.Join('|', CursorVersion, company.Value.ToString("N"), Fingerprint(query), commandId.ToString("N"))));

    /// <summary>The command id a cursor continues after; null for none.</summary>
    /// <param name="after">The cursor, or null.</param>
    /// <param name="company">The company it must have been made for.</param>
    /// <param name="query">The query it must have been made for.</param>
    /// <exception cref="FormatException">The cursor was not made by this read for this company and query.</exception>
    public static Guid? After(string? after, CompanyId company, ActivityQuery query)
    {
        if (after is null)
        {
            return null;
        }

        string text;
        try
        {
            text = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(after));
        }
        catch (FormatException e)
        {
            throw new FormatException(NotACursor, e);
        }

        var parts = text.Split('|');
        return parts.Length == 4
            && parts[0] == CursorVersion
            && parts[1] == company.Value.ToString("N")
            && parts[2] == Fingerprint(query)
            && Guid.TryParseExact(parts[3], "N", out var id)
            ? id
            : throw new FormatException(NotACursor);
    }

    /// <summary>Checks a page size.</summary>
    /// <param name="limit">The page size.</param>
    /// <exception cref="ArgumentOutOfRangeException">Not 1 to <see cref="ActivityQuery.MaxLimit"/>.</exception>
    public static void CheckLimit(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, ActivityQuery.MaxLimit);
    }

    /// <summary>
    /// Pages candidates (the index's records after the cursor, newest first) as every kernel does: without residual
    /// filters the next <paramref name="limit"/> records and a cursor when more follow; with them at most
    /// <see cref="ActivityQuery.ScanBudget"/> examined, ending early with the cursor of the last one examined.
    /// </summary>
    /// <typeparam name="T">A candidate.</typeparam>
    /// <param name="candidates">The index's records after the cursor, newest first; read lazily.</param>
    /// <param name="residual">The filters left to check.</param>
    /// <param name="matches">Whether a candidate matches the residual filters.</param>
    /// <param name="commandId">A candidate's command id.</param>
    /// <param name="company">The company, for the cursor.</param>
    /// <param name="query">The whole query, for the cursor.</param>
    /// <param name="limit">The page size.</param>
    public static (IReadOnlyList<T> Rows, string? Next) Page<T>(
        IEnumerable<T> candidates,
        ActivityQuery residual,
        Func<T, bool> matches,
        Func<T, Guid> commandId,
        CompanyId company,
        ActivityQuery query,
        int limit)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(matches);
        ArgumentNullException.ThrowIfNull(commandId);
        var rows = new List<T>();
        var budgeted = !IsEmpty(residual);
        var examined = 0;
        T last = default!;
        foreach (var candidate in candidates)
        {
            if (budgeted && examined == ActivityQuery.ScanBudget)
            {
                // The budget is spent: the page ends here, with the rows found so far (possibly none).
                return (rows, Cursor(company, query, commandId(last)));
            }

            examined++;
            if (!budgeted || matches(candidate))
            {
                if (rows.Count == limit)
                {
                    // One more match than the page holds: another page follows the last row of this one.
                    return (rows, Cursor(company, query, commandId(rows[^1])));
                }

                rows.Add(candidate);
            }

            last = candidate;
        }

        return (rows, null);
    }

    /// <summary>A fingerprint of the query's filters, so a cursor only continues the query it was made for.</summary>
    private static string Fingerprint(ActivityQuery query)
    {
        var text = string.Join(
            "\n",
            query.ActorKind?.ToString() ?? "",
            query.ActorId ?? "\0",
            query.OnBehalfOfId ?? "\0",
            query.CommandName ?? "\0",
            query.Record?.ToString() ?? "\0",
            query.From?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "",
            query.To?.UtcTicks.ToString(CultureInfo.InvariantCulture) ?? "",
            query.HasReason?.ToString() ?? "");

        // Appended only when set, so a cursor made before the filter existed still continues (command-warnings decision 7).
        if (query.HasWarnings is { } hasWarnings)
        {
            text += "\nwarnings:" + hasWarnings.ToString(CultureInfo.InvariantCulture);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}
