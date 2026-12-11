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
    internal const double SettledMatch = 0.995;
    internal const int CandidateLimit = 16;
    private readonly record struct SaveVersion(DateTime WrittenUtc, long Length, int OfficerCount);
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
        // Directory enumeration and earlier calls can leave stale metadata in the supplied FileInfo.
        var current = new FileInfo(file.FullName);
        try
        {
            var version = new SaveVersion(current.LastWriteTimeUtc, current.Length, officerCount);
            lock (cache)
            {
                if (cache.TryGetValue(current.FullName, out var cached) && cached.Version == version)
                {
                    cached.LastUsed = ++accessOrder;
                    return cached.Save;
                }
            }

            // Keep file IO and decompression outside the lock. A sharing violation must be retried.
            byte[] bytes = File.ReadAllBytes(current.FullName);
            current.Refresh();
            if (bytes.LongLength != version.Length || current.Length != version.Length || current.LastWriteTimeUtc != version.WrittenUtc)
                return null;
            GameSaveOfficers? parsed = GameSaveFile.LooksLikeSave(bytes)
                ? GameSaveFile.Read(bytes, current.FullName, version.WrittenUtc, officerCount) : null;
            lock (cache)
            {
                cache[current.FullName] = new(version, parsed) { LastUsed = ++accessOrder };
                if (cache.Count > CandidateLimit) cache.Remove(cache.MinBy(pair => pair.Value.LastUsed).Key);
            }
            return parsed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException)
        {
            return null;
        }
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
        foreach (var file in (candidates ?? CandidateFiles()).Take(CandidateLimit))
        {
            if (Parse(file, records.Count) is not { } save || Score(records, save) is not { } score) continue;
            if (best is null || score.Matched > best.Matched) best = score;
            if (best.Ratio >= SettledMatch) break;
        }
        return best is { } found && found.Ratio >= MinimumMatch ? found : null;
    }
}
