#if LOCAL_DEVELOPER
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using San14Tenkazu;
using History = San14Tenkazu.GameMemory.AdvancedPermit.ReloadHistory;
using Receipt = San14Tenkazu.GameMemory.AdvancedPermit.ReceiptState;

internal static partial class RenderChecks
{
    private static void CheckReloadStore(string root, GameIdentity sample, AdvancedReview report, AdvancedTrial[] kinds)
    {
        // Synthetic data in the isolated editor fixture. No registered process
        // or live issuer is used. Exercise the actual private file codec.
        var store = typeof(GameMemory.AdvancedPermit).GetNestedType("ReloadStore", BindingFlags.NonPublic)!;
        var write = store.GetMethod("Write", BindingFlags.NonPublic | BindingFlags.Static)!;
        string FileOf(AdvancedTrial k) => Path.Combine(root, "compatibility", "command-receipts", sample.ExeHash, k + ".dpapi");
        void Write(AdvancedTrial k, ReloadRecord value) => write.Invoke(null, [FileOf(k), value]);
        var messages = new List<string>();
        var reader = sample with { ModuleBase = 0x1000 };
        report = San14Tenkazu.Tests.TestGame.Stamped(reader, report);
        const ulong next = 0x150000000;
        var types = new GameClasses(next+0x6001, next+0x6002, next+0x6003, next+0x6004, next+0x6005,
            next+0x6006, next+0x6007, next+0x6008, next+0x6009, next+0x600A, next+0x600B, next+0x600C,
            next+0x600D, next+0x600E, next+0x600F, next+0x6010, next+0x6011, next+0x6012, next+0x6013,
            next+0x6014, next+0x6015);
        var restart = reader with { ModuleBase = next, ProcessId = -2, StartTimeUtc = DateTime.UnixEpoch.AddDays(1), Classes = types };
        History Open(GameIdentity id) => History.Open(root, id, messages.Add);
        Require(Open(reader).Count == 0 && messages.Count == 0, "An empty directory supplied command history");
        var rows = kinds.ToDictionary(k => k, k => ReloadRecord.Create(reader, new(k, report.CheckedUtc,
            report.Checks.Single(row => AdvancedTrialPolicy.Includes(k, row))) { Fingerprint = report.Fingerprints[k] }));
        foreach (var (kind, row) in rows)
        {
            Write(kind, row);
            byte[] file = File.ReadAllBytes(FileOf(kind));
            var data = ProtectedData.Unprotect(file[32..], null, DataProtectionScope.CurrentUser);
            Require(JsonSerializer.Deserialize<ReloadRecord>(data) == row, "Protected receipt failed Windows round trip");
        }

        var intact = Open(reader);
        var imported = Open(restart);
        Require(intact.Count == 9 && imported.Count == 9 && intact.Checks.IsEmpty && imported.Checks.IsEmpty &&
            messages.Count == 0 && intact.ForProcess(restart) == History.Empty && imported.ForProcess(null) == History.Empty,
            "Stored receipts must not become process checks on open");
        var changed = report with { Checks = report.Checks.Select(r => r.Command == GameCommand.OwnedItems
            ? r with { State = AdvancedState.Different } : r with { Evidence = new string('D', 64) }).ToArray() };
        var rebound = imported.Recheck(restart, changed);
        Require(rebound.Checks.Count == 8 && rebound.Unmatched.Single() == AdvancedTrial.OwnedItems &&
            rebound.Checks.Values.All(p => p.Check.Evidence == new string('D', 64)) &&
            !kinds.Any(restart.HasPermit) && !GameCommandProfile.SupportsAny(restart), "Rebinding reused a prior process");
        Require(Open((restart with { ExeHash = new string('D', 64) }).BindReadLayout(s => s != GameSessionReader.Original)).Count == 0,
            "A different build imported command history");

        var key = AdvancedTrial.OwnedItems;
        string path = FileOf(key);
        byte[] original = File.ReadAllBytes(path);
        void Rejected()
        {
            int before = messages.Count;
            var rejected = Open(restart);
            Require(rejected.Count == 8 && rejected.Status(key) == Receipt.Rejected && messages.Count == before + 1 &&
                rejected.Recheck(restart, report).Checks.Count == 8, "Broken receipt not isolated");
        }
        File.WriteAllText(path, JsonSerializer.Serialize(rows[key]));
        Rejected();
        File.WriteAllBytes(path, original[..^1]);
        Rejected();
        byte[] damaged = original.ToArray();
        damaged[^1] ^= 1;
        SHA256.HashData(damaged.AsSpan(32)).CopyTo(damaged, 0);
        File.WriteAllBytes(path, damaged);
        Rejected();
        File.Copy(FileOf(AdvancedTrial.Demo), path, true);
        Rejected();
        Write(key, rows[key] with { Contract = new string('A', 64) });
        Rejected();
        Write(key, rows[key] with { Restored = false });
        Rejected();
        Write(key, rows[key] with { ExeHash = new string('F', 64) });
        Rejected();
        Write(key, rows[key]);
        Require(Open(restart).Recheck(restart, report).Checks.Count == 9, "Clean replacement did not recover");
        CheckFeatureReceipts(root, reader, restart, store, report);
        CheckRecoveryOwnership(root, reader, restart);
        Require(Open(restart).Count == 9, "Feature reset removed a command receipt");
        var attempt = new GameMemory.AdvancedPermit.ReloadAttempt(imported, root, restart, key, false);
        byte[] previous = File.ReadAllBytes(path);
        bool stopped = false;
        try { attempt.Begin(new CancellationToken(true)); }
        catch (OperationCanceledException) { stopped = true; }
        Require(stopped && !attempt.Attempted && !attempt.Invalidated && previous.SequenceEqual(File.ReadAllBytes(path)) &&
            Open(restart).Count == 9, "Read-only cancellation changed a protected command receipt");
        attempt.Begin(default);
        Require(attempt.Attempted && attempt.Invalidated, "A new trial did not invalidate the old receipt");
        Require(!File.Exists(path) && Open(restart).Count == 8 && imported.Without(key).Count == 8 &&
            !Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp").Any(), "Reset affected unrelated records");
        Console.WriteLine("PASS protected command history: 9 reloaded, 7 rejected files, isolated reset; gameAccess=false");
    }

    private static void CheckRecoveryOwnership(string root, GameIdentity reader, GameIdentity restart)
    {
        string path = Path.Combine(root, "offline-owner.json");
        string selector = path + ".selector.dpapi";
        const ulong node = 0x150020000, data = 0x150030000;
        ulong flags = AiExtensionSettings.Default.Flags | 1;
        GameMemory.AdvancedPermit.RecordSelectorOwner(selector, reader, node, data, flags);
        GameMemory.AdvancedPermit.RequireSelectorOwner(selector, reader, node, data, flags);
        foreach (var invalid in new[] { (restart, node, data, flags), (reader, node + 8, data, flags),
            (reader, node, data + 8, flags), (reader, node, data, flags ^ 1) })
        {
            bool blocked = false;
            try { GameMemory.AdvancedPermit.RequireSelectorOwner(selector, invalid.Item1, invalid.Item2, invalid.Item3, invalid.Item4); }
            catch (InvalidOperationException) { blocked = true; }
            Require(blocked, "A foreign selector could be detached");
        }
        var owner = GameMemory.AdvancedPermit.ReadSelectorOwner(selector, reader, node)!;
        GameMemory.AdvancedPermit.RecordDetachedSelector(selector, owner);
        byte[] detached = File.ReadAllBytes(selector);
        bool mustRestart = false;
        try { GameMemory.AdvancedPermit.ReadSelectorOwner(selector, reader, node + 8); }
        catch (GameMemory.AdvancedPermit.SelectorRestartException) { mustRestart = true; }
        Require(mustRestart && !GameMemory.AdvancedPermit.PendingRecovery(reader, AdvancedTrial.Extension, path) &&
            File.ReadAllBytes(selector).SequenceEqual(detached), "A detached selector was lost or advertised as recoverable");
        Console.WriteLine("PASS detached selector: changed address requires game restart; retained owner unchanged; gameAccess=false");
        var journal = new RuntimeRuleJournal(path) { Scoped = true };
        var original = RuntimeRuleSettings.Original;
        var profile = RuntimeRuleBuildProfile.ForReview(GameBuildProfiles.Editions.Single(e => e.Native == GameBuildProfiles.NovemberNative));
        foreach (var mode in GameMemory.RuntimeVerificationModes())
        {
            var writes = RuntimeRulePatches.Plan(reader.ModuleBase, original, mode, profile);
            if (mode.TraitList9)
                writes.Add(new(reader.ModuleBase + profile.Traits.Site, RuntimeTraitList.Original, RuntimeTraitList.Jump(data), true));
            var transaction = new RuntimeRuleReceipt(reader.ProcessId, reader.StartTimeUtc, reader.ModuleBase, reader.ExeHash,
                original, mode, "committed", writes.ToArray(), mode.TraitList9 ? data : 0);
            journal.Save(transaction);
            Require(JsonSerializer.Serialize(journal.Read()) == JsonSerializer.Serialize(transaction) &&
                GameMemory.AdvancedPermit.PendingRecovery(reader, AdvancedTrial.Runtime, path) &&
                !GameMemory.AdvancedPermit.PendingRecovery(restart, AdvancedTrial.Runtime, path) &&
                new RuntimeRuleJournal(path).Read() is null, "Runtime ownership escaped its protected process scope");
            journal.Save(transaction with { Phase = "rolled-back" });
            Require(!GameMemory.AdvancedPermit.PendingRecovery(reader, AdvancedTrial.Runtime, path), "A restored patch remained active");
        }
        File.WriteAllText(path + ".runtime.dpapi", "{}");
        bool rejected = false;
        try { journal.Read(); } catch (InvalidDataException) { rejected = true; }
        Require(rejected, "A plaintext runtime owner was accepted");
        Console.WriteLine("PASS protected manual recovery: selector, all runtime modes, stale process and corrupt owner; gameAccess=false");
    }
}
#endif
