using System.Collections.Concurrent;

namespace PluginSpike.Host;

/// <summary>One read a plugin made through a host function: what it read and at which version.</summary>
public sealed record RecordedRead(string Kind, string Key, long? Version);

/// <summary>
/// The reads of one plugin call, in order. In the kernel this is merged into the command's read
/// set so the phase-2 commit check covers partner reads too (design doc, two-phase execution).
/// </summary>
public sealed class ReadSet
{
    private readonly List<RecordedRead> _reads = [];

    public IReadOnlyList<RecordedRead> Reads => _reads;

    public void Add(RecordedRead read) => _reads.Add(read);
}

public interface IPartyDirectory
{
    Party? Find(string id);
}

/// <summary>The host's read model for the spike: a dictionary that tests can change between calls.</summary>
public sealed class InMemoryPartyDirectory(IEnumerable<Party> parties) : IPartyDirectory
{
    private readonly ConcurrentDictionary<string, Party> _parties = new(parties.ToDictionary(p => p.Id));

    public Party? Find(string id) => _parties.TryGetValue(id, out var p) ? p : null;

    public void Upsert(Party party) => _parties[party.Id] = party;
}

/// <summary>A directory that always throws, to prove a failing host function cannot crash the host.</summary>
public sealed class ThrowingPartyDirectory : IPartyDirectory
{
    public Party? Find(string id) => throw new InvalidOperationException("read model unavailable");
}
