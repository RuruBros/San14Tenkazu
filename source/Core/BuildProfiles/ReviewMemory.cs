namespace San14Tenkazu;

// Sparse, detached bytes. Neither an OS handle nor a fallback reader can reach
// this object. Overlaps must agree, and every byte of a write must be mapped.
internal sealed class ReviewMemory : IRecordMemory, IRuntimeRuleMemory
{
    private readonly Dictionary<ulong, byte> original = [];
    private readonly Dictionary<ulong, byte> changed = [];

    internal bool Restored => changed.Count == 0;
    internal int Writes { get; private set; }

    internal void Capture(ulong address, byte[] bytes)
    {
        CheckRange(address, bytes.Length);
        for (int i = 0; i < bytes.Length; i++)
            Include(address + (ulong)i, bytes[i]);
    }

    private void Include(ulong at, byte value)
    {
        if (!original.TryAdd(at, value) && original[at] != value)
            throw new InvalidDataException("Inconsistent overlapping samples");
    }

    internal void Merge(ReviewMemory sample)
    {
        if (!sample.Restored || !Restored) throw new InvalidOperationException("Cannot merge modified samples");
        foreach (var (at, value) in sample.original) Include(at, value);
    }

    internal bool SameInput(ReviewMemory other) => original.Count == other.original.Count &&
        original.All(p => other.original.TryGetValue(p.Key, out var value) && value == p.Value);

    internal void Reserve(ulong address, byte[] bytes)
    {
        CheckRange(address, bytes.Length);
        for (int i = 0; i < bytes.Length; i++)
            if (original.ContainsKey(address + (ulong)i)) throw new InvalidDataException("Scratch space overlaps a sample");
        Capture(address, bytes);
    }

    private static void CheckRange(ulong address, int length)
    {
        if (address == 0 || length <= 0 || address > ulong.MaxValue - (ulong)(length - 1))
            throw new InvalidDataException("Invalid sample range");
    }

    public byte[] Read(ulong address, int length)
    {
        CheckRange(address, length);
        var result = new byte[length];
        for (int i = 0; i < length; i++)
        {
            ulong at = address + (ulong)i;
            if (!changed.TryGetValue(at, out result[i]) && !original.TryGetValue(at, out result[i]))
                throw new EndOfStreamException("Unmapped sample read");
        }
        return result;
    }

    public void Write(ulong address, byte[] data)
    {
        CheckRange(address, data.Length);
        for (int i = 0; i < data.Length; i++)
            if (!original.ContainsKey(address + (ulong)i)) throw new EndOfStreamException("Unmapped sample write");
        for (int i = 0; i < data.Length; i++)
        {
            ulong at = address + (ulong)i;
            if (data[i] == original[at]) changed.Remove(at);
            else changed[at] = data[i];
        }
        Writes++;
    }

    void IRuntimeRuleMemory.Write(RuntimeRuleWrite change, byte[] bytes) => Write(change.Address, bytes);
}
