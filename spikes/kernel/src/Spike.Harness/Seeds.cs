namespace Spike.Harness;

/// <summary>
/// Stable seed mixing. <see cref="HashCode.Combine{T1,T2}"/> is randomized per process, so it
/// cannot be used where <c>--seed</c> must reproduce a run.
/// </summary>
public static class Seeds
{
    /// <summary>SplitMix64 over the inputs: the same inputs give the same 64 bits in every process.</summary>
    public static ulong Mix(params int[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        ulong h = 0x9E3779B97F4A7C15;
        foreach (var v in values)
        {
            h += (ulong)(uint)v + 0x9E3779B97F4A7C15;
            h = (h ^ (h >> 30)) * 0xBF58476D1CE4E5B9;
            h = (h ^ (h >> 27)) * 0x94D049BB133111EB;
            h ^= h >> 31;
        }
        return h;
    }

    /// <summary>A seed for <see cref="Random"/> derived stably from the inputs.</summary>
    public static int For(params int[] values) => (int)(Mix(values) & int.MaxValue);

    /// <summary>A process-independent hash of a GUID's bytes.</summary>
    public static int Of(Guid id)
    {
        Span<byte> b = stackalloc byte[16];
        id.TryWriteBytes(b);
        return BitConverter.ToInt32(b) ^ BitConverter.ToInt32(b[4..]) ^ BitConverter.ToInt32(b[8..]) ^ BitConverter.ToInt32(b[12..]);
    }
}
