using System.ComponentModel;
using System.Security.Cryptography;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    // Two read-only samples, with independent code and storage checks. Never
    // probe with a test write, a game command, a patch or a suspended process.
    internal static CompatibilityReview ReviewCompatibility(GameIdentity reader, GameLayout layout,
        Func<GameIdentity, IReadOnlySet<GameFeature>> inspectTables)
    {
        var source = CompatibilityReview.Reference(reader) ?? throw new InvalidDataException(L.Compatibility.Unavailable);
        if (FindGame() != reader || !layout.SameStorage(ReadCurrentLayout(reader)))
            throw new InvalidOperationException(L.Errors.ProcessChanged);
        var targets = source.Fields.Where(p => CompatibilityReview.Fields.Contains(p.Key)).SelectMany(p => p.Value.RequiredCode)
            .Concat(source.RuleGuards.Required(null)).Concat(source.AbilityTable?.Guards ?? []).Distinct().ToArray();
        HashSet<GameDataGuard> Codes()
        {
            var passing = new HashSet<GameDataGuard>();
            var handle = OpenRead(reader.ProcessId);
            try
            {
                foreach (var guard in targets)
                {
                    ulong address = checked(reader.ModuleBase + guard.Rva);
                    try
                    {
                        RequireEditPage(handle, address, guard.Length, 0x20, reader.ModuleBase);
                        if (Convert.ToHexString(SHA256.HashData(ReadBytes(handle, address, guard.Length))) == guard.Sha256)
                            passing.Add(guard);
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
                }
            }
            finally { CloseHandle(handle); }
            return passing;
        }

        var first = ReadSnapshot(reader, layout);
        var codes = Codes();
        if (ReadPace(reader, layout) != GamePace.Paused) throw new InvalidOperationException(L.Connection.EditPauseRequired);
        var catalog = ReadCatalog(reader, layout);
        var second = ReadSnapshot(reader, layout, first);
        codes.IntersectWith(Codes());
        var inspection = CompatibilityReview.Inspect(reader, layout, first, second, catalog, codes.Contains);
        IReadOnlySet<GameFeature> stable = new HashSet<GameFeature>();
        string? dataset = null, error = null;
        if (!inspection.Profile.RuleGuards.IsDefaultOrEmpty)
        {
            try
            {
                dataset = RuleDataset.Read(reader);
                using var guard = RuleDataset.Guard(reader, dataset);
                stable = inspectTables(reader.ForData(inspection));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or Win32Exception)
            {
                error = ex.Message;
            }
        }
        if (FindGame() != reader || ReadPace(reader, layout) != GamePace.Paused)
            throw new InvalidOperationException(L.Connection.EditPauseRequired);
        inspection.Scope.Require(reader, ReadCurrentLayout(reader), RequirePlayingSession(reader));
        return inspection.Complete(stable, dataset, error);
    }
}
