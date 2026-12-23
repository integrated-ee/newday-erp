using System.Globalization;

namespace NewDay.Kernel;

/// <summary>
/// A handler's write of a versioned master-data record (registered with
/// <see cref="IModuleBuilder.Record{TState}"/>): the record's whole new state. Master data and settings
/// are versioned tables, not event streams (design doc, "Event-sourcing boundary"): every save adds a
/// version with the command that made it, and earlier versions are kept for history and set-back.
/// </summary>
/// <param name="Record">The record, e.g. <c>customer/3f2a…</c>; its category must be a record category.</param>
/// <param name="State">The record's new state; never null (master data is blocked, not deleted).</param>
public sealed record RecordWrite(StreamId Record, object State);

/// <summary>
/// A row of a record directory (<see cref="IModuleBuilder.RecordDirectory"/>): the keys of the records of one group,
/// in ordinal order.
/// </summary>
/// <param name="Keys">The records' stream keys.</param>
public sealed record RecordKeys(IReadOnlyList<string> Keys)
{
    /// <summary>The row with <paramref name="key"/> added in ordinal order; the same row when it is already listed.</summary>
    /// <param name="row">The row, or null before its first key.</param>
    /// <param name="key">A record's stream key.</param>
    public static RecordKeys Add(RecordKeys? row, string key)
    {
        var keys = row?.Keys ?? [];
        var at = keys.ToList().BinarySearch(key, StringComparer.Ordinal);
        return at >= 0 ? row! : new RecordKeys([.. keys.Take(~at), key, .. keys.Skip(~at)]);
    }
}

/// <summary>A record version a step saved (previewed in a simulation): the version number the kernel gave it and its state.</summary>
/// <param name="Record">The record.</param>
/// <param name="Version">The new version, from 1 (the creation).</param>
/// <param name="State">The state of that version.</param>
public sealed record SavedRecord(StreamId Record, long Version, object State);

/// <summary>A committed version of a master-data record, as the change log keeps it.</summary>
/// <param name="Record">The record.</param>
/// <param name="Version">The version, from 1.</param>
/// <param name="State">The state of that version.</param>
/// <param name="CommandId">The command that saved it; its audit record has the actor, time and reason.</param>
/// <param name="CommittedAt">When it committed (UTC).</param>
public sealed record StoredRecordVersion(StreamId Record, long Version, object State, Guid CommandId, DateTimeOffset CommittedAt);

/// <summary>
/// The committed events of one stream, for workers and routes outside the kernel that must know when something
/// changed (e.g. e-invoicing's delivery-status polling, which stops a while after the last change, or the bank
/// payment file, whose creation time is the commit time of its generation). Every kernel store implements it
/// through its history (<c>IKernelHistory</c>). Record versions are not offered here: no module decision rests on
/// when a setting's version committed (spec e-invoicing N111).
/// </summary>
public interface IStreamLog
{
    /// <summary>Every event of a stream, in version order; empty when the stream has none.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="stream">The stream.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default);
}

/// <summary>
/// Sets a master-data record back to an earlier version: the kernel's generic set-back command, which
/// works for every record category. The earlier version's state is saved as a new version, so the
/// history keeps every change (design rule 4). Modules may add validators to it (e.g. to refuse
/// restoring a version that points to a blocked posting group) or offer their own command, such as
/// <c>customer.restore-version</c>, built with <see cref="MasterData.Restore"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Record">The record in its <c>category/key</c> form, e.g. <c>customer/3f2a…</c>.</param>
/// <param name="Version">The version to set back to, from 1.</param>
[ContractName("record.restore-version")]
[Label("en", "Restore record version"), Label("et", "Taasta kirje versioon")]
public sealed record RestoreRecordVersion(Guid CommandId, string Record, long Version) : Command(CommandId);

/// <summary>Stable error codes of versioned records.</summary>
public static class RecordErrorCodes
{
    /// <summary>The record has no versions.</summary>
    [Text("en", "The record does not exist.")]
    [Text("et", "Sellist kirjet pole.")]
    public const string NotFound = "record.not-found";

    /// <summary>The record has no such version.</summary>
    [Text("en", "This version of the record does not exist.")]
    [Text("et", "Kirje sellist versiooni pole.")]
    public const string VersionNotFound = "record.version-not-found";

    /// <summary>The named stream is not a versioned record (or the text is not a <c>category/key</c>).</summary>
    [Text("en", "This is not a record with versions.")]
    [Text("et", "See pole versioonidega kirje.")]
    public const string NotARecord = "record.not-a-record";
}

/// <summary>Helpers for module handlers of versioned master data.</summary>
public static class MasterData
{
    /// <summary>
    /// The decision that sets <paramref name="record"/> back to <paramref name="version"/>: it saves that
    /// version's state as a new version. Refuses <see cref="RecordErrorCodes.NotFound"/> when the record
    /// has no versions and <see cref="RecordErrorCodes.VersionNotFound"/> (field <c>version</c>) when the
    /// version does not exist. Restoring the current version still adds a version, so the set-back shows
    /// in the history. Reads the record's current version, so a concurrent change reruns the command.
    /// </summary>
    /// <param name="reads">The handler's read context.</param>
    /// <param name="record">The record; its category must be a record category.</param>
    /// <param name="version">The version to set back to.</param>
    /// <exception cref="InvalidOperationException">The category is not a record category.</exception>
    public static Decision Restore(IReadContext reads, StreamId record, long version)
    {
        ArgumentNullException.ThrowIfNull(reads);
        if (reads.Get<object>(record) is null)
        {
            return Decision.Refuse(new TypedError(
                RecordErrorCodes.NotFound, $"Record {record} does not exist.", "record", "record-exists"));
        }

        var state = version < 1 ? null : reads.GetVersion<object>(record, version);
        return state is null
            ? Decision.Refuse(new TypedError(
                RecordErrorCodes.VersionNotFound,
                string.Create(CultureInfo.InvariantCulture, $"Record {record} has no version {version}."),
                "version",
                "record-version-exists"))
            : Decision.Save(record, state);
    }
}
