using System.Buffers;
using System.Security.Cryptography;

namespace San14Tenkazu;

internal sealed record LoadedSaveMatch(GameSaveOfficers Save, int Matched, int Compared)
{
    internal double Ratio => Compared == 0 ? 0 : (double)Matched / Compared;
}

// Which Steam cloud save the running game was loaded from: the one whose officer records equal the
// live ones on everything the loader leaves alone. Keep only the latest version of each candidate.
internal static class GameSaveLocator
{
    internal const double MinimumMatch = 0.98;
    internal const int CandidateLimit = 16;
    private readonly record struct SaveVersion(DateTime WrittenUtc, int Length, int OfficerCount, string Digest);
    private sealed record CachedSave(SaveVersion Version, GameSaveOfficers? Save)
    {
        internal long LastUsed;
    }
    private static readonly Dictionary<string, CachedSave> cache = new(StringComparer.OrdinalIgnoreCase);
    private static long accessOrder;

    internal static IEnumerable<FileInfo> CandidateFiles(IEnumerable<string>? roots = null)
    {
        var files = new List<FileInfo>();
        foreach (string root in roots ?? SteamInstallation.FindRoots())
        {
            string userdata = Path.Combine(root, "userdata");
            string[] accounts;
            try { accounts = Directory.GetDirectories(userdata); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (string account in accounts)
            {
                string remote = Path.Combine(account, SteamInstallation.AppId, "remote");
                try { files.AddRange(new DirectoryInfo(remote).GetFiles("*.s14")); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            }
        }
        return files.OrderByDescending(f => f.LastWriteTimeUtc);
    }

    internal static GameSaveOfficers? Parse(FileInfo file, int officerCount)
    {
        try
        {
            // Hold one read-only handle while checking the bytes. Cloud replacements can preserve
            // both timestamp and length. A failed open/read must never poison the next attempt.
            using var stream = File.OpenRead(file.FullName);
            if (stream.Length > GameSaveFile.MaxBytes) return null;
            int length = (int)stream.Length;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                var bytes = buffer.AsSpan(0, length);
                stream.ReadExactly(bytes);
                var version = new SaveVersion(File.GetLastWriteTimeUtc(stream.SafeFileHandle), length, officerCount,
                    Convert.ToHexString(SHA256.HashData(bytes)));
                return ParseVersion(file.FullName, version, bytes);
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static GameSaveOfficers? ParseVersion(string path, SaveVersion version, ReadOnlySpan<byte> bytes)
    {
        lock (cache)
        {
            if (cache.TryGetValue(path, out var cached) && cached.Version == version)
            {
                cached.LastUsed = ++accessOrder;
                return cached.Save;
            }
        }

        // A format error belongs to these bytes. Retain the negative result, never the input buffer.
        GameSaveOfficers? parsed = null;
        try
        {
            if (GameSaveFile.LooksLikeSave(bytes))
                parsed = GameSaveFile.Read(bytes, path, version.WrittenUtc, version.OfficerCount);
        }
        catch (Exception error) when (error is InvalidDataException or OverflowException) { }
        lock (cache)
        {
            cache[path] = new(version, parsed) { LastUsed = ++accessOrder };
            if (cache.Count > CandidateLimit) cache.Remove(cache.MinBy(pair => pair.Value.LastUsed).Key);
        }
        return parsed;
    }

    internal static LoadedSaveMatch? Score(IReadOnlyList<byte[]?> records, GameSaveOfficers save)
    {
        if (save.Officers.Length != records.Count) return null;
        int matched = 0, compared = 0;
        for (int slot = 1; slot < records.Count; slot++)
        {
            if (records[slot] is not { } record) continue;
            compared++;
            if (GameSaveFile.SameOfficer(record, save.Officers[slot])) matched++;
        }
        return new(save, matched, compared);
    }

    // records: the live officer table by slot (null entries are skipped), slot 0 unused.
    internal static LoadedSaveMatch? FindLoaded(IReadOnlyList<byte[]?> records, IEnumerable<FileInfo>? candidates = null)
    {
        LoadedSaveMatch? best = null;
        bool ambiguous = false;
        foreach (var file in (candidates ?? CandidateFiles()).Take(CandidateLimit))
        {
            if (Parse(file, records.Count) is not { } save || Score(records, save) is not { } score) continue;
            if (score.Ratio < MinimumMatch) continue;
            if (best is null || score.Matched > best.Matched)
            {
                best = score;
                ambiguous = false;
            }
            else if (score.Matched == best.Matched && !ambiguous)
                ambiguous = !SameRestoration(records, best.Save, save);
        }
        return ambiguous ? null : best;
    }

    // SameOfficer deliberately ignores the two fields used for restoration. Even perfect
    // matches can therefore disagree. Never use file order to decide what to write.
    private static bool SameRestoration(IReadOnlyList<byte[]?> records, GameSaveOfficers a, GameSaveOfficers b)
    {
        for (int i = 1; i < records.Count; i++)
        {
            if (records[i] is not { } record) continue;
            var left = a.Officers[i];
            var right = b.Officers[i];
            bool matches = GameSaveFile.SameOfficer(record, left);
            if (matches != GameSaveFile.SameOfficer(record, right)) return false;
            if (matches && (!left.Abilities.AsSpan().SequenceEqual(right.Abilities) ||
                !left.Traits.AsSpan().SequenceEqual(right.Traits))) return false;
        }
        return true;
    }
}
